using WowStopwatcher.Core.Security;
using WowStopwatcher.Data;

namespace WowStopwatcher.BuildTool.Database;

/// <summary>
/// Keeps one decrypted copy of a database in a private folder under the temp folder (owner-only on Unix)
/// and deletes only the file and folder it created.
/// </summary>
public sealed class PlainCopyStore
{
    /// <summary>Replaces the current copy with a new one made from <paramref name="databasePath"/> and returns its full path.</summary>
    public string Create(string databasePath, DatabaseKey? key)
    {
        Delete();
        var name = Path.GetFileNameWithoutExtension(databasePath);
        var folder = Directory.CreateTempSubdirectory("WowStopwatcher.BuildTool-").FullName;
        _folder = folder;
        var target = Path.Combine(folder, $"{name}-plain-{DateTime.Now:yyyyMMdd-HHmmss}.db");
        _current = target;
        DatabaseMaintenance.CreatePlainCopy(databasePath, key, target);
        return target;
    }

    private string? _current;
    private string? _folder;

    /// <summary>Deletes the copy and its folder this store created, if any. Failures are ignored (the file may be open in an editor).</summary>
    public void Delete()
    {
        var path = _current;
        var folder = _folder;
        _current = null;
        _folder = null;
        if (path is null)
        {
            return;
        }

        foreach (var file in new[] { path, path + "-journal", path + "-wal", path + "-shm" })
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Best effort: a locked temp file is harmless.
            }
        }

        if (folder is null)
        {
            return;
        }

        try
        {
            Directory.Delete(folder, recursive: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: a folder that is not empty or is in use is left as is.
        }
    }
}
