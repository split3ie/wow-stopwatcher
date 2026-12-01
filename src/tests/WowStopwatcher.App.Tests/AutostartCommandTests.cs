#if FEATURE_AUTOSTART
using WowStopwatcher.App.Features.Autostart;

namespace WowStopwatcher.App.Tests;

public class AutostartCommandTests
{
    [Theory]
    [InlineData(@"C:\src\WowStopwatcher.App\bin\Debug\net10.0\WowStopwatcher.App.exe")]
    [InlineData("/home/u/src/App/bin/Debug/net10.0/WowStopwatcher.App")]
    [InlineData(@"C:\src\App\BIN\debug\net10.0\App.exe")]
    public void Debug_build_output_is_not_registrable(string path) =>
        Assert.False(AutostartCommand.IsRegistrablePath(path));

    [Theory]
    [InlineData(@"C:\Program Files\WowStopwatcher\WowStopwatcher.exe")]
    [InlineData(@"C:\src\App\bin\Release\net10.0\win-x64\App.exe")]
    [InlineData(@"C:\Debug\WowStopwatcher.exe")]
    [InlineData(@"C:\bin\tools\Debug\WowStopwatcher.exe")]
    [InlineData("/opt/wowstopwatcher/WowStopwatcher")]
    public void Other_paths_are_registrable(string path) =>
        Assert.True(AutostartCommand.IsRegistrablePath(path));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Unknown_path_is_not_registrable(string? path) =>
        Assert.False(AutostartCommand.IsRegistrablePath(path));
}
#endif
