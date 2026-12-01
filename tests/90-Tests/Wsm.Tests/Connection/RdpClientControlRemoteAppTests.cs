using System;
using System.Drawing;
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
