using System;
using System.Drawing;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows.Forms;
using AxMSTSCLib;
using Microsoft.Extensions.Logging.Abstractions;
using MSTSCLib;
using Wsm.Connection.RailClient;
using Wsm.Connection.RailClient.Internal;
using Wsm.Connection.RdpBase;
using Xunit;

namespace Wsm.Tests.Connection;

/// <summary>
/// Covers the RemoteApp (RAIL) bootstrap the WDAG-style client applies to the
/// <c>mstscax</c> control before it connects.
/// <para>
/// The RAIL program and its arguments are write-only properties of the COM
/// control, so they cannot be read back from it. The tests therefore observe
/// the writes through the same sink the production code writes to: a
/// recording sink proves <em>which</em> program and arguments the session
/// asks the guest for, and the real control proves the session shell and the
/// RAIL mode reached the COM object.
/// </para>
/// <para>
/// The RAIL contract is fixed: the session asks for the <c>rdpinit.exe</c>
/// session shell (the "alternate shell" of a published-application
/// <c>.rdp</c>) and the program that comes from the session request. The
/// former experiment switches (<c>WSM_RAIL_APP</c> / <c>WSM_RAIL_SHELL</c>)
/// are gone: no environment variable may change the RAIL configuration any
/// more.
/// </para>
/// </summary>
[Collection("mstscax ActiveX host")]
public sealed class RailClientFormRemoteAppTests
{
    /// <summary>
    /// The session shell a RemoteApp connection requests: the
    /// <c>alternate shell:s:rdpinit.exe</c> of a published-application
    /// <c>.rdp</c>, i.e. the guest's "RemoteApp Logon Application" that serves
    /// the RAIL channel and launches the requested program.
    /// </summary>
    private const string RemoteAppSessionShell = "rdpinit.exe";

    private const string Program = @"C:\Windows\System32\notepad.exe";
    private const string ProgramArguments = "--rail-session";

    /// <summary>
    /// How long the STA thread that hosts the ActiveX control may take. The
    /// thread is joined with a timeout so a control that blocks (or a message
    /// pump that never returns) fails the test instead of hanging the whole
    /// test run.
    /// </summary>
    private static readonly TimeSpan StaTimeout = TimeSpan.FromSeconds(60);

    [Fact]
    public void The_rail_session_asks_for_the_requested_program_and_the_rdpinit_session_shell()
    {
        WithoutEnvironment("WSM_RAIL_APP", () =>
        WithoutEnvironment("WSM_RAIL_SHELL", () =>
        {
            var request = Request();
            var settings = new RecordingRemoteAppSettings();

            RailClientForm.ApplyRemoteAppSettings(settings, request, NullLogger.Instance);

            Assert.True(settings.RemoteProgramMode);
            Assert.Equal(Program, settings.RemoteApplicationProgram);
            Assert.Equal(ProgramArguments, settings.RemoteApplicationArgs);
            Assert.Equal(RemoteAppSessionShell, settings.StartProgram);
            Assert.Equal(request.Program, settings.RemoteApplicationProgram);
            Assert.Equal(request.ProgramArguments, settings.RemoteApplicationArgs);
        }));
    }

    /// <summary>
    /// The experiment switches used to be able to change the RAIL
    /// configuration: <c>WSM_RAIL_APP</c> decided whether the program was
    /// requested at all and how, <c>WSM_RAIL_SHELL</c> decided which session
    /// shell the guest was asked for. They are gone, so every value — the
    /// documented ones and unknown ones alike — has to leave the RAIL
    /// configuration at the fixed contract.
    /// </summary>
    [Theory]
    [InlineData("none", "none")]
    [InlineData("start", "notepad.exe")]
    [InlineData("both", "")]
    [InlineData("connect", "explorer.exe")]
    [InlineData("unknown-app-mode", "unknown-session-shell")]
    public void The_experiment_environment_variables_do_not_change_the_rail_settings(string appMode, string shell)
    {
        WithEnvironment("WSM_RAIL_APP", appMode, () =>
        WithEnvironment("WSM_RAIL_SHELL", shell, () =>
        {
            var request = Request();
            var settings = new RecordingRemoteAppSettings();

            RailClientForm.ApplyRemoteAppSettings(settings, request, NullLogger.Instance);

            Assert.True(settings.RemoteProgramMode);
            Assert.Equal(Program, settings.RemoteApplicationProgram);
            Assert.Equal(ProgramArguments, settings.RemoteApplicationArgs);
            Assert.Equal(RemoteAppSessionShell, settings.StartProgram);
        }));
    }

    [Fact]
    public void The_rail_session_uses_the_platform_credential_policy()
    {
        WithHostedClient(client =>
        {
            var parentHandle = client.TopLevelControl!.Handle;
            RailClientForm.ApplyCredentialPolicy(client, parentHandle);

            var settings = (IMsRdpClientNonScriptable7)client.GetOcx()!;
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
    public void A_remote_top_level_window_dismisses_the_status_dialog_without_closing_the_window()
    {
        RunSta(() =>
        {
            using var client = new RailClientForm(Request(), null!, NullLogger.Instance);
            using var remoteWindow = new Form { Text = "Notepad", ShowInTaskbar = true };
            remoteWindow.Show();

            typeof(RailClientForm).GetField("_sessionConnected", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(client, true);
            typeof(RailClientForm).GetMethod("WatchForRemoteWindows", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(client, null);

            Assert.True((bool)typeof(RailClientForm)
                .GetField("_dialogDismissed", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(client)!);
            Assert.True(remoteWindow.Visible);
        });
    }

    /// <summary>
    /// The session shell and the RAIL mode are the two settings the COM
    /// control can be read back on; they have to reach the real control, so a
    /// session that asks for <c>rdpinit.exe</c> really asks the guest for it.
    /// </summary>
    [Fact]
    public void The_rail_session_writes_the_session_shell_and_the_rail_mode_into_the_control()
    {
        WithHostedClient(client =>
        {
            RailClientForm.ApplyRemoteAppSettings(client, Request(), NullLogger.Instance);

            Assert.True(client.RemoteProgram3.RemoteProgramMode);
            Assert.Equal(RemoteAppSessionShell, client.SecuredSettings3.StartProgram);
        });
    }

    /// <summary>
    /// The session shell is required configuration: without it the guest runs a
    /// plain desktop session and the RAIL exec order has no server-side
    /// listener. A control that refuses it must abort the session, not degrade
    /// it into a desktop session.
    /// </summary>
    [Fact]
    public void The_rail_session_fails_loudly_when_the_session_shell_cannot_be_written()
    {
        var request = Request();
        var settings = new RecordingRemoteAppSettings(failOn: "StartProgram");

        var failure = Assert.Throws<InvalidOperationException>(
            () => RailClientForm.ApplyRemoteAppSettings(settings, request, NullLogger.Instance));

        Assert.Equal("StartProgram", failure.Message);
    }

    /// <summary>
    /// The program is required configuration too: the WDAG guest publishes no
    /// application list, so a session that cannot name the program has nothing
    /// to start.
    /// </summary>
    [Fact]
    public void The_rail_session_fails_loudly_when_the_program_cannot_be_written()
    {
        var request = Request();
        var settings = new RecordingRemoteAppSettings(failOn: "RemoteApplicationProgram");

        var failure = Assert.Throws<InvalidOperationException>(
            () => RailClientForm.ApplyRemoteAppSettings(settings, request, NullLogger.Instance));

        Assert.Equal("RemoteApplicationProgram", failure.Message);
    }

    /// <summary>
    /// A request without a program cannot be turned into a RemoteApp session:
    /// the guest publishes no application list to choose from.
    /// </summary>
    [Fact]
    public void The_rail_session_fails_loudly_when_the_request_names_no_program()
    {
        var request = Request() with { Program = string.Empty };
        var settings = new RecordingRemoteAppSettings();

        Assert.Throws<InvalidOperationException>(
            () => RailClientForm.ApplyRemoteAppSettings(settings, request, NullLogger.Instance));
    }

    /// <summary>The session request the rail client is given.</summary>
    private static RailClientSessionRequest Request() => new()
    {
        SandboxId = Guid.NewGuid(),
        PipeName = @"\\.\pipe\wsm-test",
        Program = Program,
        ProgramArguments = ProgramArguments,
        ApplicationName = "Notepad",
    };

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
    private static void WithHostedClient(Action<AxMsRdpClient10NotSafeForScripting> action) => RunSta(() =>
    {
        using var host = new Form
        {
            ShowInTaskbar = false,
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-32000, -32000),
            Size = new Size(200, 150),
        };

        using var client = new AxMsRdpClient10NotSafeForScripting { Dock = DockStyle.Fill };
        host.Controls.Add(client);
        host.Show();
        System.Windows.Forms.Application.DoEvents();

        action(client);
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

    /// <summary>
    /// Runs <paramref name="body"/> with the environment variable set,
    /// restoring the previous value afterwards.
    /// </summary>
    private static void WithEnvironment(string name, string? value, Action body)
    {
        var original = Environment.GetEnvironmentVariable(name);
        try
        {
            Environment.SetEnvironmentVariable(name, value);
            body();
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, original);
        }
    }

    /// <summary>
    /// Runs <paramref name="body"/> with the environment variable unset,
    /// restoring the previous value afterwards.
    /// </summary>
    private static void WithoutEnvironment(string name, Action body)
    {
        var original = Environment.GetEnvironmentVariable(name);
        try
        {
            Environment.SetEnvironmentVariable(name, null);
            body();
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, original);
        }
    }
}
