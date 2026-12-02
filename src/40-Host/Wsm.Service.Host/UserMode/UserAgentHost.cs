using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.ServiceProcess;
using System.Windows.Forms;
using Microsoft.Extensions.Hosting;
using Wsm.Persistence;
using Wsm.Service.Contracts;
using Wsm.Service.Host.Internal;

namespace Wsm.Service.Host.UserMode;

/// <summary>
/// User-mode half of the shared service/tray binary. It resolves whether this
/// process is the engine owner (no service installed) or a proxy-only tray (the
/// service exists), ensures the per-session proxy pipe, and runs the WinForms
/// tray. The owner path self-elevates when possible because HCS requires it.
/// </summary>
internal static class UserAgentHost
{
    private const string MutexName = @"Local\Wsm.UserAgent";

    public static async Task<int> RunAsync(string[] args, WsmServiceHost.DataFolderArgument dataFolderArgument)
    {
        var proxyOnly = AgentModeSelector.HasFlag(args, "--proxy-only");
        var noElevate = AgentModeSelector.HasFlag(args, "--no-elevate");

        var dataFolder = !string.IsNullOrWhiteSpace(dataFolderArgument.Folder)
            ? dataFolderArgument.Folder!
            : SandboxPersistenceOptions.DefaultConfigDataFolder;

        FreeConsole();

        using var mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        if (!createdNew)
        {
            AgentLog.Write("A user-mode WSM tray is already running in this session; exiting.");
            return 0;
        }

        var serviceInstalled = IsServiceInstalled();
        var enginePipeAvailable = await IsEnginePipeAvailableAsync().ConfigureAwait(false);
        var proxyMode = proxyOnly || serviceInstalled || enginePipeAvailable;

        if (!proxyMode && !noElevate && !IsAdministrator())
        {
            AgentLog.Write("No service is installed; relaunching the owner tray elevated.");
            if (TryRelaunchElevated(args))
            {
                return 0;
            }

            AgentLog.Write("The elevated owner tray relaunch was declined or failed.");
            MessageBox.Show(
                "Windows Sandbox Manager must run its owner agent as Administrator when the " +
                "WsmAgent service is not installed. Start the service or accept the UAC prompt.",
                "Windows Sandbox Manager",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return 1;
        }

        WebApplication? host = null;
        try
        {
            if (!proxyMode)
            {
                try
                {
                    host = await WsmServiceHost.BuildAsync(Array.Empty<string>(), dataFolderArgument)
                        .ConfigureAwait(false);
                    await host.StartAsync().ConfigureAwait(false);
                    AgentLog.Write("User-mode owner host started on \\\\.\\pipe\\wsm-agent.");
                }
                catch (Exception ex)
                {
                    if (!await IsEnginePipeAvailableAsync().ConfigureAwait(false))
                    {
                        throw;
                    }

                    // Another owner host won the pipe race; act as its proxy.
                    AgentLog.Write("Owner host could not bind the engine pipe; falling back to proxy mode.", ex);
                    proxyMode = true;
                    if (host is not null)
                    {
                        await host.DisposeAsync().ConfigureAwait(false);
                        host = null;
                    }
                }
            }

            RunTray(dataFolder, proxyMode);
            return 0;
        }
        catch (Exception ex)
        {
            AgentLog.Write("The user-mode WSM tray failed.", ex);
            return 1;
        }
        finally
        {
            if (host is not null)
            {
                try
                {
                    await host.StopAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    AgentLog.Write("Stopping the user-mode owner host failed.", ex);
                }

                await host.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private static void RunTray(string dataFolder, bool proxyMode)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                System.Windows.Forms.Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
                System.Windows.Forms.Application.EnableVisualStyles();
                System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);
                using var context = new TrayApplicationContext(dataFolder, proxyMode);
                context.Run();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        })
        {
            IsBackground = false,
            Name = "WsmTray",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (failure is not null)
        {
            throw new InvalidOperationException("The WinForms tray failed.", failure);
        }
    }

    private static bool IsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsServiceInstalled()
    {
        try
        {
            using var service = new ServiceController(WsmAgentService.Name);
            _ = service.Status;
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<bool> IsEnginePipeAvailableAsync()
    {
        try
        {
            await using var pipe = new NamedPipeClientStream(
                ".",
                WsmAgentPipes.Service,
                PipeDirection.InOut,
                PipeOptions.WriteThrough | PipeOptions.Asynchronous);
            await pipe.ConnectAsync(300).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryRelaunchElevated(string[] args)
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe)
            || !Path.GetFileName(exe).Equals("Wsm.Service.Host.exe", StringComparison.OrdinalIgnoreCase))
        {
            var local = Path.Combine(AppContext.BaseDirectory, "Wsm.Service.Host.exe");
            exe = File.Exists(local) ? local : null;
        }

        if (string.IsNullOrWhiteSpace(exe))
        {
            return false;
        }

        try
        {
            var startInfo = new ProcessStartInfo(exe)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = AppContext.BaseDirectory,
            };
            foreach (var argument in args)
            {
                startInfo.ArgumentList.Add(argument);
            }

            using var process = Process.Start(startInfo);
            return process is not null;
        }
        catch (Exception ex)
        {
            AgentLog.Write("Elevating the owner tray failed.", ex);
            return false;
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool FreeConsole();
}
