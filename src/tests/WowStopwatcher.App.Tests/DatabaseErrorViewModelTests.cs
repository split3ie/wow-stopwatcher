using WowStopwatcher.App.ViewModels;
using WowStopwatcher.Data;

namespace WowStopwatcher.App.Tests;

public sealed class DatabaseErrorViewModelTests
{
    [Theory]
    [InlineData(DatabaseProblem.NewerVersion, true)]
    [InlineData(DatabaseProblem.Damaged, true)]
    [InlineData(DatabaseProblem.KeyRejected, true)]
    [InlineData(DatabaseProblem.KeyRequired, true)]
    [InlineData(DatabaseProblem.KeyFileMissing, true)]
    [InlineData(DatabaseProblem.KeyFileDamaged, true)]
    [InlineData(DatabaseProblem.FolderMissing, false)]
    [InlineData(DatabaseProblem.LocationDamaged, false)]
    [InlineData(DatabaseProblem.Unavailable, false)]
    [InlineData(DatabaseProblem.BackupFailed, false)]
    [InlineData(DatabaseProblem.NotEncrypted, false)]
    [InlineData(DatabaseProblem.EncryptionConflict, false)]
    [InlineData(DatabaseProblem.EncryptionFailed, false)]
    public void CanStartFresh_ForProblem(DatabaseProblem problem, bool expected)
    {
        var viewModel = new DatabaseErrorViewModel(new DatabaseOpenException(problem, "x.db", "m"));

        Assert.Equal(expected, viewModel.CanStartFresh);
    }

    [Fact]
    public void KeyFileProblem_UsesTheDatabasePath_NotTheKeyFilePath()
    {
        var error = new DatabaseOpenException(DatabaseProblem.KeyFileMissing, "dir/wowstopwatcher.key.json", "m", databasePath: "dir/wowstopwatcher.db");
        var viewModel = new DatabaseErrorViewModel(error);

        Assert.Equal("dir/wowstopwatcher.db", viewModel.DatabasePath);
        Assert.Equal("dir/wowstopwatcher.key.json", viewModel.Path);
    }

    [Fact]
    public void ConfirmingFresh_HidesTheStartFreshButton()
    {
        var viewModel = new DatabaseErrorViewModel(new DatabaseOpenException(DatabaseProblem.Damaged, "x.db", "m"));
        Assert.True(viewModel.ShowStartFreshButton);

        viewModel.IsConfirmingFresh = true;

        Assert.False(viewModel.ShowStartFreshButton);
    }
}
