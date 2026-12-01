namespace WowStopwatcher.Data.Tests;

public sealed class FreshStartTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 11, 14, 30, 5, TimeSpan.Zero);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "wowsw-fresh-" + Guid.NewGuid().ToString("N"));

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private DatabaseTransfer Transfer => new(new FixedTimeProvider(Now));

    private string Db => Path.Combine(_folder, "wowstopwatcher.db");

    public FreshStartTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, true);

    private void WriteOriginals()
    {
        File.WriteAllBytes(Db, [1, 2, 3, 4]);
        File.WriteAllBytes(Db + "-wal", [5, 6]);
        File.WriteAllBytes(Db + "-shm", [7]);
        File.WriteAllText(DatabaseKeyFile.PathFor(Db), "key");
    }

    [Fact]
    public void MovesTheDatabaseWithItsSidecarsAndKeyFile()
    {
        WriteOriginals();

        var backup = Transfer.MoveAsideForFreshStart(Db);

        Assert.Equal(Path.Combine(_folder, "backups", "wowstopwatcher-before-fresh-20261111-143005.db"), backup);
        Assert.False(File.Exists(Db));
        Assert.False(File.Exists(Db + "-wal"));
        Assert.False(File.Exists(Db + "-shm"));
        Assert.False(File.Exists(DatabaseKeyFile.PathFor(Db)));
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(backup));
        Assert.Equal(new byte[] { 5, 6 }, File.ReadAllBytes(backup + "-wal"));
        Assert.Equal(new byte[] { 7 }, File.ReadAllBytes(backup + "-shm"));
        Assert.Equal("key", File.ReadAllText(DatabaseKeyFile.PathFor(backup)));
    }

    [Fact]
    public void WithoutSidecars_MovesOnlyTheDatabase()
    {
        File.WriteAllBytes(Db, [1]);

        var backup = Transfer.MoveAsideForFreshStart(Db);

        Assert.False(File.Exists(Db));
        Assert.True(File.Exists(backup));
        Assert.False(File.Exists(backup + "-wal"));
        Assert.False(File.Exists(DatabaseKeyFile.PathFor(backup)));
    }

    [Fact]
    public void DoesNotClashWithAnExistingBackup()
    {
        File.WriteAllBytes(Db, [1]);
        var first = Transfer.MoveAsideForFreshStart(Db);
        File.WriteAllBytes(Db, [2]);

        var second = Transfer.MoveAsideForFreshStart(Db);

        Assert.NotEqual(first, second);
        Assert.EndsWith("-2.db", second);
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(first));
        Assert.Equal(new byte[] { 2 }, File.ReadAllBytes(second));
    }

    [Fact]
    public void MissingDatabase_Throws()
    {
        var ex = Assert.Throws<DatabaseTransferException>(() => Transfer.MoveAsideForFreshStart(Db));

        Assert.Equal(TransferErrorCode.SourceMissing, ex.Code);
    }

    [Fact]
    public void BackupIsNotDeletedByTheBackupCleaner()
    {
        File.WriteAllBytes(Db, [1]);
        var backup = Transfer.MoveAsideForFreshStart(Db);
        File.SetLastWriteTimeUtc(backup, Now.UtcDateTime.AddDays(-365));

        new DatabaseBackupCleaner(Db, new FixedTimeProvider(Now)).DeleteOlderThan(TimeSpan.FromDays(7));

        Assert.True(File.Exists(backup));
    }
}
