using Microsoft.Data.Sqlite;
using WowStopwatcher.Core.Security;

namespace WowStopwatcher.Data;

/// <summary>Verified backups of a database file made before its schema is changed.</summary>
internal static class DatabaseBackups
{
    /// <summary>
    /// Copies the database to <c>backups/&lt;name&gt;-v&lt;version&gt;.db</c> and verifies the copy. Never overwrites a file.
    /// An encrypted database is copied with the same key and its key file goes next to the copy (<see cref="DatabaseKeyFile.PathFor"/>).
    /// Throws <see cref="DatabaseOpenException"/> (<see cref="DatabaseProblem.BackupFailed"/>) and leaves no partial copy when it fails.
    /// </summary>
    /// <param name="path">Full path of the database.</param>
    /// <param name="key">The database key, or null for a plain database.</param>
    /// <param name="version">The schema version the file has now.</param>
    public static string Create(string path, DatabaseKey? key, int version)
    {
        string? created = null;
        string? createdKeyFile = null;
        try
        {
            var folder = Path.Combine(Path.GetDirectoryName(path)!, "backups");
            Directory.CreateDirectory(folder);

            var baseName = $"{Path.GetFileNameWithoutExtension(path)}-v{version}";
            var target = Path.Combine(folder, baseName + ".db");
            for (var n = 2; File.Exists(target); n++)
            {
                target = Path.Combine(folder, $"{baseName}-{n}.db");
            }

            created = target;
            using (var source = DatabaseConnections.Open(path, SqliteOpenMode.ReadOnly, key))
            using (var destination = DatabaseConnections.Open(target, SqliteOpenMode.ReadWriteCreate, key))
            {
                source.BackupDatabase(destination);
            }

            using (var check = DatabaseConnections.Open(target, SqliteOpenMode.ReadOnly, key))
            {
                var backupVersion = DatabaseConnections.ReadVersion(check);
                if (backupVersion != version)
                {
                    throw new InvalidDataException($"Backup has schema version {backupVersion}, expected {version}.");
                }

                var result = DatabaseConnections.Scalar(check, "PRAGMA quick_check;") as string;
                if (result != "ok")
                {
                    throw new InvalidDataException($"Backup integrity check failed: {result}");
                }
            }

            var sourceKeyFile = DatabaseKeyFile.PathFor(path);
            if (key is not null && File.Exists(sourceKeyFile))
            {
                createdKeyFile = DatabaseKeyFile.PathFor(target);
                File.Copy(sourceKeyFile, createdKeyFile, overwrite: false);
            }

            return target;
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (created is not null)
            {
                try
                {
                    File.Delete(created);
                    if (createdKeyFile is not null)
                    {
                        File.Delete(createdKeyFile);
                    }
                }
                catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
                {
                    // Best effort: a partial backup we could not remove is left in place.
                }
            }

            throw new DatabaseOpenException(DatabaseProblem.BackupFailed, path, "A backup could not be made before updating the database.", ex);
        }
    }
}
