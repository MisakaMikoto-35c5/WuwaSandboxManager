using Microsoft.Extensions.Logging.Abstractions;
using Wsm.Domain.Exceptions;
using Wsm.Domain.ValueObjects;
using Wsm.Engine.Hcs;
using Wsm.Engines.Abstractions;
using Wsm.Hcs.Checkpoint;
using Wsm.Hcs.Interop;
using Wsm.Hcs.Json.Sandbox;
using Wsm.Hcs.Layout;
using Wsm.Hcs.Network;
using Wsm.Hcs.Storage;
using Wsm.Host.Elevation;
using Xunit;

namespace Wsm.Tests.Hcs;

/// <summary>
/// Unit tests for <see cref="HcsSandboxEngine"/>'s container lifecycle and
/// runtime reporting (M1, N8), using fakes for the native HCS and CMS
/// surfaces.
/// <para>
/// A new instance is created through the Container Management Service
/// (<see cref="ICmsClient"/>): the engine never creates or starts a compute
/// system itself, because a directly started guest resets during
/// specialization on this platform. The container session owns the compute
/// system for the instance's whole lifetime and is released on stop.
/// </para>
/// </summary>
public sealed class HcsSandboxEngineTests
{
    [Fact]
    public async Task Start_creates_the_container_through_cms_and_never_creates_a_compute_system()
    {
        var hcs = new FakeHcsClient();
        var cms = new FakeCmsClient(hcs);
        var engine = CreateEngine(hcs, cms, out _);

        var id = SandboxInstanceId.New();
        await engine.StartAsync(Request(id));

        // The container is created and started through CMS. The engine must not
        // create or start a compute system itself: a directly started guest
        // resets during specialization on this platform, so there is no cold
        // start to fall back to.
        Assert.Single(cms.Started);
        Assert.Equal(id.ToString(), cms.Started[0].ContainerId);
        Assert.Empty(hcs.Created);
        Assert.Empty(hcs.Started);
        Assert.Empty(hcs.Opened);
    }

    [Fact]
    public async Task Start_holds_the_container_session_until_stop()
    {
        var hcs = new FakeHcsClient();
        var cms = new FakeCmsClient(hcs);
        var engine = CreateEngine(hcs, cms, out _);

        var id = SandboxInstanceId.New();
        await engine.StartAsync(Request(id));

        // The container handle owns the compute system the platform created for
        // it, so it must still be open once Start returns.
        var session = cms.LastSession;
        Assert.NotNull(session);
        Assert.False(session!.Disposed);

        await engine.StopAsync(id);

        // Releasing the container handle is what stops the sandbox; it happens
        // on stop, not before.
        Assert.True(session.Disposed);
    }

    [Fact]
    public async Task Stop_releases_the_container_and_waits_for_the_compute_system_to_go_away()
    {
        var hcs = new FakeHcsClient();
        var cms = new FakeCmsClient(hcs);
        var engine = CreateEngine(hcs, cms, out _);

        var id = SandboxInstanceId.New();
        await engine.StartAsync(Request(id));

        await engine.StopAsync(id);

        // Releasing the container is the stop: the platform tears the container
        // (and its compute system) down itself, so the engine does not
        // terminate the system behind the platform's back.
        Assert.True(cms.LastSession!.Disposed);
        Assert.Empty(hcs.Terminated);
    }

    [Fact]
    public async Task Stop_terminates_a_container_that_survives_the_release()
    {
        var hcs = new FakeHcsClient { ContainerReleaseKeepsSystem = true };
        var cms = new FakeCmsClient(hcs);
        var engine = CreateEngine(hcs, cms, out _);
        engine.StoppedPollTimeout = TimeSpan.FromMilliseconds(100);
        engine.StoppedPollInterval = TimeSpan.FromMilliseconds(20);
        engine.TerminatedPollTimeout = TimeSpan.FromMilliseconds(100);

        var id = SandboxInstanceId.New();
        await engine.StartAsync(Request(id));

        await engine.StopAsync(id);

        // A container that outlives the release is escalated to an explicit
        // terminate, so a live VM is never reported as stopped.
        Assert.True(cms.LastSession!.Disposed);
        Assert.Contains(id.ToString(), hcs.Terminated);
    }

    [Fact]
    public async Task Start_provisions_the_guest_account_on_the_cms_container()
    {
        var hcs = new FakeHcsClient();
        var cms = new FakeCmsClient(hcs);
        var engine = CreateEngine(hcs, cms, out _);

        var id = SandboxInstanceId.New();
        var runtime = await engine.StartAsync(Request(id));

        // The container id is the id of the compute system the platform created
        // for it, so the guest set-up runs through the same guest-exec path as
        // before and the credential still travels with the runtime.
        Assert.Equal("WDAGUtilityAccount", runtime.UserName);
        Assert.False(string.IsNullOrEmpty(runtime.Password));
        Assert.Contains(hcs.Processes, command => command.StartsWith("net user WDAGUtilityAccount "));
        Assert.Contains(hcs.Processes, command => command == "net user WDAGUtilityAccount /active:yes");
        Assert.Contains(hcs.Processes, command => command.Contains("wcsetupagent.exe AddUserToAdminGroup"));
    }

    [Fact]
    public async Task Start_passes_the_recipe_memory_and_networking_to_cms()
    {
        var hcs = new FakeHcsClient();
        var cms = new FakeCmsClient(hcs);
        var engine = CreateEngine(hcs, cms, out _);

        var id = SandboxInstanceId.New();
        var request = Request(id) with
        {
            Recipe = SandboxRecipe.Default with
            {
                Memory = new SandboxMemoryConfiguration(2048),
                Networking = NetworkingMode.Disabled,
            },
        };

        await engine.StartAsync(request);

        Assert.Equal(2048u, cms.Started[0].MemoryMb);
        Assert.False(cms.Started[0].NetworkingEnabled);
        Assert.True(cms.Timeouts[0] > TimeSpan.Zero);
    }

    [Fact]
    public async Task Start_does_not_fall_back_to_a_direct_cold_start_when_cms_fails()
    {
        var hcs = new FakeHcsClient();
        var cms = new FakeCmsClient(hcs)
        {
            StartThrows = new SandboxBackendException(
                "CMS 'CmsStartActivityAsync' failed with HRESULT 0x80370106.",
                unchecked((int)0x80370106)),
        };
        var engine = CreateEngine(hcs, cms, out _);

        var id = SandboxInstanceId.New();

        var ex = await Assert.ThrowsAsync<SandboxBackendException>(() => engine.StartAsync(Request(id)));

        // The CMS failure is reported as it is, with its HRESULT intact.
        Assert.Equal(unchecked((int)0x80370106), ex.HResult);
        Assert.Contains("CMS", ex.Message);

        // There is no fallback to a direct HCS cold start: the guest resets
        // during specialization that way.
        Assert.Empty(hcs.Created);
        Assert.Empty(hcs.Started);
        Assert.Empty(hcs.Opened);
    }

    [Fact]
    public async Task Start_adopts_a_running_compute_system_without_creating_a_container()
    {
        var hcs = new FakeHcsClient();
        var cms = new FakeCmsClient(hcs);
        var engine = CreateEngine(hcs, cms, out _);

        var id = SandboxInstanceId.New();
        hcs.MarkExisting(id.ToString());

        var runtime = await engine.StartAsync(Request(id));

        // A system that is already running (typically a container another
        // process owns) is adopted through HCS, not started again.
        Assert.Empty(cms.Started);
        Assert.Contains(id.ToString(), hcs.Opened);
        Assert.Equal("WDAGUtilityAccount", runtime.UserName);
        Assert.False(string.IsNullOrEmpty(runtime.Password));
        Assert.Contains(hcs.Processes, command => command.StartsWith("net user WDAGUtilityAccount "));

        await engine.StopAsync(id);
        Assert.True(hcs.LastHandle!.Disposed);
        Assert.Contains(id.ToString(), hcs.ShutdownRequested);
        Assert.DoesNotContain(id.ToString(), hcs.Terminated);
    }

    [Fact]
    public async Task Start_prepares_the_user_data_storage_without_attaching_it_to_the_container()
    {
        var hcs = new FakeHcsClient();
        var cms = new FakeCmsClient(hcs);
        var engine = CreateEngine(hcs, cms, out _);

        var id = SandboxInstanceId.New();
        await engine.StartAsync(Request(id));

        var storage = Path.Combine(Path.GetTempPath(), "wsm-test-" + id);

        // The data preparation still happens (the storage directory is created
        // and is cleaned up on delete), but a CMS container runs the platform's
        // own storage: the files are not attached to the guest, so nothing is
        // granted to the compute system for them.
        Assert.True(File.Exists(Path.Combine(storage, "sandbox.vhdx")));
        Assert.Empty(hcs.Granted);
    }

    [Fact]
    public void Capabilities_do_not_claim_what_a_cms_container_cannot_deliver()
    {
        var engine = CreateEngine(new FakeHcsClient(), new FakeCmsClient(), out _);

        var capabilities = engine.Capabilities;

        // The container's guest OS, its storage and its CPU count come from the
        // platform's runtime template, and checkpoints are not implemented for
        // it — claiming otherwise would be a silent lie.
        Assert.False(capabilities.SupportsCustomStorageLocation);
        Assert.False(capabilities.SupportsCustomBaseImage);
        Assert.False(capabilities.SupportsCpuConfiguration);
        Assert.False(capabilities.SupportsCheckpoints);

        // Guest process execution and enumeration do work on the container.
        Assert.True(capabilities.SupportsProcessExecution);
        Assert.True(capabilities.SupportsEnumeration);
        Assert.True(capabilities.SupportsMultipleInstances);
    }

    [Fact]
    public async Task Checkpoints_are_refused_for_a_cms_managed_container()
    {
        var engine = CreateEngine(new FakeHcsClient(), new FakeCmsClient(), out _);

        var id = SandboxInstanceId.New();
        var checkpoint = new SandboxCheckpoint(
            Guid.NewGuid(), "snapshot", SandboxCheckpointType.FullState, "state.vmrs", DateTimeOffset.UtcNow);

        // Saving would capture a container the engine cannot restore, and
        // restoring one would need a direct HCS start, which resets the guest.
        await Assert.ThrowsAsync<SandboxNotSupportedException>(
            () => engine.SaveCheckpointAsync(id, "snapshot", SandboxCheckpointType.FullState));
        await Assert.ThrowsAsync<SandboxNotSupportedException>(
            () => engine.RestoreCheckpointAsync(id, checkpoint));
        Assert.Empty(await engine.ListCheckpointsAsync(id));
    }

    [Fact]
    public async Task Stop_escalates_to_terminate_when_the_shutdown_stalls()
    {
        var hcs = new FakeHcsClient { ShutdownStopsSystem = false };
        var engine = CreateEngine(hcs, out _);
        engine.ShutdownWaitTimeout = TimeSpan.FromMilliseconds(50);
        engine.StoppedPollTimeout = TimeSpan.FromMilliseconds(300);
        engine.StoppedPollInterval = TimeSpan.FromMilliseconds(20);
        engine.TerminatedPollTimeout = TimeSpan.FromMilliseconds(300);

        // A system this engine did not create (no live handle) still goes
        // through the deterministic sequence: shutdown, bounded wait, then
        // terminate.
        var id = SandboxInstanceId.New();
        await engine.StopAsync(id);

        Assert.Contains(id.ToString(), hcs.ShutdownRequested);
        Assert.Contains(id.ToString(), hcs.Terminated);
    }

    [Fact]
    public async Task Stop_tolerates_the_system_vanishing_before_terminate()
    {
        var hcs = new FakeHcsClient { ShutdownStopsSystem = false, TerminateThrowsNotFound = true };
        var engine = CreateEngine(hcs, out _);
        engine.ShutdownWaitTimeout = TimeSpan.FromMilliseconds(50);
        engine.StoppedPollTimeout = TimeSpan.FromMilliseconds(300);
        engine.StoppedPollInterval = TimeSpan.FromMilliseconds(20);

        // The system disappears between the stalled shutdown poll and the
        // terminate escalation; stop must treat that as success, not surface
        // the open-handle failure.
        var id = SandboxInstanceId.New();
        await engine.StopAsync(id);

        Assert.Contains(id.ToString(), hcs.ShutdownRequested);
    }

    [Fact]
    public async Task GetRuntime_reports_the_started_connection_settings()
    {
        var hcs = new FakeHcsClient();
        var engine = CreateEngine(hcs, out _);

        var id = SandboxInstanceId.New();
        await engine.StartAsync(Request(id, rail: true, fullScreen: true));

        var runtime = await engine.GetRuntimeAsync(id);

        Assert.NotNull(runtime);
        Assert.True(runtime!.RailMode);
        Assert.True(runtime.FullScreen);
        Assert.Equal(id, runtime.SandboxId);
    }

    [Fact]
    public async Task Start_creates_no_hns_endpoint_for_a_cms_container()
    {
        var hcs = new FakeHcsClient();
        var engine = CreateEngine(hcs, out _, out var network);

        var id = SandboxInstanceId.New();
        await engine.StartAsync(Request(id));

        // The container's NIC comes from the platform's runtime template, so the
        // engine does not create an endpoint of its own: one that is not
        // attached to the guest would only misreport the guest's address.
        Assert.Empty(network.CreatedEndpointNames);

        await engine.StopAsync(id);

        // Nothing was created; the stop still removes the deterministic name an
        // older version of the engine may have left behind.
        Assert.Contains($"wsm-{id.Value:N}", network.DeletedEndpointNames);
        Assert.Empty(network.CreatedEndpointNames);
    }

    [Fact]
    public async Task Start_without_networking_attaches_no_endpoint()
    {
        var hcs = new FakeHcsClient();
        var engine = CreateEngine(hcs, out _, out var network);

        var id = SandboxInstanceId.New();
        var request = Request(id) with
        {
            Recipe = SandboxRecipe.Default with { Networking = NetworkingMode.Disabled },
        };

        await engine.StartAsync(request);

        Assert.Empty(network.CreatedEndpointNames);
    }

    [Fact]
    public async Task Start_with_pipe_transport_makes_no_guest_tcp_changes()
    {
        var hcs = new FakeHcsClient();
        var engine = CreateEngine(hcs, out _, out var network);

        var id = SandboxInstanceId.New();
        var runtime = await engine.StartAsync(Request(id));

        // The named pipe is the default transport: the guest's RDP stack is
        // left untouched (no container-mode flip, no RDP-Tcp rewrites, no
        // firewall rule, no TermService restart — not even an ipconfig probe)
        // and the runtime reports the pipe. (The account provisioning always
        // writes one marker value under Terminal Server; that is not the TCP
        // enablement.)
        Assert.Equal(RdpTransportKind.NamedPipe, runtime.Transport);
        Assert.Equal(string.Empty, runtime.IpAddress);
        Assert.DoesNotContain(hcs.Processes, command => command.Contains("ipconfig"));
        // No TCP enablement writes (a read-only ContainerMode *query* — the
        // stale-leftover detection — is expected and allowed).
        Assert.DoesNotContain(hcs.Processes,
            command => command.Contains("reg add") && command.Contains("ContainerMode"));
        Assert.DoesNotContain(hcs.Processes, command => command.Contains(@"WinStations\RDP-Tcp"));
        Assert.DoesNotContain(hcs.Processes, command => command.Contains("netsh advfirewall"));
        Assert.DoesNotContain(hcs.Processes, command => command.Contains("termservice"));

        // The container still has the NIC of the platform's runtime template;
        // guest networking is governed by the recipe's Networking setting, not
        // by the RDP transport.
        Assert.Empty(network.CreatedEndpointNames);
    }

    [Fact]
    public async Task Start_with_pipe_transport_reverts_a_stale_guest_tcp_configuration()
    {
        var hcs = new FakeHcsClient
        {
            // A guest that once ran TCP: ContainerMode=0 persists on the
            // user-data disk, and it stalls any named-pipe session at Conn
            // (the pipe listener and the full RDP stack coexist).
            StandardOutputFor = command => command.Contains("reg query") && command.Contains("ContainerMode")
                ? "    ContainerMode    REG_DWORD    0x0\r\n"
                : null,
        };
        var engine = CreateEngine(hcs, out _);

        var id = SandboxInstanceId.New();
        var runtime = await engine.StartAsync(Request(id));

        // The leftover is reverted: back to container mode, the firewall rule
        // dropped, and TermService restarted so the flip takes effect.
        Assert.Equal(RdpTransportKind.NamedPipe, runtime.Transport);
        Assert.Contains(hcs.Processes, command =>
            command.Contains("reg add") && command.Contains("ContainerMode") && command.Contains("/d 1"));
        Assert.Contains(hcs.Processes, command => command.Contains("firewall delete rule name=WsmRdp3389"));
        Assert.Contains(hcs.Processes, command => command.Contains("net stop termservice"));
        Assert.Contains(hcs.Processes, command => command.Contains("net start termservice"));

        // The TCP enablement (ContainerMode=0) never runs in pipe mode.
        Assert.DoesNotContain(hcs.Processes, command =>
            command.Contains("reg add") && command.Contains("ContainerMode") && command.Contains("/d 0"));
    }

    [Fact]
    public async Task Start_with_pipe_transport_cleans_up_when_the_stale_revert_throws()
    {
        var hcs = new FakeHcsClient
        {
            StandardOutputFor = command => command.Contains("reg query") && command.Contains("ContainerMode")
                ? "    ContainerMode    REG_DWORD    0x0\r\n"
                : null,
            // The guest dies mid-revert: the failure must run the same cleanup
            // as the TCP branch (stop, container release, endpoint) before
            // escaping.
            FailRunProcessFor = command => command.Contains("net stop termservice"),
        };
        var cms = new FakeCmsClient(hcs);
        var engine = CreateEngine(hcs, cms, out _, out var network);

        var id = SandboxInstanceId.New();

        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.StartAsync(Request(id)));

        // The container handle is released — that is what stops the container —
        // and the deterministic endpoint name an older version may have left
        // behind is removed as well.
        Assert.NotNull(cms.LastSession);
        Assert.True(cms.LastSession!.Disposed);
        Assert.Contains($"wsm-{id.Value:N}", network.DeletedEndpointNames);
    }

    [Fact]
    public async Task Start_with_tcp_transport_fails_when_the_guest_listener_never_comes_up()
    {
        var hcs = new FakeHcsClient();
        var cms = new FakeCmsClient(hcs);
        var engine = CreateEngine(hcs, cms, out _, out var network);

        var id = SandboxInstanceId.New();

        // TCP was explicitly requested but the fake guest never gets an IP
        // (no ipconfig answer): the start must fail loudly instead of silently
        // falling back to the pipe the user did not ask for.
        await Assert.ThrowsAsync<SandboxBackendException>(
            () => engine.StartAsync(Request(id, transport: RdpTransportKind.Tcp)));

        // The container booted before TCP failed: cleanup releases the container
        // (which is what stops it) and leaves no live VM behind.
        Assert.NotNull(cms.LastSession);
        Assert.True(cms.LastSession!.Disposed);
        Assert.Contains($"wsm-{id.Value:N}", network.DeletedEndpointNames);
    }

    [Fact]
    public async Task Start_with_tcp_transport_cleans_up_when_guest_setup_throws()
    {
        var hcs = new FakeHcsClient
        {
            // Reach the registry-rewrite stage: DHCP answered…
            StandardOutputFor = command => command.Contains("ipconfig")
                ? "   IPv4 Address. . . . . . . . . . . . : 172.21.95.199\r\n"
                : null,
            // …then the guest died mid-setup.
            FailRunProcessFor = command => command.Contains("ContainerMode"),
        };
        var cms = new FakeCmsClient(hcs);
        var engine = CreateEngine(hcs, cms, out _, out var network);

        var id = SandboxInstanceId.New();

        // An exception out of the TCP setup (not a null return) must still run
        // the full cleanup before the error escapes.
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => engine.StartAsync(Request(id, transport: RdpTransportKind.Tcp)));

        Assert.NotNull(cms.LastSession);
        Assert.True(cms.LastSession!.Disposed);
        Assert.Contains($"wsm-{id.Value:N}", network.DeletedEndpointNames);
    }

    [Fact]
    public async Task Start_with_tcp_transport_and_networking_disabled_fails_fast()
    {
        var hcs = new FakeHcsClient();
        var cms = new FakeCmsClient(hcs);
        var engine = CreateEngine(hcs, cms, out _, out var network);

        var id = SandboxInstanceId.New();
        var request = Request(id) with
        {
            Recipe = SandboxRecipe.Default with
            {
                Networking = NetworkingMode.Disabled,
                Transport = RdpTransportKind.Tcp,
            },
        };

        // Contradictory configuration is rejected before anything is created.
        await Assert.ThrowsAsync<SandboxValidationException>(() => engine.StartAsync(request));

        Assert.Empty(network.CreatedEndpointNames);
        Assert.Empty(hcs.Started);
        Assert.Empty(cms.Started);
    }

    [Fact]
    public async Task Adopted_system_with_tcp_transport_fails_when_no_listener()
    {
        var hcs = new FakeHcsClient();
        var cms = new FakeCmsClient(hcs);
        var engine = CreateEngine(hcs, cms, out _);

        var id = SandboxInstanceId.New();
        hcs.MarkExisting(id.ToString());

        // The running system was started without TCP (e.g. by another process
        // in pipe mode): adopting it cannot satisfy the requested transport.
        await Assert.ThrowsAsync<SandboxBackendException>(
            () => engine.StartAsync(Request(id, transport: RdpTransportKind.Tcp)));

        Assert.NotNull(hcs.LastHandle);
        Assert.True(hcs.LastHandle!.Disposed);
        Assert.Empty(cms.Started);
    }

    [Fact]
    public async Task Stop_throws_when_the_system_survives_terminate()
    {
        var hcs = new FakeHcsClient
        {
            ContainerReleaseKeepsSystem = true,
            TerminateStopsSystem = false,
        };
        var engine = CreateEngine(hcs, out _, out var network);
        engine.StoppedPollTimeout = TimeSpan.FromMilliseconds(100);
        engine.StoppedPollInterval = TimeSpan.FromMilliseconds(20);
        engine.TerminatedPollTimeout = TimeSpan.FromMilliseconds(100);

        var id = SandboxInstanceId.New();
        await engine.StartAsync(Request(id));

        // A VM that survives every escalation must NOT be reported as stopped:
        // the throw keeps the manager from marking (and persisting) a live VM
        // as stopped, which hid Stop/Disconnect in the UI.
        await Assert.ThrowsAsync<SandboxBackendException>(() => engine.StopAsync(id));

        Assert.Contains(id.ToString(), hcs.Terminated);

        // The engine owns no endpoint for the container, so there is none to
        // detach from the still-running VM: the stop failed before the cleanup.
        Assert.Empty(network.DeletedEndpointNames);
    }

    [Fact]
    public async Task GetRuntime_returns_null_for_a_stopped_system()
    {
        var hcs = new FakeHcsClient { ExistingState = "Stopped" };
        var engine = CreateEngine(hcs, out _, out _);
        var id = SandboxInstanceId.New();
        hcs.MarkExisting(id.ToString());

        var runtime = await engine.GetRuntimeAsync(id);

        Assert.Null(runtime);
    }

    [Fact]
    public async Task GetRuntime_for_named_pipe_does_not_probe_hns_or_the_guest()
    {
        var hcs = new FakeHcsClient
        {
            StandardOutputFor = command => command.Contains("ipconfig")
                ? "   IPv4 Address. . . . . . . . . . . . : 172.21.95.238\r\n"
                : string.Empty,
        };
        var engine = CreateEngine(hcs, out _, out var network);
        var id = SandboxInstanceId.New();
        hcs.MarkExisting(id.ToString());

        var runtime = await ((ISandboxEngine)engine).GetRuntimeAsync(id, RdpTransportKind.NamedPipe);

        Assert.NotNull(runtime);
        Assert.Equal(RdpTransportKind.NamedPipe, runtime!.Transport);
        Assert.Empty(network.EndpointQueries);
        Assert.Empty(hcs.Processes);
    }

    [Fact]
    public async Task GetRuntime_probes_tcp_with_the_endpoint_pinned_guest_ip()
    {
        // Process 1 adopts the running system; process 2 (a fresh engine over
        // the same fakes) probes it. The guest has two NICs and ipconfig order
        // varies between processes, so the probe must pin the answer to the
        // HNS endpoint's MAC instead of taking the first non-APIPA address.
        var hcs = new FakeHcsClient
        {
            StandardOutputFor = command => command.Contains("ipconfig")
                ? "\r\nEthernet adapter Ethernet0:\r\n\r\n" +
                  "   Physical Address. . . . . . . . . . . : 00-15-5D-99-99-99\r\n" +
                  "   IPv4 Address. . . . . . . . . . . . : 172.21.93.72\r\n" +
                  "\r\nEthernet adapter Ethernet1:\r\n\r\n" +
                  "   Physical Address. . . . . . . . . . . : 00-15-5D-01-02-03\r\n" +
                  "   IPv4 Address. . . . . . . . . . . . : 172.21.95.238\r\n"
                : command.Contains("netstat")
                    ? "  TCP    0.0.0.0:3389           0.0.0.0:0              LISTENING       1234\r\n"
                    : null,
        };

        var engine1 = CreateEngine(hcs, out _, out _);
        var id = SandboxInstanceId.New();
        await engine1.StartAsync(Request(id));

        var engine2 = CreateEngine(hcs, out _, out var network2);
        network2.EndpointToReturn = new HnsEndpoint(
            "endpoint-test", $"wsm-{id.Value:N}", "00-15-5D-01-02-03", IpAddress: null);

        var runtime = await engine2.GetRuntimeAsync(id);

        Assert.NotNull(runtime);
        Assert.Equal(RdpTransportKind.Tcp, runtime!.Transport);
        Assert.Equal("172.21.95.238", runtime.IpAddress);
    }

    [Fact]
    public async Task GetRuntime_falls_back_to_the_first_guest_ip_without_an_endpoint()
    {
        var hcs = new FakeHcsClient
        {
            StandardOutputFor = command => command.Contains("ipconfig")
                ? "   IPv4 Address. . . . . . . . . . . . : 172.21.95.238\r\n"
                : command.Contains("netstat")
                    ? "  TCP    0.0.0.0:3389           0.0.0.0:0              LISTENING       1234\r\n"
                    : null,
        };

        var engine1 = CreateEngine(hcs, out _, out _);
        var id = SandboxInstanceId.New();
        await engine1.StartAsync(Request(id));

        var engine2 = CreateEngine(hcs, out _, out _);

        var runtime = await engine2.GetRuntimeAsync(id);

        Assert.NotNull(runtime);
        Assert.Equal(RdpTransportKind.Tcp, runtime!.Transport);
        Assert.Equal("172.21.95.238", runtime.IpAddress);
    }

    [Fact]
    public async Task DeleteData_removes_storage_and_snapshot_directories()
    {
        var engine = CreateEngine(new FakeHcsClient(), out _);
        var id = SandboxInstanceId.New();
        var key = id.ToString();

        var storage = Path.Combine(Path.GetTempPath(), "wsm-test-" + key);
        var snapshots = Path.Combine(Path.GetTempPath(), key);
        Directory.CreateDirectory(storage);
        Directory.CreateDirectory(snapshots);
        await File.WriteAllTextAsync(Path.Combine(storage, "sandbox.vhdx"), "data");

        await engine.DeleteDataAsync(id);

        Assert.False(Directory.Exists(storage));
        Assert.False(Directory.Exists(snapshots));
    }

    [Fact]
    public async Task DeleteData_is_best_effort_when_nothing_exists()
    {
        var engine = CreateEngine(new FakeHcsClient(), out _);

        // Must not throw when the instance never wrote anything.
        await engine.DeleteDataAsync(SandboxInstanceId.New());
    }

    [Fact]
    public async Task DeleteData_retries_and_throws_when_the_storage_stays_locked()
    {
        var engine = CreateEngine(new FakeHcsClient(), out _);
        engine.DeleteMaxAttempts = 3;
        engine.DeleteRetryDelay = TimeSpan.FromMilliseconds(10);

        var id = SandboxInstanceId.New();
        var storage = Path.Combine(Path.GetTempPath(), "wsm-test-" + id);
        Directory.CreateDirectory(storage);
        var lockedFile = Path.Combine(storage, "sandbox.vhdx");
        await File.WriteAllTextAsync(lockedFile, "data");

        // An open handle with no sharing makes Directory.Delete fail the way a
        // lingering vmwp lock does; the failure must surface after the retries
        // instead of being swallowed.
        using (new FileStream(lockedFile, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await Assert.ThrowsAsync<SandboxBackendException>(() => engine.DeleteDataAsync(id));
        }

        Assert.True(Directory.Exists(storage));

        // Once the lock is gone the delete succeeds.
        await engine.DeleteDataAsync(id);
        Assert.False(Directory.Exists(storage));
    }

    private static HcsSandboxEngine CreateEngine(FakeHcsClient hcs, out FakeCheckpoints checkpoints)
        => CreateEngine(hcs, out checkpoints, out _);

    private static HcsSandboxEngine CreateEngine(
        FakeHcsClient hcs,
        out FakeCheckpoints checkpoints,
        out FakeHnsNetworkService network)
        => CreateEngine(hcs, new FakeCmsClient(hcs), out checkpoints, out network);

    private static HcsSandboxEngine CreateEngine(
        FakeHcsClient hcs,
        FakeCmsClient cms,
        out FakeCheckpoints checkpoints)
        => CreateEngine(hcs, cms, out checkpoints, out _);

    private static HcsSandboxEngine CreateEngine(
        FakeHcsClient hcs,
        FakeCmsClient cms,
        out FakeCheckpoints checkpoints,
        out FakeHnsNetworkService network)
    {
        checkpoints = new FakeCheckpoints();
        network = new FakeHnsNetworkService();
        var engine = new HcsSandboxEngine(
            hcs,
            cms,
            new FakeLayout(),
            new FakeStorage(),
            checkpoints,
            network,
            new FakeElevation(),
            NullLogger<HcsSandboxEngine>.Instance);

        // The fake guest never answers ipconfig; without this every Start
        // would burn the production DHCP budget (30s) before falling back to
        // the named pipe. The TermService settle delays are zeroed too so the
        // stale-TCP revert does not stall the suite.
        engine.DhcpWaitTimeout = TimeSpan.Zero;
        engine.ProbeDhcpWaitTimeout = TimeSpan.Zero;
        engine.TermServiceStopSettle = TimeSpan.Zero;
        engine.TermServiceStartSettle = TimeSpan.Zero;
        return engine;
    }

    private static SandboxStartRequest Request(
        SandboxInstanceId id,
        bool rail = false,
        bool fullScreen = false,
        RdpTransportKind transport = RdpTransportKind.NamedPipe)
        => new()
        {
            Id = id,
            Recipe = SandboxRecipe.Default with { RailMode = rail, FullScreen = fullScreen, Transport = transport },
        };

    private sealed class TrackingHandle : IDisposable
    {
        public bool Disposed { get; private set; }

        public void Dispose() => Disposed = true;
    }

    /// <summary>
    /// A CMS client that hands out a fake container session and records what
    /// the engine asked for. The session models the platform's contract: the
    /// container handle owns the compute system, so releasing it takes the
    /// system with it.
    /// </summary>
    private sealed class FakeCmsClient : ICmsClient
    {
        private readonly FakeHcsClient? _hcs;

        public FakeCmsClient(FakeHcsClient? hcs = null) => _hcs = hcs;

        /// <summary>The options every started container was created with.</summary>
        public List<CmsStartOptions> Started { get; } = new();

        /// <summary>The start timeout the engine asked for.</summary>
        public List<TimeSpan> Timeouts { get; } = new();

        /// <summary>When set, <see cref="Start"/> throws it.</summary>
        public Exception? StartThrows { get; set; }

        /// <summary>The session handed out by the last successful start.</summary>
        public FakeCmsContainerSession? LastSession { get; private set; }

        public ICmsContainerSession Start(
            CmsStartOptions options,
            TimeSpan timeout,
            CancellationToken cancellationToken = default)
        {
            Started.Add(options);
            Timeouts.Add(timeout);

            if (StartThrows is not null)
            {
                throw StartThrows;
            }

            LastSession = new FakeCmsContainerSession(options.ContainerId, _hcs);

            // The platform creates the compute system under the container id, so
            // the system is visible to HCS (and to other processes) from now on.
            _hcs?.MarkExisting(options.ContainerId);

            return LastSession;
        }
    }

    private sealed class FakeCmsContainerSession : ICmsContainerSession
    {
        private readonly FakeHcsClient? _hcs;
        private bool _disposed;

        public FakeCmsContainerSession(string containerId, FakeHcsClient? hcs)
        {
            ContainerId = containerId;
            _hcs = hcs;
        }

        public string ContainerId { get; }

        public bool Disposed { get; private set; }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Disposed = true;

            // Releasing the container handle is what stops the compute system
            // the platform created for it.
            _hcs?.ReleaseContainer(ContainerId);
        }
    }

    private sealed class FakeHcsClient : IHcsClient
    {
        public List<string> Started { get; } = new();

        /// <summary>Compute systems created through <see cref="Create"/>.</summary>
        public List<string> Created { get; } = new();

        public List<string> Terminated { get; } = new();

        /// <summary>Shutdown calls, in order. Also drives <see cref="Get"/>.</summary>
        public List<string> ShutdownRequested { get; } = new();

        /// <summary>
        /// When false, a shutdown does not make the system disappear, so the
        /// engine's poll times out and escalates to terminate.
        /// </summary>
        public bool ShutdownStopsSystem { get; set; } = true;

        /// <summary>
        /// When false, even a terminate does not make the system disappear:
        /// the VM survives every escalation and Stop must fail loudly.
        /// </summary>
        public bool TerminateStopsSystem { get; set; } = true;

        /// <summary>
        /// When true, releasing the CMS container does not take the compute
        /// system with it (the platform would normally delete it).
        /// </summary>
        public bool ContainerReleaseKeepsSystem { get; set; }

        public List<string> Granted { get; } = new();

        /// <summary>When set, a grant whose path matches throws.</summary>
        public Func<string, bool>? FailGrantFor { get; set; }

        public TrackingHandle? LastHandle { get; private set; }

        public string ExistingState { get; init; } = "Running";

        public List<string> Opened { get; } = new();

        public IReadOnlyList<HcsComputeSystemInfo> List(string? query = null)
            => Array.Empty<HcsComputeSystemInfo>();

        public HcsComputeSystemInfo? Get(string id)
        {
            // Unknown systems (never created/opened here, and never shut down
            // or terminated either) do not exist; the real client reports
            // "not found" for those.
            if (!_existing.Contains(id) && !ShutdownRequested.Contains(id) && !Terminated.Contains(id))
            {
                return null;
            }

            // Simulate the compute system being gone once it was shut down (or
            // terminated); otherwise it reports itself as running.
            if (TerminateStopsSystem && Terminated.Contains(id))
            {
                return null;
            }

            if (ShutdownStopsSystem && ShutdownRequested.Contains(id))
            {
                return null;
            }

            return new HcsComputeSystemInfo { Id = id, State = ExistingState };
        }

        private readonly HashSet<string> _existing = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Marks a compute system as already running (e.g. one another process
        /// started and still owns), so the engine adopts it instead of creating
        /// a container.
        /// </summary>
        public void MarkExisting(string id) => _existing.Add(id);

        /// <summary>
        /// Called when a CMS container handle is released: the platform deletes
        /// the compute system it created for the container.
        /// </summary>
        internal void ReleaseContainer(string id)
        {
            if (!ContainerReleaseKeepsSystem)
            {
                _existing.Remove(id);
            }
        }

        public IDisposable Create(string id, string configuration)
        {
            _existing.Add(id);
            Created.Add(id);
            LastHandle = new TrackingHandle();
            return LastHandle;
        }

        public IDisposable Open(string id)
        {
            _existing.Add(id);
            Opened.Add(id);
            LastHandle = new TrackingHandle();
            return LastHandle;
        }

        public void Start(string id) => Started.Add(id);

        public void Shutdown(string id, uint timeoutMs = 45_000) => ShutdownRequested.Add(id);

        public void Terminate(string id)
        {
            if (TerminateThrowsNotFound)
            {
                throw new SandboxNotFoundException("The compute system was not found (HcsOpenComputeSystem).");
            }

            Terminated.Add(id);
        }

        /// <summary>
        /// When true, <see cref="Terminate"/> throws "not found": the system
        /// vanished between the shutdown poll and the terminate escalation.
        /// </summary>
        public bool TerminateThrowsNotFound { get; set; }

        public string? Save(string id, string options) => null;

        public void CreateEmptyGuestStateFile(string path)
        {
        }

        public void CreateEmptyRuntimeStateFile(string path)
        {
        }

        public void GrantVmAccess(string id, string path)
        {
            if (FailGrantFor?.Invoke(path) == true)
            {
                throw new InvalidOperationException($"Access denied for '{path}'.");
            }

            Granted.Add(path);
        }

        /// <summary>When set, supplies the stdout for a matching command (e.g. a DHCP answer).</summary>
        public Func<string, string?>? StandardOutputFor { get; set; }

        /// <summary>When set, a matching command throws (simulating a guest that died mid-setup).</summary>
        public Func<string, bool>? FailRunProcessFor { get; set; }

        public HcsProcessResult RunProcess(string id, string commandLine, string? user = null, uint timeoutMs = 120_000)
        {
            Processes.Add(commandLine);
            if (FailRunProcessFor?.Invoke(commandLine) == true)
            {
                throw new InvalidOperationException($"The guest rejected '{commandLine}'.");
            }

            return new HcsProcessResult(0, StandardOutputFor?.Invoke(commandLine) ?? string.Empty, string.Empty);
        }

        public List<string> Processes { get; } = new();
    }

    private sealed class FakeLayout : IHcsHostLayout
    {
        public string PlatformContainersFolder => Path.GetTempPath();

        public string LayersFolder => Path.GetTempPath();

        public string BaseImagesFolder => Path.GetTempPath();

        public string PlatformContainerStoragesFolder => Path.GetTempPath();

        public string SnapshotsFolder => Path.GetTempPath();

        public string SandboxDataFolder => Path.GetTempPath();

        public string GetStorageDirectory(string id) => Path.Combine(Path.GetTempPath(), "wsm-test-" + id);

        public IReadOnlyList<HcsLayerInfo> ListLayers() => Array.Empty<HcsLayerInfo>();

        public string? ResolveBaseLayerPath() => Path.GetTempPath();

        public HcsLayerInfo? ResolveBaseImageLayer() => null;
    }

    private sealed class FakeStorage : ISandboxStorageProvisioner
    {
        public StorageLayout Provision(string storageDirectory, uint diskSizeMb = 0)
        {
            Directory.CreateDirectory(storageDirectory);
            var disk = Path.Combine(storageDirectory, "sandbox.vhdx");
            var guestState = Path.Combine(storageDirectory, "sandbox.vmgs");
            var baseDisk = Path.Combine(storageDirectory, "sandbox.base.vhdx");
            File.WriteAllText(disk, "disk");
            File.WriteAllText(guestState, "vmgs");
            File.WriteAllText(baseDisk, "base");
            return new StorageLayout(storageDirectory, disk, guestState, baseDisk);
        }
    }

    private sealed class FakeCheckpoints : ICheckpointService
    {
        public List<string> Released { get; } = new();

        public SandboxCheckpoint Save(string systemId, string name, SandboxCheckpointType type)
            => throw new NotSupportedException();

        public IReadOnlyList<SandboxCheckpoint> List(string systemId)
            => Array.Empty<SandboxCheckpoint>();

        public string Restore(HcsSandboxDefinition definition, SandboxCheckpoint checkpoint)
            => throw new NotSupportedException();

        public void Release(string systemId) => Released.Add(systemId);
    }

    private sealed class FakeElevation : IElevationService
    {
        public bool IsElevated => true;

        public bool TryRelaunchElevated(string? arguments = null) => false;
    }

    private sealed class FakeHnsNetworkService : IHnsNetworkService
    {
        public List<string> CreatedEndpointNames { get; } = new();

        public List<string> DeletedEndpointNames { get; } = new();

        public Task<string> GetOrCreateNatNetworkIdAsync(CancellationToken ct = default)
            => Task.FromResult("network-test");

        public Task<string> GetOrCreateContainerNetworkIdAsync(CancellationToken ct = default)
            => Task.FromResult("network-test");

        public Task<string> CreateNatEndpointAsync(string networkId, CancellationToken ct = default)
            => CreateNatEndpointAsync(networkId, "unnamed", ct);

        public Task<string> CreateNatEndpointAsync(string networkId, string name, CancellationToken ct = default)
        {
            CreatedEndpointNames.Add(name);
            return Task.FromResult("endpoint-test");
        }

        public Task DeleteEndpointAsync(string endpointId, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task DeleteEndpointByNameAsync(string name, CancellationToken ct = default)
        {
            DeletedEndpointNames.Add(name);
            return Task.CompletedTask;
        }

        public Task<string> CreateNamespaceAsync(CancellationToken ct = default)
            => Task.FromResult("namespace-test");

        public Task AddEndpointToNamespaceAsync(string namespaceId, string endpointId, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task DeleteNamespaceAsync(string namespaceId, CancellationToken ct = default)
            => Task.CompletedTask;

        /// <summary>The endpoint <see cref="GetEndpointByNameAsync"/> returns; null when unset.</summary>
        public HnsEndpoint? EndpointToReturn { get; set; }

        public List<string> EndpointQueries { get; } = new();

        public Task<HnsEndpoint?> GetEndpointByNameAsync(string name, CancellationToken ct = default)
        {
            EndpointQueries.Add(name);
            return Task.FromResult(EndpointToReturn);
        }

        public Task<IReadOnlyList<string>> GetIpAddressesAsync(string computeSystemId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
    }
}
