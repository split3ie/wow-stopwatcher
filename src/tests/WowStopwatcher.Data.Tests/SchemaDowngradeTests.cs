using Microsoft.Data.Sqlite;
using WowStopwatcher.Core.Security;

namespace WowStopwatcher.Data.Tests;

public sealed class SchemaDowngradeTests : EncryptionTestBase
{
    public static IEnumerable<object[]> Versions() =>
        Enumerable.Range(1, SqliteDatabase.LatestSchemaVersion).Select(v => new object[] { v });

    [Theory]
    [MemberData(nameof(Versions))]
    public void LatestDowngradedToN_HasTheSchemaOfAFreshN(int version)
    {
        var fresh = CreateFreshAt(Path.Combine(Folder, "fresh.db"), version);
        _ = new SqliteDatabase(DbPath);
        if (version < SqliteDatabase.LatestSchemaVersion)
        {
            DatabaseMaintenance.Migrate(DbPath, null, version);
        }

        Assert.Equal(fresh, Snapshot(DbPath));
        Assert.Equal(version, UserVersion(DbPath));
    }

    [Fact]
    public void LatestToOneAndBack_EqualsAFreshLatest()
    {
        _ = new SqliteDatabase(DbPath);
        var fresh = Snapshot(DbPath);

        DatabaseMaintenance.Migrate(DbPath, null, 1);
        DatabaseMaintenance.Migrate(DbPath, null, SqliteDatabase.LatestSchemaVersion);

        Assert.Equal(fresh, Snapshot(DbPath));
    }

    [Fact]
    public void Downgrade_KeepsUnaffectedDataAndMapsPaidToSent()
    {
        _ = new SqliteDatabase(DbPath);
        using (var connection = DatabaseConnections.Open(DbPath, SqliteOpenMode.ReadWrite, null, foreignKeys: true))
        {
            Exec(connection, "INSERT INTO stopwatches (id, name, color, sort_order) VALUES ('a', 'English', '#2F6FEB', 0)");
            Exec(connection, "INSERT INTO sessions (stopwatch_id, start_utc, stop_utc) VALUES ('a', 1000, 2000), ('a', 3000, NULL)");
            Exec(connection, "INSERT INTO companies (id, name, color, sort_order, file_name_pattern, created_utc) VALUES ('c', 'Acme', '#000000', 0, 'p', 1)");
            Exec(connection, "INSERT INTO invoices (id, company_id, year, month, status, paid_utc) VALUES (1, 'c', 2026, 1, 'paid', 5), (2, 'c', 2026, 2, 'sent', NULL), (3, 'c', 2026, 3, 'pending', NULL)");
            Exec(connection, "INSERT INTO invoice_days (invoice_id, local_date, edited) VALUES (1, '2026-01-02', 0)");
            Exec(connection, "INSERT INTO invoice_lines (id, invoice_id, local_date, minutes, sort_order) VALUES (1, 1, '2026-01-02', 30, 0)");
            Exec(connection, "INSERT INTO invoice_placeholders (company_id, alias, kind, sort_order) VALUES ('c', 'a', 'static', 0), ('c', 'b', 'automatic', 1)");
        }

        DatabaseMaintenance.Migrate(DbPath, null, 18);
        using (var connection = DatabaseConnections.Open(DbPath, SqliteOpenMode.ReadOnly, null))
        {
            Assert.Equal("sent", Scalar(connection, "SELECT status FROM invoices WHERE id = 1"));
            Assert.Equal("sent", Scalar(connection, "SELECT status FROM invoices WHERE id = 2"));
            Assert.Equal("pending", Scalar(connection, "SELECT status FROM invoices WHERE id = 3"));
            Assert.Equal(1L, Scalar(connection, "SELECT count(*) FROM invoice_days"));
            Assert.Equal(1L, Scalar(connection, "SELECT count(*) FROM invoice_lines"));
        }

        DatabaseMaintenance.Migrate(DbPath, null, 8);
        using (var connection = DatabaseConnections.Open(DbPath, SqliteOpenMode.ReadOnly, null))
        {
            Assert.Equal(1L, Scalar(connection, "SELECT count(*) FROM invoice_placeholders"));
            Assert.Equal(1L, Scalar(connection, "SELECT count(*) FROM invoice_lines"));
        }

        DatabaseMaintenance.Migrate(DbPath, null, 3);
        using (var connection = DatabaseConnections.Open(DbPath, SqliteOpenMode.ReadOnly, null))
        {
            Assert.Equal("English", Scalar(connection, "SELECT name FROM stopwatches"));
            Assert.Equal(2L, Scalar(connection, "SELECT count(*) FROM sessions"));
            Assert.Null(Scalar(connection, "SELECT name FROM sqlite_master WHERE name = 'companies'"));
        }

        DatabaseMaintenance.Migrate(DbPath, null, SqliteDatabase.LatestSchemaVersion);
        using (var connection = DatabaseConnections.Open(DbPath, SqliteOpenMode.ReadOnly, null))
        {
            Assert.Equal(2L, Scalar(connection, "SELECT count(*) FROM sessions"));
        }
    }

    /// <summary>A plain database built with the upgrade steps only, up to <paramref name="version"/>.</summary>
    private static string CreateFreshAt(string path, int version)
    {
        using (var connection = DatabaseConnections.Open(path, SqliteOpenMode.ReadWriteCreate, null, foreignKeys: true))
        {
            for (var v = 1; v <= version; v++)
            {
                SchemaMigrations.Up(connection, v);
            }
        }

        return Snapshot(path);
    }

    private static string Snapshot(string path)
    {
        using var connection = DatabaseConnections.Open(path, SqliteOpenMode.ReadOnly, null);
        return SchemaSnapshot.Take(connection);
    }

    private static int UserVersion(string path)
    {
        using var connection = DatabaseConnections.Open(path, SqliteOpenMode.ReadOnly, null);
        return DatabaseConnections.ReadVersion(connection);
    }
}
