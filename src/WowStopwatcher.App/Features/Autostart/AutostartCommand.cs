namespace WowStopwatcher.App.Features.Autostart;

/// <summary>What the autostart entries run: this executable, started hidden in the tray.</summary>
internal static class AutostartCommand
{
    /// <summary>Command line argument that makes the app start hidden in the tray.</summary>
    public const string MinimizedArgument = "--minimized";

    /// <summary>
    /// True when the path of the running executable is known and is not a Debug build output (<c>bin\Debug</c>),
    /// so an entry can be written without pointing autostart at a development build.
    /// </summary>
    public static bool HasProcessPath => IsRegistrablePath(Environment.ProcessPath);

    /// <summary>True for a non-empty path that has no <c>bin\Debug</c> directory pair (either separator, any case).</summary>
    internal static bool IsRegistrablePath(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        var segments = path.Split('\\', '/');
        for (var i = 0; i < segments.Length - 1; i++)
        {
            if (segments[i].Equals("bin", StringComparison.OrdinalIgnoreCase)
                && segments[i + 1].Equals("Debug", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    public static string GetProcessPath() =>
        Environment.ProcessPath
        ?? throw new InvalidOperationException("The path of the running executable is unknown.");
}
