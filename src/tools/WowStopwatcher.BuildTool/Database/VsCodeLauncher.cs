using System.ComponentModel;
using System.Diagnostics;

namespace WowStopwatcher.BuildTool.Database;

/// <summary>Starts VS Code on a file.</summary>
public static class VsCodeLauncher
{
    /// <summary>Returns true when the <c>code</c> command started and exited without an error. Blocks briefly: call it off the UI thread.</summary>
    public static bool TryOpen(string file)
    {
        var info = new ProcessStartInfo
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        if (OperatingSystem.IsWindows())
        {
            // "code" is a .cmd file on Windows, so it runs through cmd.
            info.FileName = "cmd.exe";
            info.Arguments = $"/c code \"{file}\"";
        }
        else
        {
            info.FileName = "code";
            info.ArgumentList.Add(file);
        }

        try
        {
            using var process = Process.Start(info);
            if (process is null)
            {
                return false;
            }

            return process.WaitForExit(15000) && process.ExitCode == 0;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }
}
