namespace WowStopwatcher.Data;

/// <summary>The database file cannot be used safely. The file has not been modified.</summary>
public sealed class DatabaseOpenException : Exception
{
    /// <param name="databasePath">The database file when <paramref name="path"/> is another file (the key file); null means <paramref name="path"/> is the database.</param>
    public DatabaseOpenException(DatabaseProblem problem, string path, string message, Exception? inner = null, string? databasePath = null)
        : base(message, inner)
    {
        Problem = problem;
        Path = path;
        DatabasePath = databasePath ?? path;
    }

    public DatabaseProblem Problem { get; }

    /// <summary>Full path of the database file, or of the file the problem is about (the key file for key file problems).</summary>
    public string Path { get; }

    /// <summary>Full path of the database file itself.</summary>
    public string DatabasePath { get; }
}
