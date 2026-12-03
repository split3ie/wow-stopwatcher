namespace WowStopwatcher.Data;

/// <summary>Result of looking for the key of a database (<see cref="DatabaseMaintenance.FindKey(string, IDatabaseKeyStore)"/>).</summary>
public enum DatabaseKeyStatus
{
    /// <summary>The key was found and opens the database.</summary>
    Found,

    /// <summary>The database is not encrypted (a plain file): no key is needed.</summary>
    NotEncrypted,

    /// <summary>There is no database file.</summary>
    FileMissing,

    /// <summary>The key store has no working key for this database (no entry, store unavailable, or the key does not open the file): ask for the recovery code.</summary>
    KeyNeeded,

    /// <summary>The recovery code is malformed or does not unlock this database.</summary>
    WrongCode,

    /// <summary>The database is encrypted but has no key file next to it, so neither the key store nor a recovery code can be used.</summary>
    KeyFileMissing,

    /// <summary>The key file is damaged, unreadable or from a newer app version.</summary>
    KeyFileDamaged,
}
