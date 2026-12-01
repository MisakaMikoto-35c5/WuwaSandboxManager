using Microsoft.Extensions.Localization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Wsm.Connection.RdpBase;
using Wsm.Connection.RdpHost;
using Wsm.Connection.RdpHost.Ax;
using Wsm.Localization;
using Windows.Foundation;
using Windows.Graphics;
using WinRT.Interop;

namespace Wsm.Rdp.WinUI;

/// <summary>
/// The WinUI 3 RDP connector window. Its chrome (toolbar with the quick
/// lifecycle controls and full-screen toggle, and the disconnected overlay) is
/// WinUI 3; the RDP surface is the shared <c>mstscax</c> ActiveX control hosted
/// in an owned WinForms popup positioned over the <c>Surface</c> region on every
/// layout, resize and window move.
/// <para>
/// The popup is a real top-level window, so <c>mstscax</c> negotiates its guest
/// desktop against the popup's size at <c>Connect</c> time. That makes the
/// order of operations load-bearing: the popup is created and sized from a
/// <b>measured</b> surface, and the physical surface size is pinned on the
/// control before the connection starts. Connecting earlier (for example on the
/// window's first activation, before XAML has laid the surface out) left the
/// session at a degenerate desktop that <c>SmartSizing</c> stretched over the
/// window — a permanently soft picture.
/// </para>
/// <para>
/// The surface's physical size and the monitor's display scaling both travel to
/// the control: the scale is negotiated while connecting (it is a pre-connect
/// setting), and a window dragged to a display with another DPI renegotiates it
/// through <see cref="RdpClientControl.UpdateRemoteDesktopSize"/>, so a Windows
/// guest re-renders at the new scale instead of being upscaled locally.
/// </para>
/// </summary>
public sealed partial class ConnectorWindow : Window
{
    private static readonly TimeSpan EndpointTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Matches the WPF connector's resize coalescing delay.</summary>
    private static readonly TimeSpan ResizeCoalesceDelay = TimeSpan.FromMilliseconds(150);

    private readonly RdpSessionRequest _request;
    private readonly IRdpSandboxControl? _control;
    private readonly IRdpBaseConnectorFactory _connectorFactory;
    private readonly IStringLocalizer<WindowsSandboxManagerResource> _l;
    private readonly CancellationTokenSource _closeCts = new();

    private RdpClientControl? _activeX;
    private System.Windows.Forms.Form? _activeXHost;
    private IRdpBaseConnector? _connector;
    private nint _activeXHandle;
    private DispatcherQueueTimer? _resizeTimer;
    private XamlRoot? _observedXamlRoot;
    private RdpPixelRect _surfaceRect;
    private int _surfaceScaleFactor = RdpDisplayScale.OneToOne;
    private bool _hasSurfaceRect;
    private bool _started;
    private bool _busy;
    private bool _fullScreen;
    private RdpSessionRequest _current;

    public ConnectorWindow(
        RdpSessionRequest request,
        IRdpSandboxControl? control,
        IRdpBaseConnectorFactory connectorFactory,
        IStringLocalizer<WindowsSandboxManagerResource> localizer)
    {
        _request = request;
        _current = request;
        _control = control;
        _connectorFactory = connectorFactory;
        _l = localizer;

        InitializeComponent();

        Title = string.IsNullOrWhiteSpace(request.WindowTitle) ? "Windows Sandbox" : request.WindowTitle;
        ApplyInitialWindowSize(1280, 800);

        ApplyLocalization();

        // The session starts once the surface is measured (Loaded/SizeChanged), not
        // on the window's first activation: at activation time the XAML tree may not
        // have been laid out yet, and a 0-sized surface cannot host the session.
        Surface.Loaded += OnSurfaceLoaded;
        Surface.SizeChanged += OnSurfaceSizeChanged;
        AppWindow.Changed += OnAppWindowChanged;
        Activated += OnWindowActivated;
        Closed += OnClosed;
    }

    // ----------------------------- Startup -----------------------------

    private void OnSurfaceLoaded(object sender, RoutedEventArgs e)
    {
        ObserveXamlRoot();
        EnsureSessionStarted();
    }

    private void OnSurfaceSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!EnsureSessionStarted())
        {
            return;
        }

        PositionActiveX();
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        ObserveXamlRoot();

        // Fallback for the case where the first layout pass and the first
        // activation interleave: once the surface has a size, start the session.
        if (EnsureSessionStarted())
        {
            PositionActiveX();
        }
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidPositionChange || args.DidSizeChange || args.DidPresenterChange || args.DidVisibilityChange)
        {
            PositionActiveX();
        }
    }

    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => PositionActiveX();

    /// <summary>
    /// Starts the hosted ActiveX control and the connection exactly once, and only
    /// once the surface has a usable size. Returns true when the session has been
    /// started (or is already running).
    /// </summary>
    private bool EnsureSessionStarted()
    {
        if (_started)
        {
            return true;
        }

        if (!TryMeasureSurface(out var rect))
        {
            return false;
        }

        _started = true;
        try
        {
            StartActiveX(rect);
        }
        catch (Exception ex)
        {
            ShowOverlay(
                Text("RdpConnector.LostTitle", "Connection lost"),
                Text("RdpConnector.ConnectFailedBody", "The session could not be presented."),
                ex.Message);
            return true;
        }

        _ = ConnectAsync();
        return true;
    }

    private void ApplyLocalization()
    {
        CtrlAltDelButton.Content = Text("RdpConnector.CtrlAltDel", "Ctrl+Alt+Del");
        RestartButton.Content = Text("RdpConnector.Restart", "Restart");
        ShutdownButton.Content = Text("RdpConnector.Shutdown", "Shut down");
        ForceShutdownButton.Content = Text("RdpConnector.ForceShutdown", "Force shut down");
        PowerOnButton.Content = Text("RdpConnector.PowerOn", "Power on");
        FullScreenButton.Content = Text("RdpConnector.FullScreen", "Full screen");
        OverlayCloseButton.Content = Text("RdpConnector.Close", "Close");
    }

    private string Text(string key, string fallback)
    {
        var value = _l[key];
        return value.ResourceNotFound ? fallback : value.Value;
    }

    /// <summary>
    /// Sizes the initial window in DIPs. <see cref="AppWindow.Resize"/> takes
    /// physical pixels, so the same DIP size as the WPF connector is converted
    /// with the monitor's scale factor.
    /// </summary>
    private void ApplyInitialWindowSize(int widthDips, int heightDips)
    {
        try
        {
            var scale = ResolveRasterizationScale();
            AppWindow.Resize(new SizeInt32(
                (int)Math.Round(widthDips * scale),
                (int)Math.Round(heightDips * scale)));
        }
        catch
        {
            // Sizing is cosmetic.
        }
    }

    // ----------------------------- Surface geometry -----------------------------

    /// <summary>
    /// Maps the XAML surface to the physical-pixel rectangle the popup covers.
    /// Returns false while the surface has not been measured (its
    /// <c>ActualWidth</c> is 0 before the first layout pass), so no caller can
    /// position — or connect — the session at a degenerate size.
    /// </summary>
    private bool TryMeasureSurface(out RdpPixelRect rect)
    {
        rect = default;

        var width = Surface.ActualWidth;
        var height = Surface.ActualHeight;
        if (!(width > 0) || !(height > 0))
        {
            return false;
        }

        var owner = WindowNative.GetWindowHandle(this);
        if (owner == nint.Zero)
        {
            return false;
        }

        Rect bounds;
        try
        {
            bounds = Surface
                .TransformToVisual(Root)
                .TransformBounds(new Rect(0, 0, width, height));
        }
        catch
        {
            // Not in the visual tree yet.
            return false;
        }

        var origin = new NativeMethods.Point();
        if (!NativeMethods.ClientToScreen(owner, ref origin))
        {
            return false;
        }

        return RdpSurfaceGeometry.TryMapToPixels(
            bounds.X,
            bounds.Y,
            bounds.Width,
            bounds.Height,
            ResolveRasterizationScale(),
            origin.X,
            origin.Y,
            out rect);
    }

    private double ResolveRasterizationScale()
    {
        var scale = Root.XamlRoot?.RasterizationScale ?? 0;
        if (double.IsNaN(scale) || double.IsInfinity(scale) || scale <= 0)
        {
            var dpi = NativeMethods.GetDpiForWindow(WindowNative.GetWindowHandle(this));
            scale = dpi > 0 ? dpi / 96.0 : 1.0;
        }

        return scale;
    }

    private void ObserveXamlRoot()
    {
        var xamlRoot = Root.XamlRoot;
        if (xamlRoot is null || ReferenceEquals(xamlRoot, _observedXamlRoot))
        {
            return;
        }

        if (_observedXamlRoot is not null)
        {
            _observedXamlRoot.Changed -= OnXamlRootChanged;
        }

        _observedXamlRoot = xamlRoot;
        xamlRoot.Changed += OnXamlRootChanged;
    }

    private static void MoveActiveX(nint handle, RdpPixelRect rect)
        => NativeMethods.SetWindowPos(
            handle,
            nint.Zero,
            rect.X,
            rect.Y,
            rect.Width,
            rect.Height,
            NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate);

    private void PositionActiveX(bool force = false)
    {
        if (_activeXHandle == 0)
        {
            return;
        }

        if (!TryMeasureSurface(out var rect))
        {
            // First layout pass, or a zero-size window: leave the popup alone rather
            // than collapsing it (a 1 x 1 popup is what produced a stretched desktop).
            return;
        }

        // The monitor's display scaling is part of the display contract: a window
        // moved to a display with another DPI must renegotiate the guest's scale
        // even when its physical rectangle stays the same size.
        var scaleFactor = RdpDisplayScale.FromRasterizationScale(ResolveRasterizationScale());

        if (!force && _hasSurfaceRect && rect == _surfaceRect && scaleFactor == _surfaceScaleFactor)
        {
            return;
        }

        _surfaceRect = rect;
        _surfaceScaleFactor = scaleFactor;
        _hasSurfaceRect = true;
        MoveActiveX(_activeXHandle, rect);

        if (_activeXHost is not null && _activeX is not null)
        {
            _activeX.Bounds = _activeXHost.DisplayRectangle;
            _activeX.SetSurfaceSize(rect.Width, rect.Height, scaleFactor);
        }

        if (_activeX?.IsConnected == true)
        {
            ScheduleDesktopResize();
        }
    }

    /// <summary>
    /// Coalesces a resize burst into one live session resize, like the WPF
    /// connector does: each push renegotiates the guest display, so it must not
    /// run once per layout tick.
    /// </summary>
    private void ScheduleDesktopResize()
    {
        if (_resizeTimer is null)
        {
            var queue = DispatcherQueue.GetForCurrentThread();
            if (queue is null)
            {
                _activeX?.UpdateRemoteDesktopSize();
                return;
            }

            _resizeTimer = queue.CreateTimer();
            _resizeTimer.Interval = ResizeCoalesceDelay;
            _resizeTimer.IsRepeating = false;
            _resizeTimer.Tick += (_, _) =>
            {
                _resizeTimer?.Stop();
                if (_hasSurfaceRect)
                {
                    LogSurfaceRect(_surfaceRect);
                }

                _activeX?.UpdateRemoteDesktopSize();
            };
        }

        _resizeTimer.Stop();
        _resizeTimer.Start();
    }

    private void LogSurfaceRect(RdpPixelRect rect)
        => ConnectionEventLog.Write(
            "SurfaceGeometry",
            $"dips={Surface.ActualWidth:0.#}x{Surface.ActualHeight:0.#} " +
            $"scale={ResolveRasterizationScale():0.###} scaleFactor={_surfaceScaleFactor}% " +
            $"x={rect.X} y={rect.Y} w={rect.Width} h={rect.Height}");

    // ----------------------------- ActiveX hosting -----------------------------

    private void StartActiveX(RdpPixelRect rect)
    {
        // The display scale is part of the connection handshake (the pre-connect
        // extended settings cannot change once the session started), so it is
        // resolved here, while the session does not exist yet.
        var scaleFactor = RdpDisplayScale.FromRasterizationScale(ResolveRasterizationScale());

        // WinForms provides only the ActiveX host window here. Creating it under a
        // per-monitor-V2 thread context keeps the popup on the same pixel-space
        // contract as the WinUI window at every display scale.
        using (NativeMethods.UsePerMonitorAwareDpi())
        {
            System.Windows.Forms.Application.EnableVisualStyles();
            System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);

            var owner = WindowNative.GetWindowHandle(this);
            var activeXHost = new System.Windows.Forms.Form
            {
                FormBorderStyle = System.Windows.Forms.FormBorderStyle.None,
                ShowInTaskbar = false,
                StartPosition = System.Windows.Forms.FormStartPosition.Manual,
                AutoScaleMode = System.Windows.Forms.AutoScaleMode.None,
                BackColor = System.Drawing.Color.Black,
                ClientSize = new System.Drawing.Size(rect.Width, rect.Height),
            };
            _activeXHost = activeXHost;

            var activeX = new RdpClientControl { Dock = System.Windows.Forms.DockStyle.Fill };
            activeX.Connected += OnSessionConnected;
            activeX.LogonComplete += OnSessionLogonComplete;
            activeX.Disconnected += OnSessionDisconnected;
            activeX.FatalError += OnSessionFatalError;
            activeX.LogonError += OnSessionLogonError;
            activeXHost.Controls.Add(activeX);

            _activeX = activeX;
            _activeXHandle = activeXHost.Handle;
            _ = activeX.Handle;

            // Size the popup (and with it the Ax control) while it is still hidden:
            // mstscax negotiates the guest desktop against the size it has when
            // Connect runs, so it must be final before the session starts.
            MoveActiveX(_activeXHandle, rect);
            activeX.Bounds = activeXHost.DisplayRectangle;
            activeX.SetSurfaceSize(rect.Width, rect.Height, scaleFactor);
            activeXHost.Show(new HwndOwner(owner));

            _surfaceRect = rect;
            _surfaceScaleFactor = scaleFactor;
            _hasSurfaceRect = true;
            LogSurfaceRect(rect);
        }
    }

    // ----------------------------- Connect -----------------------------

    private async Task ConnectAsync()
    {
        if (_activeX is null)
        {
            return;
        }

        try
        {
            SetStatus(Text("RdpConnector.Connecting", "Connecting…"));

            await _activeX.ConnectAsync(_current, AcquireEndpointAsync, _closeCts.Token);
            SetStatus(Text("RdpConnector.Connected", "Connected"));
            UpdateToolbarState();

            // The surface may have settled further while the endpoint was acquired:
            // re-apply the final geometry, then push it through the live display API
            // so the guest desktop is exactly the surface size.
            PositionActiveX(force: true);
            _activeX.UpdateRemoteDesktopSize();
        }
        catch (Exception ex)
        {
            ShowOverlay(
                Text("RdpConnector.LostTitle", "Connection lost"),
                Text("RdpConnector.ConnectFailedBody", "The session could not be presented."),
                ex.Message);
        }
    }

    private async Task<object> AcquireEndpointAsync(CancellationToken cancellationToken)
    {
        _connector = _connectorFactory.Create();
        return await _connector
            .GetEndpointAsync(_current.PipeName, cancellationToken)
            .WaitAsync(EndpointTimeout, cancellationToken)
            .ConfigureAwait(true);
    }

    private async Task ReconnectAsync()
    {
        TearDownActiveX();
        HideOverlay();
        StartActiveX(ResolveSurfaceRect());
        await ConnectAsync();
    }

    /// <summary>
    /// The surface rectangle to (re)start a session with. A window that is hidden or
    /// minimized cannot be measured, so the last measured rectangle is reused, and a
    /// sane default is used as a last resort; the next layout pass resizes the live
    /// session through the display API.
    /// </summary>
    private RdpPixelRect ResolveSurfaceRect()
    {
        if (TryMeasureSurface(out var measured))
        {
            return measured;
        }

        if (_hasSurfaceRect &&
            _surfaceRect.Width >= RdpSurfaceGeometry.MinimumSurfacePixels &&
            _surfaceRect.Height >= RdpSurfaceGeometry.MinimumSurfacePixels)
        {
            return _surfaceRect;
        }

        return new RdpPixelRect(0, 0, 1280, 800);
    }

    // ----------------------------- Session events -----------------------------

    private void OnSessionConnected(object? sender, EventArgs e)
    {
        ConnectionEventLog.Write("Connected", _current.ServerAddress is { Length: > 0 }
            ? $"{_current.ServerAddress}:{_current.ServerPort}"
            : _current.PipeName);
        SetStatus(Text("RdpConnector.Connected", "Connected"));
        UpdateToolbarState();
        DispatcherQueue.GetForCurrentThread()?.TryEnqueue(() =>
        {
            PositionActiveX(force: true);
            _activeX?.UpdateRemoteDesktopSize();
        });
    }

    private void OnSessionLogonComplete(object? sender, EventArgs e)
        => ConnectionEventLog.Write("LogonComplete", _current.ServerAddress is { Length: > 0 }
            ? $"{_current.ServerAddress}:{_current.ServerPort}"
            : _current.PipeName);

    private void OnSessionDisconnected(object? sender, RdpDisconnectEventArgs e)
    {
        UpdateToolbarState();
        ShowOverlay(
            Text("RdpConnector.DisconnectedTitle", "Connection disconnected"),
            Text("RdpConnector.DisconnectedBody", "The connection to the sandbox has been disconnected."),
            $"Reason: {e.ReasonText} (code {e.Reason}).");
    }

    private void OnSessionFatalError(object? sender, int errorCode)
    {
        UpdateToolbarState();
        ShowOverlay(
            Text("RdpConnector.LostTitle", "Connection lost"),
            Text("RdpConnector.LostBody", "The connection to the sandbox was lost because of a fatal error."),
            $"Error code {errorCode}.");
    }

    private void OnSessionLogonError(object? sender, int errorCode)
    {
        // Arbitration codes (-2..-7) are logon progress events, not errors.
    }

    // ----------------------------- Quick controls -----------------------------

    private void OnCtrlAltDelClick(object sender, RoutedEventArgs e) => _activeX?.SendCtrlAltDel();

    private async void OnRestartClick(object sender, RoutedEventArgs e)
    {
        if (_control is null ||
            !await ConfirmAsync(
                Text("RdpConnector.Restart", "Restart"),
                Text("RdpConnector.ConfirmRestartBody", "Restart the sandbox? The guest state is discarded.")))
        {
            return;
        }

        await RunLifecycleAsync(async () =>
        {
            var runtime = await _control.RestartAsync(_current.SandboxId, _current.Mode, _closeCts.Token);
            _current = RdpSessionRequestFactory.Create(
                Wsm.Domain.ValueObjects.SandboxInstanceId.From(_current.SandboxId),
                runtime, _current.Mode, _current.RemoteAppProgram);
            await ReconnectAsync();
        }, Text("RdpConnector.Restarting", "Restarting…"));
    }

    private async void OnShutdownClick(object sender, RoutedEventArgs e)
    {
        if (_control is null)
        {
            return;
        }

        await RunLifecycleAsync(async () =>
        {
            await _control.ShutdownAsync(_current.SandboxId, _closeCts.Token);
            OnSandboxStopped();
        }, Text("RdpConnector.ShuttingDown", "Shutting down…"));
    }

    private async void OnForceShutdownClick(object sender, RoutedEventArgs e)
    {
        if (_control is null ||
            !await ConfirmAsync(
                Text("RdpConnector.ForceShutdown", "Force shut down"),
                Text("RdpConnector.ConfirmForceShutdownBody", "Force the sandbox to power off?")))
        {
            return;
        }

        await RunLifecycleAsync(async () =>
        {
            await _control.ForceShutdownAsync(_current.SandboxId, _closeCts.Token);
            OnSandboxStopped();
        }, Text("RdpConnector.ForcingShutdown", "Forcing shut down…"));
    }

    private async void OnPowerOnClick(object sender, RoutedEventArgs e)
    {
        if (_control is null)
        {
            return;
        }

        await RunLifecycleAsync(async () =>
        {
            await _control.PowerOnAsync(_current.SandboxId, _current.Mode, _closeCts.Token);
            await ReconnectAsync();
        }, Text("RdpConnector.PoweringOn", "Powering on…"));
    }

    private void OnSandboxStopped()
    {
        TearDownActiveX();
        SetStatus(Text("RdpConnector.Stopped", "Stopped"));
        ShowOverlay(
            Text("RdpConnector.StoppedTitle", "Sandbox stopped"),
            Text("RdpConnector.StoppedBody", "The sandbox has stopped. Use Power on to start it again."),
            string.Empty);
        UpdateToolbarState();
    }

    private async Task RunLifecycleAsync(Func<Task> action, string busyText)
    {
        if (_busy)
        {
            return;
        }

        try
        {
            SetBusy(true, busyText);
            await action();
        }
        catch (Exception ex)
        {
            await ConfirmAsync(Text("RdpConnector.LifecycleFailedTitle", "Operation failed"), ex.Message);
        }
        finally
        {
            SetBusy(false, null);
        }
    }

    // ----------------------------- Dialogs -----------------------------

    private async Task<bool> ConfirmAsync(string title, string body)
    {
        // The ActiveX child HWND always paints over XAML (airspace), so hide it
        // while a dialog is on screen.
        SetActiveXVisible(false);
        try
        {
            var dialog = new ContentDialog
            {
                Title = title,
                Content = body,
                PrimaryButtonText = "OK",
                CloseButtonText = Text("RdpConnector.Close", "Close"),
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = Root.XamlRoot,
            };

            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        catch
        {
            return false;
        }
        finally
        {
            SetActiveXVisible(true);
        }
    }

    private void SetActiveXVisible(bool visible)
    {
        if (_activeXHandle == 0)
        {
            return;
        }

        NativeMethods.ShowWindow(_activeXHandle, visible ? NativeMethods.SwShow : NativeMethods.SwHide);
        if (visible)
        {
            PositionActiveX();
        }
    }

    // ----------------------------- Full screen -----------------------------

    private void OnToggleFullScreenClick(object sender, RoutedEventArgs e)
    {
        if (_fullScreen)
        {
            AppWindow.SetPresenter(AppWindowPresenterKind.Default);
            _fullScreen = false;
            FullScreenButton.Content = Text("RdpConnector.FullScreen", "Full screen");
        }
        else
        {
            AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
            _fullScreen = true;
            FullScreenButton.Content = Text("RdpConnector.ExitFullScreen", "Exit full screen");
        }

        PositionActiveX();
    }

    private void OnOverlayCloseClick(object sender, RoutedEventArgs e) => Close();

    // ----------------------------- Helpers -----------------------------

    private void SetBusy(bool busy, string? status)
    {
        _busy = busy;
        CtrlAltDelButton.IsEnabled = !busy && _activeX?.IsConnected == true;
        RestartButton.IsEnabled = !busy && _control is not null;
        ShutdownButton.IsEnabled = !busy && _control is not null;
        ForceShutdownButton.IsEnabled = !busy && _control is not null;
        PowerOnButton.IsEnabled = !busy && _control is not null;
        FullScreenButton.IsEnabled = !busy;

        if (status is not null)
        {
            SetStatus(status);
        }
    }

    private void UpdateToolbarState()
    {
        if (_busy)
        {
            return;
        }

        CtrlAltDelButton.IsEnabled = _activeX?.IsConnected == true;
        var lifecycleEnabled = _control is not null;
        RestartButton.IsEnabled = lifecycleEnabled;
        ShutdownButton.IsEnabled = lifecycleEnabled;
        ForceShutdownButton.IsEnabled = lifecycleEnabled;
        PowerOnButton.IsEnabled = lifecycleEnabled;
    }

    private void SetStatus(string text) => StatusText.Text = text;

    private void ShowOverlay(string title, string body, string detail)
    {
        OverlayTitle.Text = title;
        OverlayBody.Text = body;
        OverlayDetail.Text = detail;
        Overlay.Visibility = Visibility.Visible;
        SetActiveXVisible(false);
    }

    private void HideOverlay() => Overlay.Visibility = Visibility.Collapsed;

    private void OnClosed(object sender, WindowEventArgs args)
    {
        _closeCts.Cancel();
        _resizeTimer?.Stop();
        _resizeTimer = null;

        if (_observedXamlRoot is not null)
        {
            _observedXamlRoot.Changed -= OnXamlRootChanged;
            _observedXamlRoot = null;
        }

        TearDownActiveX();
    }

    private void TearDownActiveX()
    {
        _resizeTimer?.Stop();
        _resizeTimer = null;

        var activeX = _activeX;
        _activeX = null;
        _activeXHandle = nint.Zero;

        if (activeX is not null)
        {
            activeX.Connected -= OnSessionConnected;
            activeX.LogonComplete -= OnSessionLogonComplete;
            activeX.Disconnected -= OnSessionDisconnected;
            activeX.FatalError -= OnSessionFatalError;
            activeX.LogonError -= OnSessionLogonError;

            try
            {
                activeX.Disconnect();
            }
            catch
            {
                // Best effort.
            }

            try
            {
                activeX.Dispose();
            }
            catch
            {
                // Best effort.
            }
        }

        try
        {
            _activeXHost?.Dispose();
        }
        catch
        {
            // Best effort.
        }

        _activeXHost = null;
        try
        {
            _connector?.Dispose();
        }
        catch
        {
            // Best effort.
        }

        _connector = null;
    }

    private sealed class HwndOwner : System.Windows.Forms.IWin32Window
    {
        public HwndOwner(nint handle) => Handle = handle;

        public nint Handle { get; }
    }
}
