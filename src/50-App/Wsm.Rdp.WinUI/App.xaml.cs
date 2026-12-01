using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Wsm.Connection.RdpBase;
using Wsm.Connection.RdpHost;
using Wsm.Localization;

namespace Wsm.Rdp.WinUI;

/// <summary>
/// WinUI 3 application host for the RDP connector. Builds the standard .NET
/// service provider (application layer + engines + localization) so the
/// toolbar's lifecycle buttons can drive the sandbox, then shows the connector
/// window for the request handed over by the launching host.
/// </summary>
public partial class App : Microsoft.UI.Xaml.Application
{
    private ServiceProvider? _provider;
    private ConnectorWindow? _window;

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var arguments = ConnectorArguments.Parse(Environment.GetCommandLineArgs());
        if (arguments is null)
        {
            Exit();
            return;
        }

        var request = RdpSessionRequestFile.Load(arguments.RequestPath);
        RdpSessionRequestFile.TryDelete(arguments.RequestPath);

        var services = new ServiceCollection();
        services.AddRdpConnectorServices();
        _provider = services.BuildServiceProvider();

        _window = new ConnectorWindow(
            request,
            _provider.GetService<IRdpSandboxControl>(),
            _provider.GetRequiredService<IRdpBaseConnectorFactory>(),
            _provider.GetRequiredService<IStringLocalizer<WindowsSandboxManagerResource>>());
        _window.Closed += OnWindowClosed;
        _window.Activate();

        if (arguments.ParentProcessId is int parentProcessId)
        {
            WatchParent(parentProcessId);
        }
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        var provider = _provider;
        _provider = null;
        provider?.Dispose();
    }

    /// <summary>
    /// Ends this connector when the host that spawned it exits, so cancelling a
    /// session in the manager (which kills the host) cannot leave the connector
    /// window orphaned.
    /// </summary>
    private static void WatchParent(int parentProcessId)
    {
        var dispatcher = DispatcherQueue.GetForCurrentThread();
        var thread = new Thread(() =>
        {
            try
            {
                using var parent = Process.GetProcessById(parentProcessId);
                parent.WaitForExit();
            }
            catch
            {
                // The parent is already gone.
            }

            dispatcher.TryEnqueue(() =>
            {
                try
                {
                    Microsoft.UI.Xaml.Application.Current.Exit();
                }
                catch
                {
                    // Best effort.
                }
            });
        })
        {
            IsBackground = true,
            Name = "Wsm.Rdp.WinUI.ParentWatch",
        };

        thread.Start();
    }
}
