using System.Diagnostics;

namespace WowStopwatcher.BuildTool.Database;

/// <summary>Finds out whether the WowStopwatcher app is running, so its database is not changed under it.</summary>
public static class RunningAppCheck
{
    private const string ProcessName = "WowStopwatcher";

    public static bool IsAppRunning()
    {
        var processes = Process.GetProcessesByName(ProcessName);
        try
        {
            return processes.Length > 0;
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }
    }
}
