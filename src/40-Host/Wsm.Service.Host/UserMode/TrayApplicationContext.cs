using System.Diagnostics;
using System.Drawing;
using System.IO.Pipes;
using Wsm.Service.Contracts;

namespace Wsm.Service.Host.UserMode;

/// <summary>
/// WinForms tray for the user-mode agent. It always hosts the per-session proxy;
/// in owner mode the proxy forwards to this process's own <c>wsm-agent</c> host,
/// in service mode it forwards to the Windows service.
/// </summary>
internal sealed class TrayApplicationContext : ApplicationContext
{
    private readonly string _dataFolder;
    private readonly bool _proxyMode;
    private readonly NotifyIcon _icon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _statusItem;
    private readonly System.Windows.Forms.Timer _timer;
    private readonly ServicePipeProxy _proxy;
    private readonly EventWaitHandle? _exitSignal;
    private readonly RegisteredWaitHandle? _exitRegistration;
    private volatile bool _probing;

    public TrayApplicationContext(string dataFolder, bool proxyMode)
    {
        _dataFolder = dataFolder;
        _proxyMode = proxyMode;

        _statusItem = new ToolStripMenuItem(proxyMode ? "WsmAgent: connecting..." : "User mode: owner") { Enabled = false };
        var openManager = new ToolStripMenuItem("Open Windows Sandbox Manager", null, (_, _) => OpenManager());
        var openFolder = new ToolStripMenuItem("Open data folder", null, (_, _) => OpenDataFolder());
        var exit = new ToolStripMenuItem("Exit", null, (_, _) => ExitThread());
        _menu = new ContextMenuStrip();
        _menu.Items.AddRange([_statusItem, new ToolStripSeparator(), openManager, openFolder, new ToolStripSeparator(), exit]);

        _icon = new NotifyIcon
        {
            Icon = LoadIcon(),
            Text = "Windows Sandbox Manager agent",
            ContextMenuStrip = _menu,
            Visible = true,
        };
        _icon.DoubleClick += (_, _) => OpenManager();

        _proxy = new ServicePipeProxy();
        _proxy.Start();

        _timer = new System.Windows.Forms.Timer { Interval = 2000 };
        _timer.Tick += OnTick;
        _timer.Start();

        if (proxyMode)
        {
            _exitSignal = UserAgentExitSignal.TryOpen();
            if (_exitSignal is not null)
            {
                _exitRegistration = ThreadPool.RegisterWaitForSingleObject(
                    _exitSignal,
                    (_, timedOut) =>
                    {
                        if (!timedOut)
                        {
                            ExitThread();
                        }
                    },
                    state: null,
                    millisecondsTimeOutInterval: Timeout.Infinite,
                    executeOnlyOnce: true);
            }
        }
    }

    private static Icon LoadIcon()
    {
        try
        {
            var ui = UiExeLocator.Find();
            if (ui is not null && Icon.ExtractAssociatedIcon(ui) is { } icon)
            {
                return icon;
            }

            var self = Environment.ProcessPath;
            if (self is not null && Icon.ExtractAssociatedIcon(self) is { } selfIcon)
            {
                return selfIcon;
            }
        }
        catch
        {
            // Fall through to the system icon.
        }

        return SystemIcons.Application;
    }

    private async void OnTick(object? sender, EventArgs e)
    {
        if (_probing)
        {
            return;
        }

        _probing = true;
        try
        {
            var available = await IsEnginePipeAvailableAsync().ConfigureAwait(true);
            var text = _proxyMode
                ? available ? "WsmAgent: connected" : "WsmAgent: service not running"
                : "User mode: owner";
            _statusItem.Text = text;
            _icon.Text = text.Length <= 63 ? text : text[..63];
        }
        finally
        {
            _probing = false;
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

    private void OpenManager()
    {
        try
        {
            var exe = UiExeLocator.Find();
            if (exe is null)
            {
                MessageBox.Show(
                    "Wsm.Ui.WinUI.exe was not found next to the agent. Reinstall the product.",
                    "Windows Sandbox Manager",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return;
            }

            using var process = Process.Start(new ProcessStartInfo(exe)
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(exe),
            });
        }
        catch (Exception ex)
        {
            AgentLog.Write("Opening the WinUI manager from the tray failed.", ex);
            MessageBox.Show(
                ex.Message,
                "Windows Sandbox Manager",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    private void OpenDataFolder()
    {
        try
        {
            Directory.CreateDirectory(_dataFolder);
            using var process = Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_dataFolder}\"")
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            AgentLog.Write("Opening the data folder from the tray failed.", ex);
        }
    }

    /// <summary>Shows the tray until the exit signal/Exit menu closes the message loop.</summary>
    public void Run() => System.Windows.Forms.Application.Run(this);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _exitRegistration?.Unregister(null);
            _exitSignal?.Dispose();
            _timer.Stop();
            _timer.Dispose();
            _icon.Visible = false;
            _icon.Dispose();
            _menu.Dispose();
            _proxy.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        base.Dispose(disposing);
    }
}
