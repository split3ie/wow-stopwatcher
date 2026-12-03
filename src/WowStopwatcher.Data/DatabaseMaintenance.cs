using System.Text;
using Microsoft.Data.Sqlite;
using WowStopwatcher.Core.Security;

namespace WowStopwatcher.Data;

/// <summary>
/// Developer-tool operations on a database file: inspect it, find its key, move its schema to another version, make a decrypted copy and
/// build a connection URI. Nothing here is used by the app. The file must not be open in the app while it is migrated.
/// </summary>
public static class DatabaseMaintenance
{
    /// <summary>Reads the format, schema version and key file facts of <paramref name="path"/> without writing anything. <paramref name="key"/> is used only for an encrypted file.</summary>
    public static DatabaseFileInfo Inspect(string path, DatabaseKey? key = null)
    {
        var full = Path.GetFullPath(path);
        var format = DetectFormat(full);
        var usedKey = format == DatabaseFileFormat.Encrypted ? key : null;

        var hasKeyFile = File.Exists(DatabaseKeyFile.PathFor(full));
        Guid? databaseId = null;
        DatabaseProblem? problem = null;
        try
        {
            databaseId = DatabaseKeyFile.Read(full)?.DatabaseId;
        }
        catch (DatabaseKeyFileException)
        {
            problem = DatabaseProblem.KeyFileDamaged;
        }

        int? version = null;
        if (format == DatabaseFileFormat.Encrypted && key is null)
        {
            problem ??= DatabaseProblem.KeyRequired;
        }
        else if (format != DatabaseFileFormat.Missing)
        {
            try
            {
                using var connection = DatabaseConnections.Open(full, SqliteOpenMode.ReadOnly, usedKey);
                version = DatabaseConnections.ReadVersion(connection);
            }
            catch (SqliteException ex)
            {
                problem = SqliteDatabase.Classify(full, usedKey, ex).Problem;
            }
        }

        return new DatabaseFileInfo(format, version, hasKeyFile, databaseId, problem);
    }

    /// <summary>
    /// Finds the key of the encrypted database at <paramref name="path"/> the way the app does: the key file gives the database id,
    /// the key store gives the key by that id, and the key must open the file. A store without a working key gives <see cref="DatabaseKeyStatus.KeyNeeded"/>.
    /// </summary>
    public static DatabaseKeyLookup FindKey(string path, IDatabaseKeyStore keyStore)
    {
        var full = Path.GetFullPath(path);
        var contents = ReadKeyFile(full, out var early);
        if (contents is null)
        {
            return early!;
        }

        DatabaseKey? key = null;
        if (keyStore.IsAvailable)
        {
            try
            {
                key = keyStore.Get(contents.DatabaseId);
            }
            catch (DatabaseKeyStoreException)
            {
                // An unreadable store is the same as no entry: the recovery code is needed.
            }
        }

        return key is not null && DatabaseEncryption.KeyOpens(full, key)
            ? new DatabaseKeyLookup(DatabaseKeyStatus.Found, key, contents.DatabaseId)
            : new DatabaseKeyLookup(DatabaseKeyStatus.KeyNeeded, null, contents.DatabaseId);
    }

    /// <summary>
    /// Finds the key of the encrypted database at <paramref name="path"/> from its recovery code (the key file unwrapped with it; the key must open the file).
    /// Key derivation takes a moment, so call it off the UI thread.
    /// </summary>
    public static DatabaseKeyLookup FindKey(string path, string recoveryCode)
    {
        var full = Path.GetFullPath(path);
        var contents = ReadKeyFile(full, out var early);
        if (contents is null)
        {
            return early!;
        }

        var key = RecoveryCode.IsValid(recoveryCode) ? DatabaseKeyWrapper.TryUnwrap(contents.Wrapped, recoveryCode) : null;
        return key is not null && DatabaseEncryption.KeyOpens(full, key)
            ? new DatabaseKeyLookup(DatabaseKeyStatus.Found, key, contents.DatabaseId)
            : new DatabaseKeyLookup(DatabaseKeyStatus.WrongCode, null, contents.DatabaseId);
    }

    /// <summary>
    /// Moves the schema of the database at <paramref name="path"/> to <paramref name="targetVersion"/>, up or down one version at a time.
    /// A downgrade is lossy (see <see cref="SchemaMigrations"/>). A quick integrity check runs first and a verified backup is made
    /// (<see cref="DatabaseBackups"/>); if either fails nothing is changed. After a downgrade <c>PRAGMA foreign_key_check</c> must report nothing.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The target is below 1 or above <see cref="SqliteDatabase.LatestSchemaVersion"/>.</exception>
    /// <exception cref="ArgumentException">The database already has the target version.</exception>
    /// <exception cref="DatabaseOpenException">The file cannot be used (wrong key, damaged, newer than the app, backup failed).</exception>
    /// <exception cref="InvalidDataException">The foreign key check found rows after a downgrade; the backup is named in the message.</exception>
    public static MigrationResult Migrate(string path, DatabaseKey? key, int targetVersion)
    {
        if (targetVersion is < 1 or > SqliteDatabase.LatestSchemaVersion)
        {
            throw new ArgumentOutOfRangeException(nameof(targetVersion), targetVersion, $"The target version must be between 1 and {SqliteDatabase.LatestSchemaVersion}.");
        }

        var full = Path.GetFullPath(path);
        CheckFormat(full, key);
        var current = InspectForChange(full, key);
        if (current == targetVersion)
        {
            throw new ArgumentException($"The database already has schema version {targetVersion}.", nameof(targetVersion));
        }

        var backup = DatabaseBackups.Create(full, key, current);

        try
        {
            using var connection = DatabaseConnections.Open(full, SqliteOpenMode.ReadWrite, key, foreignKeys: true);
            if (targetVersion > current)
            {
                for (var next = current + 1; next <= targetVersion; next++)
                {
                    SchemaMigrations.Up(connection, next);
                }
            }
            else
            {
                for (var from = current; from > targetVersion; from--)
                {
                    SchemaMigrations.Down(connection, from);
                }

                using var check = connection.CreateCommand();
                check.CommandText = "PRAGMA foreign_key_check;";
                using var reader = check.ExecuteReader();
                if (reader.Read())
                {
                    throw new InvalidDataException($"The foreign key check reported problems after the downgrade. The backup before it is {backup}.");
                }
            }
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is 11 or 26)
        {
            throw SqliteDatabase.Classify(full, key, ex);
        }

        return new MigrationResult(current, targetVersion, backup);
    }

    /// <summary>
    /// Writes a copy of the database at <paramref name="path"/> to <paramref name="targetFile"/> with its schema moved down to <paramref name="targetVersion"/>
    /// (lossy, see <see cref="SchemaMigrations"/>). The source is only read. The copy is built in a temporary file next to the target (same key, so an
    /// encrypted source gives an encrypted copy), checked (foreign key check empty, quick check ok, version) and moved into place; for an encrypted source the key file
    /// is copied next to it, so the same key store entry and recovery code open it. Nothing is overwritten and nothing is left behind on failure. Returns the full target path.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The target is below 1 or not below the source's version.</exception>
    /// <exception cref="ArgumentException">The target file is the source itself.</exception>
    /// <exception cref="IOException">The target file or its key file already exists.</exception>
    /// <exception cref="DatabaseOpenException">The source cannot be used (wrong key, damaged, newer than the app).</exception>
    /// <exception cref="InvalidDataException">The copy failed verification after the downgrade.</exception>
    public static string DowngradeToCopy(string path, DatabaseKey? key, int targetVersion, string targetFile)
    {
        var full = Path.GetFullPath(path);
        var target = Path.GetFullPath(targetFile);
        if (string.Equals(full, target, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("The copy cannot replace the database itself.", nameof(targetFile));
        }

        if (targetVersion < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(targetVersion), targetVersion, "The target version must be at least 1.");
        }

        if (File.Exists(target))
        {
            throw new IOException($"The target file already exists: {target}");
        }

        CheckFormat(full, key);
        var current = InspectForChange(full, key);
        if (targetVersion >= current)
        {
            throw new ArgumentOutOfRangeException(nameof(targetVersion), targetVersion, $"The target version must be below the database's version {current}.");
        }

        var targetKeyFile = DatabaseKeyFile.PathFor(target);
        var sourceKeyFile = DatabaseKeyFile.PathFor(full);
        var copyKeyFile = key is not null && File.Exists(sourceKeyFile);
        if (copyKeyFile && File.Exists(targetKeyFile))
        {
            throw new IOException($"The key file of the target already exists: {targetKeyFile}");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var moved = false;
        var keyFileCopied = false;
        try
        {
            try
            {
                using (var source = DatabaseConnections.Open(full, SqliteOpenMode.ReadOnly, key))
                using (var destination = DatabaseConnections.Open(temp, SqliteOpenMode.ReadWriteCreate, key, foreignKeys: true))
                {
                    source.BackupDatabase(destination);
                    for (var from = current; from > targetVersion; from--)
                    {
                        SchemaMigrations.Down(destination, from);
                    }

                    using (var fk = destination.CreateCommand())
                    {
                        fk.CommandText = "PRAGMA foreign_key_check;";
                        using var reader = fk.ExecuteReader();
                        if (reader.Read())
                        {
                            throw new InvalidDataException("The foreign key check reported problems after the downgrade.");
                        }
                    }

                    var mode = DatabaseConnections.Scalar(destination, "PRAGMA journal_mode = DELETE;") as string;
                    if (!string.Equals(mode, "delete", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException($"The copy could not leave WAL mode (journal mode: {mode}).");
                    }
                }
            }
            catch (SqliteException ex)
            {
                throw SqliteDatabase.Classify(full, key, ex);
            }

            using (var check = DatabaseConnections.Open(temp, SqliteOpenMode.ReadOnly, key))
            {
                if (DatabaseConnections.ReadVersion(check) != targetVersion
                    || DatabaseConnections.Scalar(check, "PRAGMA quick_check;") as string != "ok")
                {
                    throw new InvalidDataException("The downgraded copy failed verification.");
                }
            }

            File.Move(temp, target);
            moved = true;
            if (copyKeyFile)
            {
                File.Copy(sourceKeyFile, targetKeyFile, overwrite: false);
                keyFileCopied = true;
            }

            return target;
        }
        catch
        {
            if (moved)
            {
                TryDelete(target);
                if (keyFileCopied)
                {
                    TryDelete(targetKeyFile);
                }
            }

            throw;
        }
        finally
        {
            foreach (var leftover in new[] { temp, temp + "-wal", temp + "-shm", temp + "-journal" })
            {
                TryDelete(leftover);
            }
        }
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: a leftover file is harmless.
        }
    }

    /// <summary>
    /// Writes a decrypted, standalone copy of the database to <paramref name="targetFile"/> (rollback journal, no -wal), openable by any SQLite tool.
    /// The source is only read. The copy is built in a temporary file next to the target and verified (opens without a key, same schema version,
    /// quick check ok) before it is moved into place. Throws <see cref="IOException"/> when the target already exists.
    /// </summary>
    public static void CreatePlainCopy(string path, DatabaseKey? key, string targetFile)
    {
        var full = Path.GetFullPath(path);
        var target = Path.GetFullPath(targetFile);
        if (string.Equals(full, target, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("The copy cannot replace the database itself.", nameof(targetFile));
        }

        if (File.Exists(target))
        {
            throw new IOException($"The target file already exists: {target}");
        }

        CheckFormat(full, key);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            int version;
            try
            {
                using var source = DatabaseConnections.Open(full, SqliteOpenMode.ReadOnly, key);
                version = DatabaseConnections.ReadVersion(source);
                using var destination = DatabaseConnections.Open(temp, SqliteOpenMode.ReadWriteCreate, key);
                source.BackupDatabase(destination);

                var mode = DatabaseConnections.Scalar(destination, "PRAGMA journal_mode = DELETE;") as string;
                if (!string.Equals(mode, "delete", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"The copy could not leave WAL mode (journal mode: {mode}).");
                }

                if (key is not null)
                {
                    // SQLite3 Multiple Ciphers removes the encryption when the new key is empty.
                    DatabaseConnections.Execute(destination, "PRAGMA rekey = '';");
                }
            }
            catch (SqliteException ex)
            {
                throw SqliteDatabase.Classify(full, key, ex);
            }

            using (var check = DatabaseConnections.Open(temp, SqliteOpenMode.ReadOnly, null))
            {
                if (DatabaseConnections.ReadVersion(check) != version
                    || DatabaseConnections.Scalar(check, "PRAGMA quick_check;") as string != "ok")
                {
                    throw new InvalidDataException("The decrypted copy failed verification.");
                }
            }

            if (DatabaseFormatDetector.Detect(temp) != DatabaseFileFormat.Plain)
            {
                throw new InvalidDataException("The copy is still encrypted.");
            }

            File.Move(temp, target);
        }
        finally
        {
            foreach (var leftover in new[] { temp, temp + "-wal", temp + "-shm", temp + "-journal" })
            {
                try
                {
                    File.Delete(leftover);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Best effort: a leftover temp file is harmless.
                }
            }
        }
    }

    /// <summary>
    /// A connection string data source for the database: the file path for a plain database, or for an encrypted one a SQLite3 Multiple Ciphers
    /// URI <c>file:&lt;path&gt;?cipher=chacha20&amp;key=x%27&lt;hex key&gt;%27</c> (the raw key form, like <c>PRAGMA key</c>) (forward slashes, special characters escaped). The URI contains the key: treat it as a secret.
    /// </summary>
    public static string ConnectionUri(string path, DatabaseKey? key)
    {
        var full = Path.GetFullPath(path);
        if (key is null)
        {
            return full;
        }

        var escaped = new StringBuilder();
        foreach (var ch in full.Replace('\\', '/'))
        {
            if (char.IsAsciiLetterOrDigit(ch) || ch is '/' or ':' or '-' or '_' or '.' or '~')
            {
                escaped.Append(ch);
            }
            else
            {
                foreach (var b in Encoding.UTF8.GetBytes(ch.ToString()))
                {
                    escaped.Append('%').Append(b.ToString("X2"));
                }
            }
        }

        return $"file:{escaped}?cipher={DatabaseConnections.Cipher}&key=x%27{key.ToHex()}%27";
    }

    private static DatabaseFileFormat DetectFormat(string full)
    {
        try
        {
            return DatabaseFormatDetector.Detect(full);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DatabaseOpenException(DatabaseProblem.Unavailable, full, "The database file could not be opened.", ex);
        }
    }

    /// <summary>Compares the file header with the key given, before SQLite touches the file.</summary>
    private static void CheckFormat(string full, DatabaseKey? key)
    {
        switch (DetectFormat(full))
        {
            case DatabaseFileFormat.Missing:
                throw new DatabaseOpenException(DatabaseProblem.Unavailable, full, "The database file does not exist.");
            case DatabaseFileFormat.Encrypted when key is null:
                throw new DatabaseOpenException(DatabaseProblem.KeyRequired, full, "The database file is encrypted and no key was given.");
            case DatabaseFileFormat.Plain when key is not null:
                throw new DatabaseOpenException(DatabaseProblem.NotEncrypted, full, "The database file is not encrypted.");
        }
    }

    /// <summary>Reads the schema version and runs a quick integrity check, read-only. Refuses a schema newer than the app and an empty one.</summary>
    private static int InspectForChange(string full, DatabaseKey? key)
    {
        try
        {
            using var connection = DatabaseConnections.Open(full, SqliteOpenMode.ReadOnly, key);
            var version = DatabaseConnections.ReadVersion(connection);
            if (version > SqliteDatabase.LatestSchemaVersion)
            {
                throw new DatabaseOpenException(
                    DatabaseProblem.NewerVersion, full, $"Database schema version {version} is newer than this app supports ({SqliteDatabase.LatestSchemaVersion}).");
            }

            if (version < 1)
            {
                throw new DatabaseOpenException(DatabaseProblem.Damaged, full, "The file has no WowStopwatcher schema (schema version 0).");
            }

            var result = DatabaseConnections.Scalar(connection, "PRAGMA quick_check;") as string;
            if (result != "ok")
            {
                throw new DatabaseOpenException(DatabaseProblem.Damaged, full, $"Database integrity check failed: {result}");
            }

            return version;
        }
        catch (SqliteException ex)
        {
            throw SqliteDatabase.Classify(full, key, ex);
        }
    }

    /// <summary>Reads the key file for a lookup. Returns null with <paramref name="early"/> set when no key can be found: plain or missing database, or a missing or damaged key file.</summary>
    private static DatabaseKeyFileContents? ReadKeyFile(string full, out DatabaseKeyLookup? early)
    {
        early = null;
        switch (DetectFormat(full))
        {
            case DatabaseFileFormat.Missing:
                early = new DatabaseKeyLookup(DatabaseKeyStatus.FileMissing);
                return null;
            case DatabaseFileFormat.Plain:
                early = new DatabaseKeyLookup(DatabaseKeyStatus.NotEncrypted);
                return null;
        }

        try
        {
            var contents = DatabaseKeyFile.Read(full);
            if (contents is null)
            {
                early = new DatabaseKeyLookup(DatabaseKeyStatus.KeyFileMissing);
            }

            return contents;
        }
        catch (DatabaseKeyFileException)
        {
            early = new DatabaseKeyLookup(DatabaseKeyStatus.KeyFileDamaged);
            return null;
        }
    }
}
