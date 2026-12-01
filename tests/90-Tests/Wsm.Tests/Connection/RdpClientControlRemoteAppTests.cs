using System;
using System.Drawing;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows.Forms;
using MSTSCLib;
using Wsm.Connection.RdpBase;
using Wsm.Connection.RdpHost;
using Wsm.Connection.RdpHost.Ax;
using Xunit;

namespace Wsm.Tests.Connection;

/// <summary>
/// Covers the RemoteApp (RAIL) bootstrap the shared <c>mstscax</c> host applies
/// before it connects. The assertions read the real ActiveX control's own
/// properties, so they cover what the guest is actually told — not a stand-in.
/// <para>
/// The control must be created, hosted and configured on an STA thread that
/// pumps messages, exactly like the WPF (<c>WindowsFormsHost</c>) and WinUI 3
/// (child HWND) connectors do.
/// </para>
/// </summary>
[Collection("mstscax ActiveX host")]
public sealed class RdpClientControlRemoteAppTests
{
    /// <summary>
    /// The session shell a RemoteApp connection requests: the
    /// <c>alternate shell:s:rdpinit.exe</c> of a published-application
    /// <c>.rdp</c>, i.e. the guest's "RemoteApp Logon Application" that serves
    /// the RAIL channel and launches the requested program.
    /// </summary>
    private const string RemoteAppSessionShell = "rdpinit.exe";

    private const string RemoteAppProgram = @"C:\Windows\System32\notepad.exe";

    /// <summary>
    /// How long the STA thread that hosts the ActiveX control may take. The
    /// thread is joined with a timeout so a control that blocks (or a message
    /// pump that never returns) fails the test instead of hanging the whole
    /// test run.
    /// </summary>
    private static readonly TimeSpan StaTimeout = TimeSpan.FromSeconds(60);

    [Fact]
    public void Apply_settings_does_not_override_the_pipe_desktop_size()
    {
        WithHostedControl(control =>
        {
            var width = control.Client.DesktopWidth;
            var height = control.Client.DesktopHeight;

            control.ApplySettings(new RdpSessionRequest
            {
                PipeName = @"\\.\pipe\wsm-test",
                RemoteApp = false,
            });

            Assert.Equal(width, control.Client.DesktopWidth);
            Assert.Equal(height, control.Client.DesktopHeight);
        });
    }

    [Fact]
    public void Apply_settings_uses_the_control_size_for_a_full_desktop()
    {
        WithHostedControl(control =>
        {
            control.Bounds = new Rectangle(0, 0, 1264, 717);
            var vmId = Guid.NewGuid();
            control.ApplySettings(new RdpSessionRequest
            {
                SandboxId = vmId,
                VmId = vmId,
                PipeName = @"\\.\pipe\wsm-test",
                ServerAddress = "192.0.2.10",
                RemoteApp = false,
            });

            Assert.Equal(Math.Max(control.Width, 1280), control.Client.DesktopWidth);
            Assert.Equal(Math.Max(control.Height, 720), control.Client.DesktopHeight);
        }, new Size(1264, 717), owned: true);
    }

    /// <summary>
    /// A host that knows the exact physical surface size pins it on the control,
    /// and the desktop size is then chosen from it for the named-pipe transport as
    /// well. Leaving the pipe desktop to the hosted control's bounds is what made
    /// the WinUI 3 connector bring up a session before WinForms had laid its popup
    /// out: the guest desktop was smaller than the window and <c>SmartSizing</c>
    /// stretched it into a blurry picture.
    /// </summary>
    [Fact]
    public void Apply_settings_pins_the_surface_size_for_a_pipe_full_desktop()
    {
        WithHostedControl(control =>
        {
            control.SetSurfaceSize(1264, 727);

            control.ApplySettings(new RdpSessionRequest
            {
                PipeName = @"\\.\pipe\wsm-test",
                RemoteApp = false,
            });

            Assert.Equal(1264, control.Client.DesktopWidth);
            Assert.Equal(727, control.Client.DesktopHeight);
        });
    }

    [Fact]
    public void Apply_settings_pins_the_surface_size_for_a_tcp_full_desktop()
    {
        WithHostedControl(control =>
        {
            control.SetSurfaceSize(1264, 727);

            control.ApplySettings(new RdpSessionRequest
            {
                PipeName = @"\\.\pipe\wsm-test",
                ServerAddress = "192.0.2.10",
                ServerPort = 3389,
                RemoteApp = false,
            });

            // The TCP transport keeps its 1280 x 720 floor, so a slightly narrower
            // surface is negotiated at the floor; the height already clears it.
            Assert.Equal(1280, control.Client.DesktopWidth);
            Assert.Equal(727, control.Client.DesktopHeight);
        });
    }

    /// <summary>
    /// A RemoteApp session has no guest desktop to size: the pinned surface size
    /// must not leak into the RAIL bootstrap.
    /// </summary>
    [Fact]
    public void Apply_settings_does_not_pin_a_remote_app_session()
    {
        WithHostedControl(control =>
        {
            var width = control.Client.DesktopWidth;
            var height = control.Client.DesktopHeight;

            control.SetSurfaceSize(1264, 727);
            control.ApplySettings(new RdpSessionRequest
            {
                PipeName = @"\\.\pipe\wsm-test",
                RemoteApp = true,
                RemoteAppProgram = RemoteAppProgram,
            });

            Assert.Equal(width, control.Client.DesktopWidth);
            Assert.Equal(height, control.Client.DesktopHeight);
        });
    }

    /// <summary>
    /// The unmeasured guard: a 1 x 1 (or otherwise degenerate) surface must never
    /// pin the desktop, because that is exactly the size the session would then be
    /// stuck at.
    /// </summary>
    [Fact]
    public void Set_surface_size_ignores_an_unmeasured_surface()
    {
        WithHostedControl(control =>
        {
            var width = control.Client.DesktopWidth;
            var height = control.Client.DesktopHeight;

            control.SetSurfaceSize(1, 1);
            control.ApplySettings(new RdpSessionRequest
            {
                PipeName = @"\\.\pipe\wsm-test",
                RemoteApp = false,
            });

            Assert.Equal(width, control.Client.DesktopWidth);
            Assert.Equal(height, control.Client.DesktopHeight);
        });
    }

    [Fact]
    public void Update_remote_desktop_size_pins_the_size_before_the_session_connects()
    {
        WithHostedControl(control =>
        {
            control.ApplySettings(new RdpSessionRequest
            {
                PipeName = @"\\.\pipe\wsm-test",
                RemoteApp = false,
            });

            control.SetSurfaceSize(1180, 680);
            control.UpdateRemoteDesktopSize();

            Assert.Equal(1180, control.Client.DesktopWidth);
            Assert.Equal(680, control.Client.DesktopHeight);
        });
    }

    /// <summary>
    /// A connected session is resized through the documented live-display call, not
    /// through <c>DesktopWidth</c>/<c>DesktopHeight</c> (which only apply before
    /// <c>Connect</c>). This is what keeps the picture 1:1 after a window resize.
    /// </summary>
    [Fact]
    public void Update_remote_desktop_size_uses_the_session_display_api_while_connected()
    {
        WithHostedControl(control =>
        {
            control.ApplySettings(new RdpSessionRequest
            {
                PipeName = @"\\.\pipe\wsm-test",
                RemoteApp = false,
            });
            var width = control.Client.DesktopWidth;
            var height = control.Client.DesktopHeight;
            var display = new RecordingSessionDisplay();

            control.SetSurfaceSize(1300, 760);
            control.UpdateRemoteDesktopSize(display, connected: true);

            Assert.Equal([new RdpSessionDisplaySettings(1300, 760, 100)], display.Requests);
            Assert.Equal(width, control.Client.DesktopWidth);
            Assert.Equal(height, control.Client.DesktopHeight);
        });
    }

    [Fact]
    public void Update_remote_desktop_size_is_not_repeated_for_the_same_size()
    {
        WithHostedControl(control =>
        {
            control.ApplySettings(new RdpSessionRequest
            {
                PipeName = @"\\.\pipe\wsm-test",
                RemoteApp = false,
            });
            var display = new RecordingSessionDisplay();

            control.SetSurfaceSize(1300, 760);
            control.UpdateRemoteDesktopSize(display, connected: true);
            control.UpdateRemoteDesktopSize(display, connected: true);

            Assert.Single(display.Requests);
        });
    }

    /// <summary>
    /// A window moved to a display with another DPI renegotiates the guest's scale
    /// even though the surface's pixel size did not change: the display settings
    /// carry the monitor percentage, not only the size.
    /// </summary>
    [Fact]
    public void Update_remote_desktop_size_pushes_a_scale_change_without_a_size_change()
    {
        WithHostedControl(control =>
        {
            control.ApplySettings(new RdpSessionRequest
            {
                PipeName = @"\\.\pipe\wsm-test",
                RemoteApp = false,
            });
            var display = new RecordingSessionDisplay();

            control.SetSurfaceSize(1280, 800, 100);
            control.UpdateRemoteDesktopSize(display, connected: true);
            control.SetSurfaceSize(1280, 800, 150);
            control.UpdateRemoteDesktopSize(display, connected: true);

            Assert.Equal(
                [
                    new RdpSessionDisplaySettings(1280, 800, 100),
                    new RdpSessionDisplaySettings(1280, 800, 150),
                ],
                display.Requests);
        });
    }

    /// <summary>
    /// The initial scale is negotiated as part of the connection: the control
    /// writes the documented pre-connect <c>DesktopScaleFactor</c> (with the
    /// standard device scale factor) when the surface carries a non-100% scale.
    /// </summary>
    [Fact]
    public void Apply_settings_writes_the_desktop_scale_factor_before_connecting()
    {
        WithHostedControl(control =>
        {
            control.SetSurfaceSize(1920, 1200, 150);

            control.ApplySettings(new RdpSessionRequest
            {
                PipeName = @"\\.\pipe\wsm-test",
                RemoteApp = false,
            });

            var extended = (IMsRdpExtendedSettings)control.Client.GetOcx()!;
            Assert.Equal(
                150u,
                Convert.ToUInt32(extended.get_Property("DesktopScaleFactor"), CultureInfo.InvariantCulture));
            Assert.Equal(
                100u,
                Convert.ToUInt32(extended.get_Property("DeviceScaleFactor"), CultureInfo.InvariantCulture));
        });
    }

    /// <summary>
    /// Container/framebuffer sessions can refuse a live display update. The
    /// failure must stay contained: the control falls back to the connect-time
    /// properties (and <c>SmartSizing</c>) instead of faulting the connector.
    /// </summary>
    [Fact]
    public void Update_remote_desktop_size_falls_back_when_the_session_display_api_fails()
    {
        WithHostedControl(control =>
        {
            control.ApplySettings(new RdpSessionRequest
            {
                PipeName = @"\\.\pipe\wsm-test",
                RemoteApp = false,
            });
            var display = new RecordingSessionDisplay(fail: true);

            control.SetSurfaceSize(1300, 760);
            control.UpdateRemoteDesktopSize(display, connected: true);

            Assert.Equal([new RdpSessionDisplaySettings(1300, 760, 100)], display.Requests);
            Assert.Equal(1300, control.Client.DesktopWidth);
            Assert.Equal(760, control.Client.DesktopHeight);
        });
    }

    [Fact]
    public void Update_remote_desktop_size_does_not_renegotiate_a_remote_app_session()
    {
        WithHostedControl(control =>
        {
            control.ApplySettings(new RdpSessionRequest
            {
                PipeName = @"\\.\pipe\wsm-test",
                RemoteApp = true,
                RemoteAppProgram = RemoteAppProgram,
            });
            var display = new RecordingSessionDisplay();

            control.SetSurfaceSize(1300, 760);
            control.UpdateRemoteDesktopSize(display, connected: true);

            Assert.Empty(display.Requests);
        });
    }

    [Fact]
    public void Apply_settings_uses_the_platform_credential_policy()
    {
        WithHostedControl(control =>
        {
            control.ApplySettings(new RdpSessionRequest
            {
                PipeName = @"\\.\pipe\wsm-test",
                UserName = "WDAGUtilityAccount",
                Password = "test-password",
            });

            var settings = (IMsRdpClientNonScriptable7)control.Client.GetOcx()!;
            Assert.False(settings.AllowCredentialSaving);
            Assert.False(settings.AllowPromptingForCredentials);
            Assert.False(settings.PromptForCredentials);
            Assert.False(settings.PromptForCredsOnClient);
            Assert.False(settings.WarnAboutSendingCredentials);
            Assert.True(settings.MarkRdpSettingsSecure);
            Assert.NotEqual(IntPtr.Zero, settings.get_UIParentWindowHandle());
        });
    }

    [Fact]
    public void Apply_settings_asks_a_remote_app_session_for_the_rdpinit_session_shell()
    {
        WithHostedControl(control =>
        {
            control.ApplySettings(new RdpSessionRequest
            {
                PipeName = @"\\.\pipe\wsm-test",
                RemoteApp = true,
                RemoteAppProgram = RemoteAppProgram,
            });

            Assert.Equal(RemoteAppSessionShell, control.Client.SecuredSettings3.StartProgram);
        });
    }

    [Fact]
    public void Apply_settings_asks_a_remote_app_session_over_tcp_for_the_rdpinit_session_shell()
    {
        WithHostedControl(control =>
        {
            control.ApplySettings(new RdpSessionRequest
            {
                PipeName = @"\\.\pipe\wsm-test",
                ServerAddress = "192.0.2.10",
                ServerPort = 3389,
                RemoteApp = true,
                RemoteAppProgram = RemoteAppProgram,
            });

            Assert.Equal(RemoteAppSessionShell, control.Client.SecuredSettings3.StartProgram);
        });
    }

    [Fact]
    public void Apply_settings_switches_the_client_into_remote_program_mode()
    {
        WithHostedControl(control =>
        {
            control.ApplySettings(new RdpSessionRequest
            {
                PipeName = @"\\.\pipe\wsm-test",
                RemoteApp = true,
                RemoteAppProgram = RemoteAppProgram,
            });

            Assert.True(control.Client.RemoteProgram3.RemoteProgramMode);
        });
    }

    [Fact]
    public void Apply_settings_does_not_request_the_session_shell_for_a_full_desktop_session()
    {
        WithHostedControl(control =>
        {
            control.ApplySettings(new RdpSessionRequest
            {
                PipeName = @"\\.\pipe\wsm-test",
                RemoteApp = false,
            });

            Assert.True(string.IsNullOrEmpty(control.Client.SecuredSettings3.StartProgram));
        });
    }

    /// <summary>
    /// A control is reused for a second session (the connectors rebuild the
    /// request after a sandbox restart). The RemoteApp shell of the first
    /// session must not leak into the second one: a full desktop session that
    /// still asks the guest for <c>rdpinit.exe</c> runs the wrong session shell.
    /// </summary>
    [Fact]
    public void Apply_settings_clears_the_session_shell_of_a_previous_remote_app_session()
    {
        WithHostedControl(control =>
        {
            control.ApplySettings(new RdpSessionRequest
            {
                PipeName = @"\\.\pipe\wsm-test",
                RemoteApp = true,
                RemoteAppProgram = RemoteAppProgram,
            });

            Assert.Equal(RemoteAppSessionShell, control.Client.SecuredSettings3.StartProgram);

            control.ApplySettings(new RdpSessionRequest
            {
                PipeName = @"\\.\pipe\wsm-test",
                RemoteApp = false,
            });

            Assert.True(string.IsNullOrEmpty(control.Client.SecuredSettings3.StartProgram));
        });
    }

    /// <summary>
    /// The same reuse must not leave the client in RemoteApp mode either: a
    /// full desktop session that still runs in RAIL mode asks the guest for
    /// application windows it does not publish.
    /// </summary>
    [Fact]
    public void Apply_settings_clears_the_remote_program_mode_of_a_previous_remote_app_session()
    {
        WithHostedControl(control =>
        {
            control.ApplySettings(new RdpSessionRequest
            {
                PipeName = @"\\.\pipe\wsm-test",
                RemoteApp = true,
                RemoteAppProgram = RemoteAppProgram,
            });

            Assert.True(control.Client.RemoteProgram3.RemoteProgramMode);

            control.ApplySettings(new RdpSessionRequest
            {
                PipeName = @"\\.\pipe\wsm-test",
                RemoteApp = false,
            });

            Assert.False(control.Client.RemoteProgram3.RemoteProgramMode);
        });
    }

    /// <summary>
    /// The RAIL program is a write-only property of the COM control, so the
    /// write is observed through the sink the production code writes to.
    /// </summary>
    [Fact]
    public void Apply_settings_asks_the_guest_for_the_requested_remote_app_program()
    {
        WithHostedControl(control =>
        {
            var settings = new RecordingRemoteAppSettings();

            control.ApplySettings(
                new RdpSessionRequest
                {
                    PipeName = @"\\.\pipe\wsm-test",
                    RemoteApp = true,
                    RemoteAppProgram = RemoteAppProgram,
                },
                settings);

            Assert.True(settings.RemoteProgramMode);
            Assert.Equal(RemoteAppProgram, settings.RemoteApplicationProgram);
            Assert.Equal(RemoteAppSessionShell, settings.StartProgram);
        });
    }

    /// <summary>
    /// The session shell is required configuration: without it the guest runs a
    /// plain desktop session and the RAIL exec order has no server-side
    /// listener. A control that refuses it must abort the session, not degrade
    /// it into a desktop session — the same semantics the rail client has.
    /// </summary>
    [Fact]
    public void Apply_settings_fails_loudly_when_the_session_shell_cannot_be_written()
    {
        WithHostedControl(control =>
        {
            var settings = new RecordingRemoteAppSettings(failOn: "StartProgram");

            var failure = Assert.Throws<InvalidOperationException>(() => control.ApplySettings(
                new RdpSessionRequest
                {
                    PipeName = @"\\.\pipe\wsm-test",
                    RemoteApp = true,
                    RemoteAppProgram = RemoteAppProgram,
                },
                settings));

            Assert.Equal("StartProgram", failure.Message);
        });
    }

    /// <summary>
    /// A RemoteApp session must name the program to start: the WDAG guest
    /// publishes no application list.
    /// </summary>
    [Fact]
    public void Apply_settings_fails_loudly_when_the_request_names_no_remote_app_program()
    {
        WithHostedControl(control =>
        {
            var settings = new RecordingRemoteAppSettings();

            Assert.Throws<InvalidOperationException>(() => control.ApplySettings(
                new RdpSessionRequest
                {
                    PipeName = @"\\.\pipe\wsm-test",
                    RemoteApp = true,
                },
                settings));
        });
    }

    /// <summary>
    /// A sink that records what a session writes, and that can refuse a write
    /// the way the COM control does.
    /// </summary>
    private sealed class RecordingRemoteAppSettings : IRdpRemoteAppSettings
    {
        private readonly string? _failOn;

        public RecordingRemoteAppSettings(string? failOn = null)
        {
            _failOn = failOn;
        }

        public bool? RemoteProgramMode { get; private set; }

        public string? RemoteApplicationName { get; private set; }

        public string? RemoteApplicationProgram { get; private set; }

        public string? RemoteApplicationArgs { get; private set; }

        public string? StartProgram { get; private set; }

        bool IRdpRemoteAppSettings.RemoteProgramMode
        {
            set
            {
                Refuse("RemoteProgramMode");
                RemoteProgramMode = value;
            }
        }

        string IRdpRemoteAppSettings.RemoteApplicationName
        {
            set
            {
                Refuse("RemoteApplicationName");
                RemoteApplicationName = value;
            }
        }

        string IRdpRemoteAppSettings.RemoteApplicationProgram
        {
            set
            {
                Refuse("RemoteApplicationProgram");
                RemoteApplicationProgram = value;
            }
        }

        string IRdpRemoteAppSettings.RemoteApplicationArgs
        {
            set
            {
                Refuse("RemoteApplicationArgs");
                RemoteApplicationArgs = value;
            }
        }

        string IRdpRemoteAppSettings.StartProgram
        {
            set
            {
                Refuse("StartProgram");
                StartProgram = value;
            }
        }

        public void ServerStartProgram(string program, string arguments)
        {
        }

        private void Refuse(string setting)
        {
            if (string.Equals(_failOn, setting, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(setting);
            }
        }
    }

    /// <summary>
    /// Records the live display updates the control asks for, and can refuse one
    /// the way a container/framebuffer session does.
    /// </summary>
    private sealed class RecordingSessionDisplay : IRdpSessionDisplay
    {
        private readonly bool _fail;

        public RecordingSessionDisplay(bool fail = false) => _fail = fail;

        public List<RdpSessionDisplaySettings> Requests { get; } = [];

        public void UpdateDisplay(RdpSessionDisplaySettings settings)
        {
            Requests.Add(settings);

            if (_fail)
            {
                throw new InvalidOperationException("The session refused a live display update.");
            }
        }
    }

    /// <summary>
    /// Runs <paramref name="action"/> against a control hosted in a shown,
    /// offscreen window: the <c>mstscax</c> ActiveX is only really instantiated
    /// once the control is hosted and visible (that is when its handle, and with
    /// it the underlying OCX, is created).
    /// </summary>
    internal static void WithHostedControl(Action<RdpClientControl> action, Size? hostSize = null, bool owned = false) => RunSta(() =>
    {
        using var host = new Form
        {
            ShowInTaskbar = false,
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-32000, -32000),
            Size = hostSize ?? new Size(200, 150),
        };

        using var owner = new Form
        {
            ShowInTaskbar = false,
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-32000, -32000),
        };
        using var control = new RdpClientControl { Dock = DockStyle.Fill };
        host.Controls.Add(control);
        if (owned)
        {
            owner.Show();
            host.Show(owner);
        }
        else
        {
            host.Show();
        }
        System.Windows.Forms.Application.DoEvents();

        action(control);
    });

    /// <summary>Runs <paramref name="action"/> on a dedicated STA thread.</summary>
    private static void RunSta(Action action)
    {
        Exception? failure = null;

        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        if (!thread.Join(StaTimeout))
        {
            throw new TimeoutException(
                $"The STA thread that hosts the mstscax control did not finish within {StaTimeout}.");
        }

        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }
}
