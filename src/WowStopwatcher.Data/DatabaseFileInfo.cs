namespace WowStopwatcher.Data;

/// <summary>What <see cref="DatabaseMaintenance.Inspect"/> found in a database file, read-only.</summary>
/// <param name="Format">The format judged from the file header. An <see cref="DatabaseFileFormat.Encrypted"/> file without a key file may also be garbage.</param>
/// <param name="SchemaVersion">The <c>user_version</c>, or null when it could not be read (no file, encrypted and no or a wrong key, damaged).</param>
/// <param name="HasKeyFile">True when a key file exists next to the database.</param>
/// <param name="DatabaseId">The database id from the key file, or null when there is no readable key file.</param>
/// <param name="Problem">
/// Why <paramref name="SchemaVersion"/> is null or the key file is unusable: <see cref="DatabaseProblem.KeyRequired"/> (encrypted, no key given),
/// <see cref="DatabaseProblem.KeyRejected"/>, <see cref="DatabaseProblem.Damaged"/>, <see cref="DatabaseProblem.Unavailable"/> or
/// <see cref="DatabaseProblem.KeyFileDamaged"/>. Null when nothing is wrong. A missing file has no problem.
/// </param>
public sealed record DatabaseFileInfo(
    DatabaseFileFormat Format,
    int? SchemaVersion,
    bool HasKeyFile,
    Guid? DatabaseId,
    DatabaseProblem? Problem);
