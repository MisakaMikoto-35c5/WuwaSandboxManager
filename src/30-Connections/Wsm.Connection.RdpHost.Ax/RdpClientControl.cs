using System.Drawing;
using System.Windows.Forms;
using AxMSTSCLib;
using MSTSCLib;
using Wsm.Connection.RdpBase;
using Wsm.Connection.RdpHost;
using Wsm.Hcs.Interop;

namespace Wsm.Connection.RdpHost.Ax;

/// <summary>
/// The shared <c>mstscax</c> ActiveX host. It is a plain WinForms control so it
/// can be embedded by both connector presentations: the WPF connector hosts it
/// through a <c>WindowsFormsHost</c>, and the WinUI 3 connector hosts its HWND as
/// a child window. It owns the strongly typed <see cref="AxMsRdpClient10NotSafeForScripting"/>
/// and exposes a UI-agnostic API (connect, disconnect, send Ctrl+Alt+Del) plus
/// session events.
/// <para>
/// The control must be constructed and connected on an STA thread that pumps
/// messages (the WPF dispatcher or the WinUI dispatcher): the RDPBASE completion
/// callback and the ActiveX itself require it.
/// </para>
/// </summary>
public sealed class RdpClientControl : UserControl
{
    /// <summary>
    /// Process-wide gate around <c>IMsRdpClient10.Connect</c>. mstscax performs
    /// one-time, process-global initialization inside <c>Connect</c> (window
    /// class registration and shared state) without any synchronization: two
    /// controls connecting at the same moment in this process fail with
    /// <c>ERROR_CLASS_ALREADY_EXISTS</c> ("class already exists") or a bogus
    /// <c>OutOfMemoryException</c>. Connects are therefore serialized.
    /// </summary>
    private static readonly SemaphoreSlim ConnectGate = new(1, 1);

    private const int VkControl = 0x11;
    private const int VkMenu = 0x12;   // ALT
    private const int VkDelete = 0x2E;
    private const int MinimumDesktopWidth = 1280;
    private const int MinimumDesktopHeight = 720;
    private const int MinimumPipeDesktopWidth = 200;
    private const int MinimumPipeDesktopHeight = 150;

    /// <summary>
    /// The smallest surface size, in physical pixels, the host may pin the
    /// session desktop to. Smaller values are treated as "not measured yet":
    /// pinning a 1 x 1 surface is what turns the guest desktop into a
    /// <c>SmartSizing</c>-upscaled, blurry image.
    /// </summary>
    private const int MinimumPinnedSurfacePixels = 16;

    private const string CmsConnectMutexName = @"Local\WsmCmsRdpConnect";

    private readonly AxMsRdpClient10NotSafeForScripting _client;
    private volatile bool _connected;
    private RdpSessionRequest? _request;
    private Mutex? _cmsConnectMutex;
    private (int Width, int Height, int ScaleFactor)? _surfaceSize;
    private RdpSessionDisplaySettings? _appliedDisplay;
    private IRdpSessionDisplay? _sessionDisplay;

    public RdpClientControl()
    {
        BackColor = Color.Black;
        Dock = DockStyle.Fill;

        _client = new AxMsRdpClient10NotSafeForScripting { Dock = DockStyle.Fill };
        Controls.Add(_client);

        _client.OnConnected += (_, _) =>
        {
            _connected = true;
            Connected?.Invoke(this, EventArgs.Empty);
        };
        _client.OnDisconnected += (_, args) =>
        {
            _connected = false;
            ReleaseCmsConnectGate();
            Disconnected?.Invoke(this, new RdpDisconnectEventArgs(args.discReason));
        };
        _client.OnFatalError += (_, args) =>
        {
            _connected = false;
            ReleaseCmsConnectGate();
            FatalError?.Invoke(this, args.errorCode);
        };
        _client.OnLogonError += (_, args) => LogonError?.Invoke(this, args.lError);
        _client.OnRemoteDesktopSizeChange += (_, args) =>
            ConnectionEventLog.Write(
                "RemoteDesktopSize",
                $"actual={args.width}x{args.height} surface={DescribeSurface()}");
        _client.OnLoginComplete += (_, _) =>
        {
            try
            {
                _ = CompleteLogonAfterDelayAsync().ContinueWith(
                    task => ConnectionEventLog.Write("ContainerSessionReleaseTaskFailed", task.Exception?.ToString() ?? string.Empty),
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted,
                    TaskScheduler.Default);
            }
            catch (Exception ex)
            {
                ConnectionEventLog.Write("ContainerSessionReleaseTaskFailed", ex.ToString());
            }
        };
    }

    /// <summary>Raised when the session connects.</summary>
    public event EventHandler? Connected;

    /// <summary>Raised after guest logon and any CMS post-logon preparation complete.</summary>
    public event EventHandler? LogonComplete;

    /// <summary>Raised when the session is disconnected (locally or remotely).</summary>
    public event EventHandler<RdpDisconnectEventArgs>? Disconnected;

    /// <summary>Raised on a fatal session error (carries the raw error code).</summary>
    public event EventHandler<int>? FatalError;

    /// <summary>Raised on a logon error (carries the raw logon error code).</summary>
    public event EventHandler<int>? LogonError;

    /// <summary>Set when <see cref="ConnectAsync"/> could not present the session.</summary>
    public Exception? ConnectFailure { get; private set; }

    /// <summary>Serializes CMS logon and release across connector processes without blocking this process's STA message pump.</summary>
    private async Task AcquireCmsConnectGateAsync(CancellationToken cancellationToken)
    {
        var mutex = new Mutex(false, CmsConnectMutexName);
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(120);
            while (true)
            {
                bool acquired;
                try
                {
                    acquired = mutex.WaitOne(0);
                }
                catch (AbandonedMutexException)
                {
                    acquired = true;
                }

                if (acquired)
                {
                    _cmsConnectMutex = mutex;
                    return;
                }

                if (DateTime.UtcNow >= deadline)
                {
                    throw new TimeoutException("Timed out waiting for another CMS desktop to finish logging on.");
                }

                await Task.Delay(100, cancellationToken).ConfigureAwait(true);
            }
        }
        catch
        {
            mutex.Dispose();
            throw;
        }
    }

    private void ReleaseCmsConnectGate()
    {
        var mutex = _cmsConnectMutex;
        _cmsConnectMutex = null;
        if (mutex is null)
        {
            return;
        }

        try
        {
            mutex.ReleaseMutex();
        }
        catch (Exception ex) when (ex is ApplicationException or ObjectDisposedException)
        {
            ConnectionEventLog.Write("ContainerSessionGateReleaseFailed", ex.Message);
        }
        finally
        {
            mutex.Dispose();
        }
    }

    private async Task CompleteLogonAfterDelayAsync()
    {
        try
        {
            if (_request?.ReleaseContainerSessionAfterLogon == true)
            {
                ConnectionEventLog.Write("ContainerSessionReleaseScheduled", _request.VmId.ToString());
                await Task.Delay(TimeSpan.FromSeconds(20));
                ConnectionEventLog.Write("ContainerSessionReleaseStarted", _request.VmId.ToString());
            }

            await CompleteLogonAsync(ContainerComSession.ReleaseAfterLogon);
        }
        catch
        {
            ReleaseCmsConnectGate();
            throw;
        }
    }

    internal async Task CompleteLogonAsync(Func<Guid, Task> release)
    {
        try
        {
            if (_request is not null)
            {
                await ContainerSessionLogon.ReleaseAsync(_request, release);
            }
        }
        catch (Exception ex)
        {
            ConnectionEventLog.Write("ContainerSessionReleaseFailed", $"{_request?.VmId}: {ex}");
        }
        finally
        {
            ReleaseCmsConnectGate();
        }

        LogonComplete?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// The strongly typed ActiveX client. Exposed to the test project so the
    /// settings the control applies can be asserted against the real
    /// <c>mstscax</c> object instead of a stand-in.
    /// </summary>
    internal AxMsRdpClient10NotSafeForScripting Client => _client;

    /// <summary>Whether the session is currently connected.</summary>
    public bool IsConnected => _connected && _client.Connected != 0;

    /// <summary>
    /// Configures and connects the ActiveX client. <paramref name="endpointProvider"/>
    /// acquires the RDPBASE named-pipe endpoint (named-pipe transport); it is null
    /// for the TCP transport.
    /// </summary>
    public async Task ConnectAsync(
        RdpSessionRequest request,
        Func<CancellationToken, Task<object>>? endpointProvider,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (request.ReleaseContainerSessionAfterLogon)
            {
                await AcquireCmsConnectGateAsync(cancellationToken).ConfigureAwait(true);
            }

            object? endpoint = null;
            if (string.IsNullOrWhiteSpace(request.ServerAddress))
            {
                if (endpointProvider is null)
                {
                    throw new InvalidOperationException("A named-pipe session requires an endpoint provider.");
                }

                endpoint = await endpointProvider(cancellationToken).ConfigureAwait(true);
            }

            ApplySettings(request);

            if (request.ServerAddress is { Length: > 0 })
            {
                _client.Server = request.ServerAddress;
                _client.AdvancedSettings9.RDPPort = request.ServerPort;
            }
            else
            {
                var endpointObject = endpoint!;
                _client.AdvancedSettings9.set_ConnectWithEndpoint(ref endpointObject);
            }

            await ConnectGate.WaitAsync(cancellationToken).ConfigureAwait(true);
            try
            {
                _client.Connect();
            }
            finally
            {
                ConnectGate.Release();
            }
        }
        catch (Exception ex)
        {
            ReleaseCmsConnectGate();
            ConnectFailure = ex;
            throw;
        }
    }

    /// <summary>
    /// Sends Ctrl+Alt+Del to the session through the ActiveX
    /// <c>IMsRdpClientNonScriptable.SendKeys</c> SAS support.
    /// </summary>
    public void SendCtrlAltDel()
    {
        if (!IsConnected)
        {
            return;
        }

        try
        {
            var nonScriptable = (IMsRdpClientNonScriptable)_client.GetOcx()!;
            var keys = new[] { VkControl, VkMenu, VkDelete };

            var down = new[] { true, true, true };
            nonScriptable.SendKeys(keys.Length, ref down[0], ref keys[0]);

            var up = new[] { false, false, false };
            nonScriptable.SendKeys(keys.Length, ref up[0], ref keys[0]);
        }
        catch (Exception ex)
        {
            ConnectFailure ??= ex;
        }
    }

    /// <summary>
    /// Records the physical pixel size of the surface that hosts the control and
    /// the monitor's display scaling, and pins the guest desktop to them.
    /// <para>
    /// A host that embeds the control in its own window (the WinUI 3 connector's
    /// owned popup) knows the exact surface size in device pixels; the control's
    /// own <see cref="Control.Width"/> is only trustworthy once WinForms has
    /// laid out that popup, which can be later than the moment the session is
    /// connected. Pinning the size removes that timing dependency: the desktop
    /// is negotiated against the surface, not against whatever bounds the hosted
    /// control happened to have when <c>Connect</c> ran.
    /// </para>
    /// <para>
    /// <paramref name="desktopScaleFactor"/> is the scaling of the display the
    /// host window is on, in percent (100 = 96 DPI; see
    /// <see cref="RdpDisplayScale"/>). It travels with the size because a window
    /// moved to a display with another DPI must renegotiate the guest's scale,
    /// not only its pixel size.
    /// </para>
    /// <para>
    /// This only records the display. Before the connection it is applied by
    /// <see cref="ApplySettings(RdpSessionRequest)"/>; on a connected session the
    /// host calls <see cref="UpdateRemoteDesktopSize"/> (usually after coalescing
    /// a resize burst) to push it to the guest.
    /// </para>
    /// </summary>
    public void SetSurfaceSize(
        int widthPixels,
        int heightPixels,
        int desktopScaleFactor = RdpDisplayScale.OneToOne)
    {
        if (widthPixels < MinimumPinnedSurfacePixels || heightPixels < MinimumPinnedSurfacePixels)
        {
            // Not measured yet: never pin a degenerate desktop.
            return;
        }

        _surfaceSize = (
            widthPixels,
            heightPixels,
            Math.Clamp(desktopScaleFactor, RdpDisplayScale.OneToOne, RdpDisplayScale.Maximum));
    }

    /// <summary>
    /// Re-applies the remote display after the hosting surface was resized or
    /// moved to a display with another DPI, so the guest desktop follows the
    /// window.
    /// <para>
    /// Before the session connects this writes <c>DesktopWidth</c>/<c>DesktopHeight</c>
    /// (the only supported way to choose the desktop size). Once connected it
    /// uses <c>IMsRdpClient9.UpdateSessionDisplaySettings</c>: Microsoft documents
    /// the two properties as pre-connect only, so relying on them after
    /// <c>Connect</c> leaves a smaller guest desktop that <c>SmartSizing</c>
    /// stretches over the window — a blurry picture. The display is only pushed
    /// when it actually changed, so a layout storm cannot flood the session with
    /// resize requests.
    /// </para>
    /// </summary>
    public void UpdateRemoteDesktopSize() => UpdateRemoteDesktopSize(_sessionDisplay, IsConnected);

    /// <summary>
    /// Testable core of <see cref="UpdateRemoteDesktopSize"/>: the host passes a
    /// session-display sink (or <c>null</c> for the real ActiveX one) and whether
    /// the session is connected, so both branches can be asserted without a live
    /// sandbox.
    /// </summary>
    internal void UpdateRemoteDesktopSize(IRdpSessionDisplay? display, bool connected)
    {
        try
        {
            var target = ResolveTargetDisplay();
            if (target is not { } settings)
            {
                return;
            }

            if (_appliedDisplay == settings)
            {
                return;
            }

            // A live session that supports dynamic display updates renegotiates the
            // guest desktop; a RemoteApp session has no full desktop to resize, and
            // refusing sessions keep the pre-connect properties below.
            if (connected && _request?.RemoteApp != true)
            {
                try
                {
                    (display ??= _sessionDisplay ??= new AxRdpSessionDisplay(_client))
                        .UpdateDisplay(settings);
                    _appliedDisplay = settings;
                    ConnectionEventLog.Write(
                        "DesktopSize",
                        $"target={settings.WidthPixels}x{settings.HeightPixels} " +
                        $"scale={settings.DesktopScaleFactor}% surface={DescribeSurface()} " +
                        "connected=True path=live");
                    return;
                }
                catch (Exception ex)
                {
                    // Container/framebuffer sessions may refuse a live resize;
                    // fall through to the connect-time properties and SmartSizing.
                    ConnectionEventLog.Write(
                        "SessionDisplayUpdateFallback",
                        $"{settings.WidthPixels}x{settings.HeightPixels}@{settings.DesktopScaleFactor}%: " +
                        $"{ex.GetType().Name}: {ex.Message}");
                }
            }

            ApplyConnectTimeDesktopSize(settings);
            ConnectionEventLog.Write(
                "DesktopSize",
                $"target={settings.WidthPixels}x{settings.HeightPixels} " +
                $"scale={settings.DesktopScaleFactor}% surface={DescribeSurface()} connected={connected} " +
                $"path={(connected ? "fallback" : "connect-time")}");
        }
        catch (Exception ex)
        {
            ConnectionEventLog.Write("DesktopSizeFailed", ex.ToString());
        }
    }

    /// <summary>
    /// The display the session should use, or null when no request is known yet.
    /// The pinned surface size and its scale win over the hosted control's
    /// bounds, so the desktop never depends on when WinForms laid the hosted
    /// popup out — and a window dragged to a display with another DPI asks for
    /// the new scale even when its pixel size did not change.
    /// </summary>
    private RdpSessionDisplaySettings? ResolveTargetDisplay()
    {
        var request = _request;
        if (request is null)
        {
            return null;
        }

        var useTcp = request.ServerAddress is { Length: > 0 };
        var scaleFactor = _surfaceSize?.ScaleFactor ?? RdpDisplayScale.OneToOne;
        var width = _surfaceSize?.Width ?? Width;
        var height = _surfaceSize?.Height ?? Height;

        if (request.RemoteApp)
        {
            // RAIL presents remote windows, not a desktop: keep the historical
            // behaviour of only carrying the size through the connect-time
            // properties, without a live display renegotiation.
            return new RdpSessionDisplaySettings(width, height, scaleFactor);
        }

        return useTcp
            ? new RdpSessionDisplaySettings(
                Math.Max(width, MinimumDesktopWidth),
                Math.Max(height, MinimumDesktopHeight),
                scaleFactor)
            : new RdpSessionDisplaySettings(
                Math.Max(width, MinimumPipeDesktopWidth),
                Math.Max(height, MinimumPipeDesktopHeight),
                scaleFactor);
    }

    private void ApplyConnectTimeDesktopSize(RdpSessionDisplaySettings settings)
    {
        if (_client.DesktopWidth != settings.WidthPixels)
        {
            _client.DesktopWidth = settings.WidthPixels;
        }

        if (_client.DesktopHeight != settings.HeightPixels)
        {
            _client.DesktopHeight = settings.HeightPixels;
        }

        // The scale factor is part of the connect-time display too (it is written
        // to the pre-connect extended settings by ApplySettings), so the applied
        // state carries the whole display.
        _appliedDisplay = settings;
    }

    private string DescribeSurface()
        => _surfaceSize is { } surface
            ? $"{surface.Width}x{surface.Height}@{surface.ScaleFactor}%"
            : "unset";

    /// <summary>Disconnects the client gracefully (best effort).</summary>
    public void Disconnect()
    {
        try
        {
            if (_client.Connected != 0)
            {
                _client.Disconnect();
            }
        }
        catch
        {
            // Best effort: the control may already be gone.
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Disconnect();
            ReleaseCmsConnectGate();
        }

        base.Dispose(disposing);
    }

    internal void ApplySettings(RdpSessionRequest request)
    {
        ApplySettings(request, new AxRdpRemoteAppSettings(_client));
    }

    /// <summary>
    /// Applies the session settings to the control, writing the RemoteApp
    /// (RAIL) configuration through <paramref name="remoteAppSettings"/>.
    /// </summary>
    internal void ApplySettings(RdpSessionRequest request, IRdpRemoteAppSettings remoteAppSettings)
    {
        _request = request;
        var advanced = _client.AdvancedSettings9;

        // Mirror the platform's own remote-session client: NLA is not used, the
        // security layer is negotiated, server authentication is not required, and
        // the credential is supplied in clear text.
        advanced.EnableCredSspSupport = false;
        advanced.NegotiateSecurityLayer = true;
        advanced.AuthenticationLevel = 0;

        advanced.DisableCtrlAltDel = 1;
        advanced.DisplayConnectionBar = true;
        advanced.RedirectClipboard = request.Redirections.Clipboard;
        advanced.RedirectPrinters = request.Redirections.Printer;
        advanced.RedirectSmartCards = request.Redirections.SmartCard;
        advanced.RedirectDevices = false;
        advanced.RedirectDrives = false;
        advanced.RedirectDirectX = false;
        advanced.RedirectPorts = false;
        advanced.RedirectPOSDevices = false;
        advanced.SmartSizing = true;
        advanced.keepAliveInterval = 10000;
        advanced.MinutesToIdleTimeout = 0;
        advanced.overallConnectionTimeout = 120;
        advanced.PerformanceFlags = 132;
        advanced.NetworkConnectionType = 6u;
        advanced.EnableAutoReconnect = true;
        advanced.MaxReconnectAttempts = 5;
        advanced.RelativeMouseMode = true;
        advanced.VideoPlaybackMode = 0u;

        // The desktop size must be chosen before Connect. When the host pinned the
        // physical surface size, that is the authoritative size for every transport
        // (the named-pipe transport reaches the same RDP endpoint a TCP session does,
        // so it negotiates its desktop the same way — and leaving it to the hosted
        // control's bounds is exactly what produced an upscaled, blurry desktop when
        // the connector connected before WinForms had laid the popup out). Without a
        // pinned size the historical behaviour is kept: only a TCP full-desktop
        // session derives its size from the hosted control.
        if (!request.RemoteApp)
        {
            if (_surfaceSize is not null && ResolveTargetDisplay() is { } pinned)
            {
                ApplyConnectTimeDesktopSize(pinned);
                ConnectionEventLog.Write(
                    "DesktopSizePinned",
                    $"target={pinned.WidthPixels}x{pinned.HeightPixels} scale={pinned.DesktopScaleFactor}% " +
                    $"surface={DescribeSurface()} " +
                    $"transport={(request.ServerAddress is { Length: > 0 } ? "tcp" : "pipe")}");
            }
            else if (request.ServerAddress is { Length: > 0 })
            {
                ApplyConnectTimeDesktopSize(new RdpSessionDisplaySettings(
                    Math.Max(Width, MinimumDesktopWidth),
                    Math.Max(Height, MinimumDesktopHeight),
                    RdpDisplayScale.OneToOne));
            }
        }

        _client.UserName = request.UserName;
        advanced.ClearTextPassword = request.Password;

        var extended = (IMsRdpExtendedSettings)_client.GetOcx()!;
        // The workspace id scopes the client's per-process session tracking; it
        // must differ per sandbox, or connections made from this process are
        // treated as one workspace and a new connect bumps the previous session.
        SetExtended(
            extended,
            "Workspace Id",
            request.VmId != Guid.Empty ? $"in WindowsSandbox:{request.VmId}" : "in WindowsSandbox");

        // The display scale is part of the connection handshake, not the live
        // display API: both extended properties are documented as values that
        // cannot be changed after the connection started. Writing them keeps the
        // guest UI at the same apparent size as the local UI — the desktop is
        // already pinned to the surface's physical pixels, so without a scale
        // factor a 150% monitor would run the guest at 100% and its content would
        // look too small. A 100% session keeps its historical handshake, and a
        // refused write only loses the scale (the picture stays sharp), so it
        // must not take the session down.
        if (!request.RemoteApp &&
            _surfaceSize is { } surface &&
            surface.ScaleFactor != RdpDisplayScale.OneToOne)
        {
            TrySetExtended(extended, "DesktopScaleFactor", (uint)surface.ScaleFactor);
            TrySetExtended(
                extended,
                "DeviceScaleFactor",
                (uint)RdpDisplayScale.StandardDeviceScaleFactor);
        }

        if (string.IsNullOrWhiteSpace(request.ServerAddress))
        {
            // Container/pipe-only knobs. The HiDef container channel drives full
            // screen and the framebuffer and routes by container GUID; over TCP
            // there is no container channel and setting these crashes the control.
            advanced.ContainerHandledFullScreen = 1;
            SetExtended(extended, "ClientDeviceName", request.VmId.ToString());
            SetExtended(extended, "EnableHardwareMode", true);
            SetExtended(extended, "EnableFrameBufferRedirection", true);
            if (request.VmId != Guid.Empty)
            {
                SetExtended(extended, "HiDefRemoteAppContainerGUID", $"{{{request.VmId}}}");
            }
        }

        SetExtended(extended, "AllowSasSequenceTransmission", false);
        SetExtended(extended, "DisableAutoReconnectComponent", true);

        if (request.RemoteApp)
        {
            // The WDAG guest is RemoteApp-only: it has no explorer desktop and does
            // not publish an application list, so the client must name the program
            // to start. Without it the guest tears the empty session down.
            //
            // The bootstrap also asks the guest for the RemoteApp session shell
            // (rdpinit.exe), the same contract as a published-application .rdp
            // ("alternate shell:s:rdpinit.exe"). The shell serves the RAIL
            // channel and starts the program named above; without it the guest
            // runs a plain desktop session and the RAIL exec order has no
            // server-side listener. Both are required, so a refused write aborts
            // the session instead of degrading it into a desktop session.
            RdpRemoteAppBootstrap.Apply(
                remoteAppSettings,
                request.RemoteAppProgram ?? string.Empty,
                arguments: null);
        }
        else
        {
            // A reused control must not keep the RemoteApp configuration of its
            // previous session: a full desktop session must not ask the guest
            // for the RemoteApp session shell.
            RdpRemoteAppBootstrap.Clear(remoteAppSettings);
        }

        var nonScriptable = (IMsRdpClientNonScriptable7)_client.GetOcx()!;
        var uiParent = new _RemotableHandle { fContext = Handle.ToInt32() };
        nonScriptable.set_UIParentWindowHandle(ref uiParent);
        nonScriptable.AllowCredentialSaving = false;
        nonScriptable.AllowPromptingForCredentials = false;
        nonScriptable.PromptForCredentials = false;
        nonScriptable.PromptForCredsOnClient = false;
        nonScriptable.WarnAboutSendingCredentials = false;
        nonScriptable.MarkRdpSettingsSecure = true;
    }

    private static void SetExtended(IMsRdpExtendedSettings settings, string name, object value)
        => settings.set_Property(name, ref value);

    /// <summary>
    /// Writes an extended setting whose failure is cosmetic (the display scale):
    /// the write is logged and ignored instead of failing the connection.
    /// </summary>
    private static void TrySetExtended(IMsRdpExtendedSettings settings, string name, object value)
    {
        try
        {
            SetExtended(settings, name, value);
        }
        catch (Exception ex)
        {
            ConnectionEventLog.Write(
                "DesktopScaleFactorFailed",
                $"{name}: {ex.GetType().Name}: {ex.Message}");
        }
    }
}

/// <summary>Disconnection details raised by <see cref="RdpClientControl.Disconnected"/>.</summary>
public sealed class RdpDisconnectEventArgs : EventArgs
{
    public RdpDisconnectEventArgs(int reason)
    {
        Reason = reason;
    }

    /// <summary>The raw <c>OnDisconnected</c> reason code.</summary>
    public int Reason { get; }

    /// <summary>A short, human-readable description of <see cref="Reason"/>.</summary>
    public string ReasonText => Describe(Reason);

    private static string Describe(int discReason) => discReason switch
    {
        // Values are the documented IMsTscAxEvents::OnDisconnected disconnectReason
        // codes (Microsoft Learn: "IMsTscAxEvents OnDisconnected method").
        0 => "No additional information is available.",
        1 => "The local client ended the session.",
        2 => "The sandbox ended the session (remote disconnection by user).",
        3 => "The sandbox server ended the session.",
        260 => "The sandbox address could not be resolved (DNS lookup failed).",
        262 => "The client ran out of memory.",
        264 => "The connection attempt timed out.",
        516 => "The connection to the sandbox could not be established (socket connect failed).",
        518 => "The client ran out of memory.",
        774 => "The client ran out of memory.",
        1028 => "The connection to the sandbox was lost (socket receive failed).",
        1288 => "The sandbox address could not be resolved (DNS lookup failed).",
        1798 => "The server certificate could not be unpacked.",
        2056 => "Licensing negotiation failed.",
        2312 => "Licensing timed out.",
        3078 => "The session ended because of a decryption error.",
        3080 => "The session ended because of a decompression error.",
        _ => "The session ended unexpectedly.",
    };
}

