namespace WowStopwatcher.Data;

/// <summary>What <see cref="DatabaseMaintenance.Migrate"/> did.</summary>
/// <param name="FromVersion">The schema version before.</param>
/// <param name="ToVersion">The schema version now.</param>
/// <param name="BackupPath">Full path of the verified backup made first (<c>backups/&lt;name&gt;-v&lt;FromVersion&gt;.db</c>).</param>
public sealed record MigrationResult(int FromVersion, int ToVersion, string BackupPath);
