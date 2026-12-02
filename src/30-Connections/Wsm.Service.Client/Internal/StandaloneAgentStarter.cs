using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Wsm.Host.Elevation;

namespace Wsm.Service.Client.Internal;

/// <summary>
/// Ensures the per-session tray proxy exists. The tray is the only control-plane
/// entry point: when the <c>WsmAgent</c> service is installed it runs as a
/// proxy-only tray; otherwise it runs as the user-mode owner (and self-elevates).
/// The old <c>--console</c> agent is not started by clients anymore.
/// </summary>
internal sealed class StandaloneAgentStarter : IStandaloneAgentStarter
{
    private readonly IElevationService _elevation;
    private readonly ILogger<StandaloneAgentStarter> _logger;
    private int _attempted;

    public StandaloneAgentStarter(IElevationService elevation, ILogger<StandaloneAgentStarter> logger)
    {
        _elevation = elevation;
        _logger = logger;
    }

    /// <summary>Total time to wait for the tray pipe to come up. Settable from tests.</summary>
    internal TimeSpan BootTimeout { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>Interval between readiness probes while the tray boots. Settable from tests.</summary>
    internal TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Process spawn hook; <c>null</c> uses <see cref="Process.Start(ProcessStartInfo)"/>. Settable from tests.</summary>
    internal Func<ProcessStartInfo, Process?>? ProcessStarter { get; set; }

    /// <summary>Host executable locator hook; <c>null</c> uses <see cref="ServiceHostExeLocator.Find"/>. Settable from tests.</summary>
    internal Func<string?>? ExeLocator { get; set; }

    /// <summary>SCM probe; <c>null</c> uses <see cref="WindowsServiceProbe.IsInstalled"/>. Settable from tests.</summary>
    internal Func<bool>? ServiceInstalledProbe { get; set; }

    /// <summary>SCM start hook; <c>null</c> uses <see cref="WindowsServiceProbe.TryStart"/>. Settable from tests.</summary>
    internal Func<bool>? ServiceStarter { get; set; }

    public async Task<bool> EnsureRunningAsync(
        Func<CancellationToken, Task<bool>> probe,
        string? dataFolder,
        CancellationToken ct = default)
    {
        try
        {
            if (await probe(ct).ConfigureAwait(false))
            {
                return true;
            }

            if (Interlocked.Exchange(ref _attempted, 1) != 0)
            {
                _logger.LogDebug("Tray start was already attempted in this process; not retrying.");
                return false;
            }

            var serviceInstalled = (ServiceInstalledProbe ?? WindowsServiceProbe.IsInstalled)();

            if (serviceInstalled)
            {
                // A stopped service is the engine authority; try to start it when
                // elevated, but never create a competing owner agent.
                if (_elevation.IsElevated)
                {
                    _ = (ServiceStarter ?? WindowsServiceProbe.TryStart)();
                }

                // The proxy-only tray is safe with or without elevation.
                if (!SpawnTray(dataFolder, proxyOnly: true))
                {
                    return false;
                }
            }
            else
            {
                if (!_elevation.IsElevated)
                {
                    _logger.LogDebug(
                        "Not spawning the user-mode owner tray: the current process is not elevated.");
                    return false;
                }

                if (!SpawnTray(dataFolder, proxyOnly: false))
                {
                    return false;
                }
            }

            return await WaitForPipeAsync(probe, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Starting the WSM tray failed; continuing without the agent.");
            return false;
        }
    }

    private bool SpawnTray(string? dataFolder, bool proxyOnly)
    {
        var exe = (ExeLocator ?? ServiceHostExeLocator.Find)();
        if (exe is null)
        {
            _logger.LogWarning("Not spawning the WSM tray: Wsm.Service.Host.exe was not found.");
            return false;
        }

        var startInfo = new ProcessStartInfo(exe)
        {
            // ShellExecute inherits no handles; the tray process hides its console.
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        startInfo.ArgumentList.Add("--user");
        if (proxyOnly)
        {
            startInfo.ArgumentList.Add("--proxy-only");
        }

        if (!string.IsNullOrEmpty(dataFolder))
        {
            startInfo.ArgumentList.Add("--data");
            startInfo.ArgumentList.Add(dataFolder);
        }

        using var process = (ProcessStarter ?? Process.Start)(startInfo);
        if (process is null)
        {
            _logger.LogWarning("Failed to spawn the WSM tray from {Exe}.", exe);
            return false;
        }

        _logger.LogInformation(
            "Spawned WSM tray {Exe} (pid {Pid}, proxyOnly={ProxyOnly}); waiting for the pipe.",
            exe, process.Id, proxyOnly);
        return true;
    }

    private async Task<bool> WaitForPipeAsync(
        Func<CancellationToken, Task<bool>> probe, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + BootTimeout;
        while (DateTime.UtcNow < deadline)
        {
            if (await probe(ct).ConfigureAwait(false))
            {
                return true;
            }

            await Task.Delay(PollInterval, ct).ConfigureAwait(false);
        }

        var ready = await probe(ct).ConfigureAwait(false);
        if (!ready)
        {
            _logger.LogWarning("The WSM tray did not answer on the user pipe within {Timeout}.", BootTimeout);
        }

        return ready;
    }
}
