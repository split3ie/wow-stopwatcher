using WowStopwatcher.Core.Security;

namespace WowStopwatcher.Data;

/// <summary>The outcome of looking for a database key.</summary>
/// <param name="Status">What was found.</param>
/// <param name="Key">The key when <paramref name="Status"/> is <see cref="DatabaseKeyStatus.Found"/>; otherwise null.</param>
/// <param name="DatabaseId">The database id from the key file when it could be read; otherwise null.</param>
public sealed record DatabaseKeyLookup(DatabaseKeyStatus Status, DatabaseKey? Key = null, Guid? DatabaseId = null);
