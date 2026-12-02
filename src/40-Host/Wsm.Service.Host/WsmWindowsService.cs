using System.ServiceProcess;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wsm.Service.Contracts;
using Wsm.Service.Host.Internal;
using Wsm.Service.Host.UserMode;

namespace Wsm.Service.Host;

/// <summary>
/// Windows Service (SCM) host for the WSM agent. The service owns the .NET host
/// and all real sandbox engines for its whole lifetime, so the sandbox VMs — whose
/// running references are process-local — survive across control-plane calls and
/// GUI restarts. On start (and on logon/unlock) it launches the same executable
/// as a per-session user-mode tray/proxy.
/// </summary>
public sealed class WsmWindowsService : ServiceBase
{
    private readonly string[] _args;
    private readonly WsmServiceHost.DataFolderArgument _dataFolder;
    private readonly List<int> _trayProcessIds = [];
    private WebApplication? _host;
    private EventWaitHandle? _userAgentExit;
    private UserAgentLauncher? _userAgentLauncher;
    private volatile bool _stopping;

    public WsmWindowsService(string[] args, WsmServiceHost.DataFolderArgument dataFolder)
    {
        _args = args;
        _dataFolder = dataFolder;
        ServiceName = WsmAgentService.Name;
        CanStop = true;
        CanShutdown = true;
        CanHandleSessionChangeEvent = true;
        AutoLog = true;
    }

    /// <summary>Starts the agent host. Must return promptly so the SCM does not time out.</summary>
    protected override void OnStart(string[] args)
    {
        try
        {
            _userAgentExit = UserAgentExitSignal.CreateForService();
            _userAgentExit.Reset();
        }
        catch (Exception ex)
        {
            AgentLog.Write("Creating the tray exit event failed; the tray may not stop with the service.", ex);
        }

        // The SCM does not forward the binPath arguments to OnStart, so the
        // process command line parsed by Program.cs is used.
        _host = WsmServiceHost.BuildAsync(_args, _dataFolder).GetAwaiter().GetResult();
        _host.StartAsync().GetAwaiter().GetResult();

        var loggerFactory = _host.Services.GetRequiredService<ILoggerFactory>();
        loggerFactory
            .CreateLogger("Wsm.Service.Host")
            .LogInformation(@"Wsm agent listening on \\.\pipe\{PipeName} (service mode).", WsmServiceHost.PipeName);

        _userAgentLauncher = new UserAgentLauncher(
            loggerFactory.CreateLogger<UserAgentLauncher>(), _dataFolder);
        RememberTray(_userAgentLauncher.LaunchActiveConsole());
    }

    /// <summary>Launches the tray in a newly logged-on/unlocked interactive session.</summary>
    protected override void OnSessionChange(SessionChangeDescription changeDescription)
    {
        base.OnSessionChange(changeDescription);

        if (_userAgentLauncher is null || _stopping)
        {
            return;
        }

        if (changeDescription.Reason is
            SessionChangeReason.SessionLogon or
            SessionChangeReason.SessionUnlock or
            SessionChangeReason.ConsoleConnect)
        {
            RememberTray(_userAgentLauncher.LaunchForSession(changeDescription.SessionId));
        }
    }

    private void RememberTray(int processId)
    {
        if (processId > 0)
        {
            _trayProcessIds.Add(processId);
        }
    }

    /// <summary>Stops and disposes the agent host gracefully.</summary>
    protected override void OnStop()
    {
        StopHost();
    }

    /// <summary>System shutdown: signal the tray and stop the host.</summary>
    protected override void OnShutdown()
    {
        StopHost();
        base.OnShutdown();
    }

    private void StopHost()
    {
        _stopping = true;

        try
        {
            _userAgentExit?.Set();
        }
        catch
        {
            // The event may already be closed; nothing else to signal.
        }

        foreach (var processId in _trayProcessIds)
        {
            try
            {
                using var process = System.Diagnostics.Process.GetProcessById(processId);
                if (process.ProcessName.Equals("Wsm.Service.Host", StringComparison.OrdinalIgnoreCase))
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // The tray exited or the pid was reused; nothing to do.
            }
        }

        _trayProcessIds.Clear();

        if (_host is null)
        {
            return;
        }

        try
        {
            _host.StopAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            _host.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            AgentLog.Write("Stopping the WSM service host failed.", ex);
        }
        finally
        {
            _host = null;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _userAgentExit?.Dispose();
            _userAgentExit = null;
        }

        base.Dispose(disposing);
    }
}
