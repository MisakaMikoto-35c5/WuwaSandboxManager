using System.Diagnostics;
using Wsm.Service.Contracts;

namespace Wsm.Service.Client.Internal;

/// <summary>
/// Minimal AOT-safe probe/start seam for the <c>WsmAgent</c> SCM service. Uses
/// <c>sc.exe</c> exit codes rather than parsing localized output.
/// </summary>
internal static class WindowsServiceProbe
{
    private const int ServiceAlreadyRunning = 1056;

    /// <summary>True when the service is registered (whether running or not).</summary>
    public static bool IsInstalled() => RunSc("query") == 0;

    /// <summary>Starts the installed service; false when it cannot be started.</summary>
    public static bool TryStart()
    {
        var exitCode = RunSc("start");
        return exitCode == 0 || exitCode == ServiceAlreadyRunning;
    }

    private static int RunSc(string verb)
    {
        var startInfo = new ProcessStartInfo("sc.exe")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add(verb);
        startInfo.ArgumentList.Add(WsmAgentService.Name);

        try
        {
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return -1;
            }

            // Drain both streams before waiting so a full pipe cannot deadlock.
            _ = process.StandardOutput.ReadToEnd();
            _ = process.StandardError.ReadToEnd();
            process.WaitForExit(15_000);
            return process.HasExited ? process.ExitCode : -1;
        }
        catch
        {
            return -1;
        }
    }
}
