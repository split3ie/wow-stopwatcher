using Microsoft.Data.Sqlite;
using WowStopwatcher.Core.Security;

namespace WowStopwatcher.Data;

/// <summary>
/// A SQLite database file. An existing file is first inspected read-only (newer schema, damage); if it cannot be used
/// a <see cref="DatabaseOpenException"/> is thrown and the file is left untouched. An existing database of an older schema
/// is backed up and verified (<c>backups/&lt;name&gt;-v&lt;old&gt;.db</c>) before it is migrated; if that fails nothing is migrated.
/// Otherwise creates the folder and file, enables WAL, and migrates the schema using <c>PRAGMA user_version</c>. Every <see cref="OpenConnection"/> call returns a new, non-pooled connection
/// with foreign keys enabled; the caller disposes it. With a <see cref="DatabaseKey"/> the file is encrypted (see <see cref="DatabaseConnections"/>);
/// without one it must be a plain database, and the format of an existing file is checked first (<see cref="DatabaseProblem.KeyRequired"/>,
/// <see cref="DatabaseProblem.NotEncrypted"/>, <see cref="DatabaseProblem.KeyRejected"/>).
/// </summary>
public sealed class SqliteDatabase
{
    /// <summary>Current schema version.</summary>
    public const int LatestSchemaVersion = 20;

    private readonly DatabaseKey? _key;

    /// <summary>Opens (creating if needed) the plain database at <paramref name="path"/> and migrates it.</summary>
    public SqliteDatabase(string path)
        : this(path, null, true)
    {
    }

    /// <summary>Opens (creating if needed) the encrypted database at <paramref name="path"/> with <paramref name="key"/> and migrates it.</summary>
    public SqliteDatabase(string path, DatabaseKey key)
        : this(path, key, true)
    {
    }

    private SqliteDatabase(string path, DatabaseKey? key, bool _)
    {
        _key = key;
        Path = System.IO.Path.GetFullPath(path);
        var folder = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
        }

        CheckFormat();

        if (File.Exists(Path))
        {
            var version = Inspect();
            if (version is >= 1 and < LatestSchemaVersion)
            {
                BackupPath = Backup(version);
            }
        }

        Migrate();
    }

    /// <summary>Full path of the database file.</summary>
    public string Path { get; }

    /// <summary>True when the database is opened with a key.</summary>
    public bool IsEncrypted => _key is not null;

    /// <summary>Full path of the backup made before migrating, or null when none was needed.</summary>
    public string? BackupPath { get; }

    /// <summary>%AppData%\WowStopwatcher\wowstopwatcher.db</summary>
    public static string DefaultPath { get; } = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "WowStopwatcher",
        "wowstopwatcher.db");

    /// <summary>Creates a database at <see cref="DefaultPath"/>.</summary>
    public static SqliteDatabase OpenDefault() => new(DefaultPath);

    /// <summary>Opens a new connection. Dispose it after use.</summary>
    public SqliteConnection OpenConnection()
    {
        return DatabaseConnections.Open(Path, SqliteOpenMode.ReadWriteCreate, _key, foreignKeys: true);
    }

    /// <summary>Compares the file header with what this instance was asked to open, before SQLite touches the file.</summary>
    private void CheckFormat()
    {
        DatabaseFileFormat format;
        try
        {
            format = DatabaseFormatDetector.Detect(Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DatabaseOpenException(DatabaseProblem.Unavailable, Path, "The database file could not be opened.", ex);
        }

        // A plain open of a non-SQLite file stays "Damaged"; only a file with a key file next to it is taken for an encrypted database.
        if (_key is null && format == DatabaseFileFormat.Encrypted && File.Exists(DatabaseKeyFile.PathFor(Path)))
        {
            throw new DatabaseOpenException(DatabaseProblem.KeyRequired, Path, "The database file is encrypted and no key was given.");
        }

        if (_key is not null && format == DatabaseFileFormat.Plain)
        {
            throw new DatabaseOpenException(DatabaseProblem.NotEncrypted, Path, "The database file is not encrypted.");
        }
    }

    /// <summary>The schema version stored in the file.</summary>
    public int GetSchemaVersion()
    {
        using var connection = OpenConnection();
        return ReadVersion(connection);
    }

    /// <summary>Checks an existing file with a read-only connection, so nothing is written. Returns its schema version.</summary>
    private int Inspect()
    {
        try
        {
            using var connection = DatabaseConnections.Open(Path, SqliteOpenMode.ReadOnly, _key);

            var version = ReadVersion(connection);
            if (version > LatestSchemaVersion)
            {
                throw NewerVersion(version);
            }

            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA quick_check;";
            var result = command.ExecuteScalar() as string;
            if (result != "ok")
            {
                throw new DatabaseOpenException(DatabaseProblem.Damaged, Path, $"Database integrity check failed: {result}");
            }

            return version;
        }
        catch (DatabaseOpenException)
        {
            throw;
        }
        catch (SqliteException ex)
        {
            throw Classify(ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DatabaseOpenException(DatabaseProblem.Unavailable, Path, "The database file could not be opened.", ex);
        }
    }

    private string Backup(int version) => DatabaseBackups.Create(Path, _key, version);

    private DatabaseOpenException NewerVersion(int version) => new(
        DatabaseProblem.NewerVersion,
        Path,
        $"Database schema version {version} is newer than this app supports ({LatestSchemaVersion}).");

    private DatabaseOpenException Classify(SqliteException ex) => Classify(Path, _key, ex);

    /// <summary>Maps a SQLite failure on opening or reading the file at <paramref name="path"/> to a <see cref="DatabaseOpenException"/>.</summary>
    internal static DatabaseOpenException Classify(string path, DatabaseKey? key, SqliteException ex) => (ex.SqliteErrorCode, key) switch
    {
        // An encrypted file that does not decode: the key is wrong (a damaged encrypted file looks the same).
        (26, not null) => new DatabaseOpenException(DatabaseProblem.KeyRejected, path, "The database key was rejected.", ex),
        (11 or 26, _) => new DatabaseOpenException(DatabaseProblem.Damaged, path, "The database file is damaged.", ex),
        _ => new DatabaseOpenException(DatabaseProblem.Unavailable, path, "The database file could not be opened.", ex),
    };

    private void Migrate()
    {
        try
        {
            MigrateCore();
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is 11 or 26)
        {
            throw Classify(ex);
        }
    }

    private void MigrateCore()
    {
        using var connection = OpenConnection();

        var version = ReadVersion(connection);
        if (version > LatestSchemaVersion)
        {
            throw NewerVersion(version);
        }

        Execute(connection, "PRAGMA journal_mode = WAL;");

        for (var next = version + 1; next <= LatestSchemaVersion; next++)
        {
            SchemaMigrations.Up(connection, next);
        }
    }

    private static int ReadVersion(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(command.ExecuteScalar());
    }

    private static void Execute(SqliteConnection connection, string sql, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
