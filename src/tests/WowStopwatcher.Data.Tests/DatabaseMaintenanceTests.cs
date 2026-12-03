using Microsoft.Data.Sqlite;
using WowStopwatcher.Core.Security;

namespace WowStopwatcher.Data.Tests;

public sealed class DatabaseMaintenanceTests : EncryptionTestBase
{
    // ---- Inspect ----

    [Fact]
    public void Inspect_ReportsMissingPlainAndEncryptedFiles()
    {
        var missing = DatabaseMaintenance.Inspect(DbPath);
        Assert.Equal(DatabaseFileFormat.Missing, missing.Format);
        Assert.Null(missing.SchemaVersion);
        Assert.Null(missing.Problem);

        CreatePlain();
        var plain = DatabaseMaintenance.Inspect(DbPath);
        Assert.Equal(DatabaseFileFormat.Plain, plain.Format);
        Assert.Equal(SqliteDatabase.LatestSchemaVersion, plain.SchemaVersion);
        Assert.False(plain.HasKeyFile);

        var encrypted = Path.Combine(Folder, "enc", "wowstopwatcher.db");
        var key = CreateEncrypted(encrypted, out var id, out _);

        var noKey = DatabaseMaintenance.Inspect(encrypted);
        Assert.Equal(DatabaseFileFormat.Encrypted, noKey.Format);
        Assert.Null(noKey.SchemaVersion);
        Assert.True(noKey.HasKeyFile);
        Assert.Equal(id, noKey.DatabaseId);
        Assert.Equal(DatabaseProblem.KeyRequired, noKey.Problem);

        Assert.Equal(SqliteDatabase.LatestSchemaVersion, DatabaseMaintenance.Inspect(encrypted, key).SchemaVersion);

        var wrong = DatabaseMaintenance.Inspect(encrypted, DatabaseKey.Generate());
        Assert.Null(wrong.SchemaVersion);
        Assert.Equal(DatabaseProblem.KeyRejected, wrong.Problem);
    }

    // ---- FindKey ----

    [Fact]
    public void FindKey_FromStore_ReturnsTheKey()
    {
        var key = CreateEncrypted(DbPath, out var id, out _);
        var store = new FakeStore { IsAvailable = true };
        store.Keys[id] = key;

        var lookup = DatabaseMaintenance.FindKey(DbPath, store);

        Assert.Equal(DatabaseKeyStatus.Found, lookup.Status);
        Assert.True(key.KeyEquals(lookup.Key));
        Assert.Equal(id, lookup.DatabaseId);
    }

    [Fact]
    public void FindKey_StoreWithoutUsableKey_NeedsTheRecoveryCode()
    {
        CreateEncrypted(DbPath, out var id, out _);

        Assert.Equal(DatabaseKeyStatus.KeyNeeded, DatabaseMaintenance.FindKey(DbPath, new FakeStore { IsAvailable = true }).Status);
        Assert.Equal(DatabaseKeyStatus.KeyNeeded, DatabaseMaintenance.FindKey(DbPath, new FakeStore { IsAvailable = false }).Status);
        Assert.Equal(DatabaseKeyStatus.KeyNeeded, DatabaseMaintenance.FindKey(DbPath, new FakeStore { IsAvailable = true, Throws = true }).Status);

        var wrongKey = new FakeStore { IsAvailable = true };
        wrongKey.Keys[id] = DatabaseKey.Generate();
        Assert.Equal(DatabaseKeyStatus.KeyNeeded, DatabaseMaintenance.FindKey(DbPath, wrongKey).Status);
    }

    [Fact]
    public void FindKey_FromRecoveryCode_AcceptsTheRightCodeOnly()
    {
        var key = CreateEncrypted(DbPath, out _, out var code);

        var found = DatabaseMaintenance.FindKey(DbPath, code);
        Assert.Equal(DatabaseKeyStatus.Found, found.Status);
        Assert.True(key.KeyEquals(found.Key));

        Assert.Equal(DatabaseKeyStatus.WrongCode, DatabaseMaintenance.FindKey(DbPath, RecoveryCode.Generate()).Status);
        Assert.Equal(DatabaseKeyStatus.WrongCode, DatabaseMaintenance.FindKey(DbPath, "nonsense").Status);
    }

    [Fact]
    public void FindKey_ReportsMissingFilesAndKeyFiles()
    {
        var store = new FakeStore { IsAvailable = true };
        Assert.Equal(DatabaseKeyStatus.FileMissing, DatabaseMaintenance.FindKey(DbPath, store).Status);

        CreatePlain();
        Assert.Equal(DatabaseKeyStatus.NotEncrypted, DatabaseMaintenance.FindKey(DbPath, store).Status);

        var encrypted = Path.Combine(Folder, "enc", "wowstopwatcher.db");
        CreateEncrypted(encrypted, out _, out var code);
        var keyFile = DatabaseKeyFile.PathFor(encrypted);

        File.WriteAllText(keyFile, "not json");
        Assert.Equal(DatabaseKeyStatus.KeyFileDamaged, DatabaseMaintenance.FindKey(encrypted, store).Status);
        Assert.Equal(DatabaseKeyStatus.KeyFileDamaged, DatabaseMaintenance.FindKey(encrypted, code).Status);

        File.Delete(keyFile);
        Assert.Equal(DatabaseKeyStatus.KeyFileMissing, DatabaseMaintenance.FindKey(encrypted, store).Status);
        Assert.Equal(DatabaseKeyStatus.KeyFileMissing, DatabaseMaintenance.FindKey(encrypted, code).Status);
    }

    // ---- Migrate ----

    [Fact]
    public void Migrate_MakesAVerifiedBackupAndReturnsIt()
    {
        CreatePlain();

        var result = DatabaseMaintenance.Migrate(DbPath, null, 10);

        Assert.Equal(SqliteDatabase.LatestSchemaVersion, result.FromVersion);
        Assert.Equal(10, result.ToVersion);
        Assert.Equal(Path.Combine(BackupsFolder, $"wowstopwatcher-v{SqliteDatabase.LatestSchemaVersion}.db"), result.BackupPath);
        using var backup = DatabaseConnections.Open(result.BackupPath, SqliteOpenMode.ReadOnly, null);
        Assert.Equal(SqliteDatabase.LatestSchemaVersion, DatabaseConnections.ReadVersion(backup));
        Assert.Equal(2L, Scalar(backup, "SELECT count(*) FROM sessions"));
        Assert.Equal(10, DatabaseMaintenance.Inspect(DbPath).SchemaVersion);
    }

    [Fact]
    public void Migrate_UpgradesAnOlderDatabase()
    {
        CreatePlain();
        DatabaseMaintenance.Migrate(DbPath, null, 5);

        var result = DatabaseMaintenance.Migrate(DbPath, null, 12);

        Assert.Equal(5, result.FromVersion);
        Assert.Equal(12, DatabaseMaintenance.Inspect(DbPath).SchemaVersion);
        Assert.EndsWith("wowstopwatcher-v5.db", result.BackupPath);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(SqliteDatabase.LatestSchemaVersion + 1)]
    public void Migrate_RefusesTargetsOutOfRange(int target)
    {
        CreatePlain();

        Assert.Throws<ArgumentOutOfRangeException>(() => DatabaseMaintenance.Migrate(DbPath, null, target));

        Assert.False(Directory.Exists(BackupsFolder));
    }

    [Fact]
    public void Migrate_RefusesTheCurrentVersionAndNewerFiles()
    {
        CreatePlain();
        Assert.Throws<ArgumentException>(() => DatabaseMaintenance.Migrate(DbPath, null, SqliteDatabase.LatestSchemaVersion));

        using (var connection = DatabaseConnections.Open(DbPath, SqliteOpenMode.ReadWrite, null))
        {
            Exec(connection, $"PRAGMA user_version = {SqliteDatabase.LatestSchemaVersion + 1};");
        }

        var ex = Assert.Throws<DatabaseOpenException>(() => DatabaseMaintenance.Migrate(DbPath, null, 5));
        Assert.Equal(DatabaseProblem.NewerVersion, ex.Problem);
        Assert.False(Directory.Exists(BackupsFolder));
    }

    [Fact]
    public void Migrate_ChangesNothingWhenTheBackupFails()
    {
        CreatePlain();
        File.WriteAllText(BackupsFolder, "a file where the backups folder should be");

        var ex = Assert.Throws<DatabaseOpenException>(() => DatabaseMaintenance.Migrate(DbPath, null, 5));

        Assert.Equal(DatabaseProblem.BackupFailed, ex.Problem);
        Assert.Equal(SqliteDatabase.LatestSchemaVersion, DatabaseMaintenance.Inspect(DbPath).SchemaVersion);
    }

    [Fact]
    public void Migrate_RefusesWrongKeyAndMissingKey()
    {
        CreateEncrypted(DbPath, out _, out _);

        Assert.Equal(DatabaseProblem.KeyRequired, Assert.Throws<DatabaseOpenException>(() => DatabaseMaintenance.Migrate(DbPath, null, 5)).Problem);
        Assert.Equal(DatabaseProblem.KeyRejected, Assert.Throws<DatabaseOpenException>(() => DatabaseMaintenance.Migrate(DbPath, DatabaseKey.Generate(), 5)).Problem);
        Assert.False(Directory.Exists(BackupsFolder));
    }

    [Fact]
    public void Migrate_WorksOnAnEncryptedDatabase()
    {
        var key = CreateEncrypted(DbPath, out _, out _);

        var down = DatabaseMaintenance.Migrate(DbPath, key, 8);

        Assert.Equal(DatabaseFileFormat.Encrypted, DatabaseFormatDetector.Detect(DbPath));
        Assert.Equal(8, DatabaseMaintenance.Inspect(DbPath, key).SchemaVersion);
        Assert.True(File.Exists(down.BackupPath));
        Assert.True(File.Exists(DatabaseKeyFile.PathFor(down.BackupPath)));
        using (var backup = OpenRaw(down.BackupPath, key))
        {
            Assert.Equal(SqliteDatabase.LatestSchemaVersion, DatabaseConnections.ReadVersion(backup));
        }

        DatabaseMaintenance.Migrate(DbPath, key, SqliteDatabase.LatestSchemaVersion);
        Assert.Equal(SqliteDatabase.LatestSchemaVersion, DatabaseMaintenance.Inspect(DbPath, key).SchemaVersion);
        using var read = OpenRaw(DbPath, key);
        Assert.Equal(2L, Scalar(read, "SELECT count(*) FROM sessions"));
    }

    // ---- DowngradeToCopy ----

    [Fact]
    public void DowngradeToCopy_WritesANewFileAndLeavesTheSourceAlone()
    {
        CreatePlain();
        var target = Path.Combine(Folder, "wowstopwatcher_v8.db");

        var result = DatabaseMaintenance.DowngradeToCopy(DbPath, null, 8, target);

        Assert.Equal(target, result);
        Assert.Equal(8, DatabaseMaintenance.Inspect(target).SchemaVersion);
        Assert.Equal(SqliteDatabase.LatestSchemaVersion, DatabaseMaintenance.Inspect(DbPath).SchemaVersion);
        Assert.False(Directory.Exists(BackupsFolder));
        Assert.Empty(Directory.GetFiles(Folder, "*.tmp*"));
        using var read = OpenRaw(target, null);
        Assert.Equal(2L, Scalar(read, "SELECT count(*) FROM sessions"));
    }

    [Fact]
    public void DowngradeToCopy_OfAnEncryptedDatabase_GivesAnEncryptedCopyWithTheKeyFile()
    {
        var key = CreateEncrypted(DbPath, out var id, out _);
        var target = Path.Combine(Folder, "copy", "wowstopwatcher_v8.db");

        DatabaseMaintenance.DowngradeToCopy(DbPath, key, 8, target);

        Assert.Equal(DatabaseFileFormat.Encrypted, DatabaseFormatDetector.Detect(target));
        Assert.Equal(8, DatabaseMaintenance.Inspect(target, key).SchemaVersion);
        Assert.Equal(id, DatabaseKeyFile.Read(target)?.DatabaseId);
        Assert.Equal(SqliteDatabase.LatestSchemaVersion, DatabaseMaintenance.Inspect(DbPath, key).SchemaVersion);
        Assert.Empty(Directory.GetFiles(Path.Combine(Folder, "copy"), "*.tmp*"));
    }

    [Fact]
    public void DowngradeToCopy_RefusesAnExistingTargetAndTheSourceItself()
    {
        CreatePlain();
        var target = Path.Combine(Folder, "existing.db");
        File.WriteAllText(target, "keep me");

        Assert.Throws<IOException>(() => DatabaseMaintenance.DowngradeToCopy(DbPath, null, 8, target));
        Assert.Equal("keep me", File.ReadAllText(target));
        Assert.Throws<ArgumentException>(() => DatabaseMaintenance.DowngradeToCopy(DbPath, null, 8, DbPath));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(SqliteDatabase.LatestSchemaVersion)]
    [InlineData(SqliteDatabase.LatestSchemaVersion + 1)]
    public void DowngradeToCopy_RefusesInvalidVersions(int target)
    {
        CreatePlain();
        var file = Path.Combine(Folder, "x.db");

        Assert.Throws<ArgumentOutOfRangeException>(() => DatabaseMaintenance.DowngradeToCopy(DbPath, null, target, file));
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void DowngradeToCopy_LeavesNothingBehindOnFailure()
    {
        CreateEncrypted(DbPath, out _, out _);
        var target = Path.Combine(Folder, "copy", "wowstopwatcher_v8.db");

        Assert.Throws<DatabaseOpenException>(() => DatabaseMaintenance.DowngradeToCopy(DbPath, DatabaseKey.Generate(), 8, target));

        Assert.False(File.Exists(target));
        Assert.False(File.Exists(DatabaseKeyFile.PathFor(target)));
        Assert.False(Directory.Exists(Path.Combine(Folder, "copy")));
    }

    // ---- CreatePlainCopy ----

    [Fact]
    public void CreatePlainCopy_OfAnEncryptedDatabase_OpensWithoutAKeyAndLeavesTheSourceAlone()
    {
        var key = CreateEncrypted(DbPath, out _, out _);
        var target = Path.Combine(Folder, "out", "copy.db");

        DatabaseMaintenance.CreatePlainCopy(DbPath, key, target);

        Assert.True(HasPlainHeader(target));
        using (var copy = OpenRaw(target, null))
        {
            Assert.Equal(SqliteDatabase.LatestSchemaVersion, DatabaseConnections.ReadVersion(copy));
            Assert.Equal(2L, Scalar(copy, "SELECT count(*) FROM sessions"));
            Assert.Equal("ok", Scalar(copy, "PRAGMA quick_check"));
            Assert.Equal("delete", Scalar(copy, "PRAGMA journal_mode"));
        }

        Assert.Equal(DatabaseFileFormat.Encrypted, DatabaseFormatDetector.Detect(DbPath));
        Assert.Equal(SqliteDatabase.LatestSchemaVersion, DatabaseMaintenance.Inspect(DbPath, key).SchemaVersion);
        Assert.Equal([target], Directory.GetFiles(Path.GetDirectoryName(target)!));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(target)!, "*-wal"));
    }

    [Fact]
    public void CreatePlainCopy_OfAPlainDatabase_IsAStandaloneCopy()
    {
        CreatePlain();
        var target = Path.Combine(Folder, "copy.db");

        DatabaseMaintenance.CreatePlainCopy(DbPath, null, target);

        using var copy = OpenRaw(target, null);
        Assert.Equal(2L, Scalar(copy, "SELECT count(*) FROM sessions"));
        Assert.Equal("delete", Scalar(copy, "PRAGMA journal_mode"));
    }

    [Fact]
    public void CreatePlainCopy_RefusesAnExistingTargetAndAWrongKey()
    {
        var key = CreateEncrypted(DbPath, out _, out _);
        var target = Path.Combine(Folder, "copy.db");
        File.WriteAllText(target, "mine");

        Assert.Throws<IOException>(() => DatabaseMaintenance.CreatePlainCopy(DbPath, key, target));
        Assert.Equal("mine", File.ReadAllText(target));

        var other = Path.Combine(Folder, "other.db");
        var ex = Assert.Throws<DatabaseOpenException>(() => DatabaseMaintenance.CreatePlainCopy(DbPath, DatabaseKey.Generate(), other));
        Assert.Equal(DatabaseProblem.KeyRejected, ex.Problem);
        Assert.False(File.Exists(other));
        Assert.Empty(Directory.GetFiles(Folder, "*.tmp"));
    }

    // ---- ConnectionUri ----

    [Fact]
    public void ConnectionUri_Plain_IsThePath()
    {
        CreatePlain();

        Assert.Equal(DbPath, DatabaseMaintenance.ConnectionUri(DbPath, null));
    }

    [Fact]
    public void ConnectionUri_Encrypted_OpensWithMicrosoftDataSqlite()
    {
        var folder = Path.Combine(Folder, "my data #1");
        var path = Path.Combine(folder, "wowstopwatcher.db");
        var key = CreateEncrypted(path, out _, out _);

        var uri = DatabaseMaintenance.ConnectionUri(path, key);

        Assert.StartsWith("file:", uri);
        Assert.DoesNotContain('\\', uri);
        Assert.Contains("cipher=chacha20&key=x%27" + key.ToHex() + "%27", uri);
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = uri, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        connection.Open();
        Assert.Equal(SqliteDatabase.LatestSchemaVersion, DatabaseConnections.ReadVersion(connection));
        Assert.Equal(2L, Scalar(connection, "SELECT count(*) FROM sessions"));
    }

    // ---- Helpers ----

    /// <summary>Creates an encrypted database with the usual test rows and a key file; returns the key.</summary>
    private DatabaseKey CreateEncrypted(string path, out Guid databaseId, out string recoveryCode)
    {
        var key = DatabaseKey.Generate();
        databaseId = Guid.NewGuid();
        recoveryCode = RecoveryCode.Generate();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        DatabaseKeyFile.Write(path, new DatabaseKeyFileContents(databaseId, DatabaseKeyWrapper.Wrap(key, recoveryCode, iterations: 1000)));
        var database = new SqliteDatabase(path, key);
        using var connection = database.OpenConnection();
        Exec(connection, "INSERT INTO stopwatches (id, name, color, sort_order) VALUES ('a', 'English', '#2F6FEB', 0)");
        Exec(connection, "INSERT INTO sessions (stopwatch_id, start_utc, stop_utc) VALUES ('a', 1000, 2000), ('a', 3000, NULL)");
        return key;
    }

    private sealed class FakeStore : IDatabaseKeyStore
    {
        public Dictionary<Guid, DatabaseKey> Keys { get; } = [];

        public bool IsAvailable { get; init; }

        public bool Throws { get; init; }

        public DatabaseKey? Get(Guid databaseId) =>
            Throws ? throw new DatabaseKeyStoreException("fake failure") : Keys.GetValueOrDefault(databaseId);

        public void Save(Guid databaseId, DatabaseKey key) => Keys[databaseId] = key;

        public void Delete(Guid databaseId) => Keys.Remove(databaseId);
    }
}
