using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Volo.Abp.DependencyInjection;
using Wsm.Domain.Exceptions;
using Wsm.Domain.ValueObjects;
using Wsm.Engines.Abstractions;
using Wsm.Hcs.Checkpoint;
using Wsm.Hcs.Interop;
using Wsm.Hcs.Layout;
using Wsm.Hcs.Network;
using Wsm.Hcs.Storage;
using Wsm.Host.Elevation;

namespace Wsm.Engine.Hcs;

/// <summary>
/// Sandbox engine that runs the Windows Sandbox guest as a <b>container</b>
/// created through the Container Management Service (<c>cmclient.dll</c>) on
/// top of the Host Compute Service.
/// <para>
/// A new instance is created as a CMS container (type 32) whose guest comes
/// from the platform's own Windows Sandbox runtime template. The container
/// handle (<see cref="ICmsContainerSession"/>) owns the compute system the
/// platform creates for it: it is held for the instance's whole lifetime and
/// released in <see cref="StopAsync"/>, which is what stops the sandbox.
/// </para>
/// <para>
/// The engine deliberately does <b>not</b> create or start a compute system
/// itself (<c>HcsCreateComputeSystem</c>/<c>HcsStartComputeSystem</c>): a
/// directly started guest resets during specialization on this platform
/// (<c>0x80370106</c>), and a CMS failure is never answered with a direct
/// cold start. A compute system that is already running (for example one
/// another process started) is still adopted through
/// <see cref="IHcsClient.Open"/>.
/// </para>
/// <para>
/// Limits of the container path, recorded rather than faked: the guest OS, the
/// user-data storage and the CPU count come from the platform's runtime
/// template, so the recipe's base image, storage location/size and core count
/// are not applied, folder mappings are not carried over, and checkpoints are
/// not supported.
/// </para>
/// It requires an elevated process (HCS returns <c>0x8037011B</c> otherwise).
/// Runtime folder mapping is not supported and falls back to the
/// <see cref="ISandboxEngine"/> default-throwing members.
/// </summary>
[ExposeServices(typeof(ISandboxEngine))]
internal sealed class HcsSandboxEngine : ISandboxEngine, ISingletonDependency
{
    private const string ElevationMessage =
        "The Host Compute Service (HCS) requires an elevated process. " +
        "Run WindowsSandboxManager as Administrator (or as a member of the Hyper-V Administrators group).";

    private readonly IHcsClient _hcs;
    private readonly ICmsClient _cms;
    private readonly IHcsHostLayout _layout;
    private readonly ISandboxStorageProvisioner _storage;
    private readonly ICheckpointService _checkpoints;
    private readonly IHnsNetworkService _network;
    private readonly IElevationService _elevation;
    private readonly ILogger<HcsSandboxEngine> _logger;

    /// <summary>
    /// Live sandboxes created by this engine, keyed by sandbox id.
    /// The handle <b>must</b> be held for the instance's whole lifetime: for a
    /// container it is the CMS container session (releasing it is what stops
    /// the compute system the platform created for the container), and for an
    /// adopted system it is the native <c>HCS_SYSTEM</c> handle (the
    /// configuration sets <c>ShouldTerminateOnLastHandleClosed=true</c>, so
    /// dropping it terminates the sandbox). The handle is released in
    /// <see cref="StopAsync"/>.
    /// The runtime info is cached alongside so <see cref="GetRuntimeAsync"/> can
    /// report the real connection settings (RAIL mode, full-screen, title, …)
    /// rather than a synthesized default.
    /// </summary>
    private readonly ConcurrentDictionary<string, LiveSystem> _systems =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A live sandbox. <see cref="Handle"/> is the CMS container session for a
    /// container this engine started and the compute-system handle for an
    /// adopted one; <see cref="Adopted"/> tells the stop path which of the two
    /// it is.
    /// </summary>
    private sealed record LiveSystem(IDisposable Handle, SandboxRuntimeInfo Runtime, bool Adopted);

    public HcsSandboxEngine(
        IHcsClient hcs,
        ICmsClient cms,
        IHcsHostLayout layout,
        ISandboxStorageProvisioner storage,
        ICheckpointService checkpoints,
        IHnsNetworkService network,
        IElevationService elevation,
        ILogger<HcsSandboxEngine> logger)
    {
        _hcs = hcs;
        _cms = cms;
        _layout = layout;
        _storage = storage;
        _checkpoints = checkpoints;
        _network = network;
        _elevation = elevation;
        _logger = logger;
    }

    public string Name => "HCS (computecore)";

    public SandboxEngineKind Kind => SandboxEngineKind.HcsSandbox;

    public bool IsAvailable => _elevation.IsElevated;

    /// <summary>
    /// The capabilities of the container path. Only what the platform's runtime
    /// template actually delivers is claimed: the guest OS, its storage and its
    /// CPU count come from the template (the recipe's base image, storage
    /// location and core count are not applied), folder mappings are not
    /// carried over and checkpoints are not implemented for a container.
    /// </summary>
    public SandboxEngineCapabilities Capabilities => new()
    {
        SupportsMultipleInstances = true,
        SupportsCpuConfiguration = false,
        SupportsCustomStorageLocation = false,
        SupportsCustomBaseImage = false,
        SupportsCheckpoints = false,
        SupportsRuntimeFolderMapping = false,
        SupportsProcessExecution = true,
        SupportsEnumeration = true,
        RequiresElevation = true,
    };

    public Task<IReadOnlyList<SandboxInstanceId>> EnumerateAsync(CancellationToken cancellationToken = default)
    {
        EnsureElevated();

        var ids = _hcs.List()
            .Select(s => Guid.TryParse(s.Id, out var id) ? new SandboxInstanceId(id) : (SandboxInstanceId?)null)
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .ToArray();

        return Task.FromResult<IReadOnlyList<SandboxInstanceId>>(ids);
    }

    public Task<SandboxRuntimeInfo> StartAsync(SandboxStartRequest request, CancellationToken cancellationToken = default)
    {
        EnsureElevated();

        var id = request.Id;
        var recipe = request.Recipe;

        // TCP RDP rides the guest NIC: without networking there is nothing to
        // connect to. Reject the contradictory configuration before anything
        // (storage, container) is created.
        if (recipe.Transport == RdpTransportKind.Tcp && recipe.Networking == NetworkingMode.Disabled)
        {
            throw new SandboxValidationException(
                "The TCP RDP transport requires networking: set Networking to Enabled/Default, " +
                "or switch the sandbox back to the named-pipe transport.");
        }

        var storageDirectory = recipe.Storage.HasCustomLocation
            ? recipe.Storage.StoragePath!
            : _layout.GetStorageDirectory(id.ToString());

        StorageLayout storage;
        try
        {
            storage = _storage.Provision(storageDirectory, recipe.Storage.DiskSizeMb);
        }
        catch (SandboxBackendException ex)
        {
            throw new SandboxBackendException(
                $"Failed to provision the user-data storage for sandbox {id} at " +
                $"'{storageDirectory}': {ex.Message}",
                ex.HResult,
                ex);
        }

        // The container runs the platform's own Windows Sandbox template: its
        // guest OS, its storage and its CPU count are the platform's. Record
        // the recipe settings that cannot be honoured instead of dropping them
        // silently — the data preparation itself (the storage directory) stays.
        LogContainerLimits(id, recipe, storage);

        // A compute system that is already running (typically one another
        // process started and still owns) is adopted as-is; anything else is a
        // new container. Starting a sandbox is therefore idempotent: an
        // already-running sandbox no longer fails with "a compute system with
        // that id already exists" and no longer faults the instance, so the
        // caller can go straight on to connect.
        if (IsRunning(id))
        {
            return Task.FromResult(AdoptRunningSystem(id, recipe));
        }

        return Task.FromResult(StartCmsContainer(id, recipe, cancellationToken));
    }

    /// <summary>
    /// Records the recipe settings a CMS container cannot honour, so the
    /// limitation shows up in the log instead of being silently dropped. The
    /// data preparation is unchanged: the storage directory is provisioned (and
    /// removed again on delete) — it is simply not the disk the container boots
    /// from, because the container runs the platform's own storage.
    /// </summary>
    private void LogContainerLimits(SandboxInstanceId id, SandboxRecipe recipe, StorageLayout storage)
    {
        var ignored = new List<string>();

        if (recipe.Storage.HasCustomLocation)
        {
            ignored.Add($"the custom storage location '{recipe.Storage.StoragePath}'");
        }

        if (recipe.MappedFolders.Count > 0)
        {
            ignored.Add($"{recipe.MappedFolders.Count} mapped folder(s)");
        }

        if (recipe.Cpu != SandboxCpuConfiguration.Default())
        {
            ignored.Add($"the virtual processor count ({recipe.Cpu.CoreCount})");
        }

        if (ignored.Count == 0)
        {
            return;
        }

        _logger.LogWarning(
            "Sandbox {SandboxId} runs the platform's Windows Sandbox template, which does not apply {Settings}. " +
            "The user-data storage prepared at '{StorageDirectory}' is kept for the instance, but the container " +
            "boots from the platform's own storage.",
            id,
            string.Join(", ", ignored),
            storage.Directory);
    }

    /// <summary>
    /// Creates and starts the sandbox container through the Container
    /// Management Service and provisions the guest exactly like the platform's
    /// own <c>WindowsSandboxServer</c> does.
    /// <para>
    /// The container handle owns the compute system the platform creates for
    /// the container: it is kept for the instance's whole lifetime (see
    /// <see cref="RememberSystem"/>) and released in <see cref="StopAsync"/>,
    /// which is what stops the sandbox. The engine never creates or starts a
    /// compute system itself, and a CMS failure is never answered with a
    /// direct cold start — a directly started guest resets during
    /// specialization on this platform.
    /// </para>
    /// </summary>
    private SandboxRuntimeInfo StartCmsContainer(
        SandboxInstanceId id,
        SandboxRecipe recipe,
        CancellationToken cancellationToken)
    {
        var key = id.ToString();

        ICmsContainerSession session;
        try
        {
            session = _cms.Start(
                new CmsStartOptions(
                    key,
                    (uint)recipe.Memory.MemoryMb,
                    recipe.Networking != NetworkingMode.Disabled),
                CmsStartTimeout,
                cancellationToken);
        }
        catch (SandboxBackendException ex)
        {
            _logger.LogError(ex, "CMS rejected or failed to start the container for sandbox {SandboxId}", id);
            throw new SandboxBackendException(
                $"CMS rejected the configuration or failed to start sandbox {id}: {ex.Message}",
                ex.HResult,
                ex);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Starting the container for sandbox {SandboxId} failed", id);
            throw new SandboxBackendException(
                $"Failed to start sandbox {id} through the Container Management Service: {ex.Message}",
                ex.HResult,
                ex);
        }

        try
        {
            // Mirror the platform's own guest set-up: enable the WDAGUtilityAccount
            // with a known password so the sandbox can actually be reached over RDP.
            var (accountUser, accountPassword) = ProvisionGuestAccount(id, recipe);

            // Set when the sandbox opted into TCP and its RDP-Tcp listener answers;
            // the runtime then reports the TCP transport instead of the named pipe.
            // Named-pipe sandboxes never probe, so this stays null for them.
            string? guestIp = null;

            if (recipe.Transport == RdpTransportKind.Tcp)
            {
                // Open TCP RDP on the guest's NIC, but only when the sandbox opted
                // into TCP: the named-pipe (EnhancedModeVideo) transport arbitrates
                // a single interactive session across ALL sandboxes on the host, so
                // parallel connects kick each other off. TCP guests have independent
                // RDP listeners, and the connector releases the CMS host's legacy
                // session-arbitration slot after each logon. The pipe stays the default: it is faster
                // (VMBus, no TCP stack or ICS NAT) and needs no guest changes. A
                // requested TCP transport that never comes up fails the start —
                // silently staying on the pipe would surface later as exactly the
                // session-kicking the user switched away from.
                try
                {
                    guestIp = EnableTcpRdp(id, waitForDhcp: true, allowListenerRestart: true);
                }
                catch
                {
                    StopFailedTcpStart(id, session);
                    throw;
                }

                if (guestIp is null)
                {
                    StopFailedTcpStart(id, session);
                    throw new SandboxBackendException(
                        $"The TCP RDP transport was requested for sandbox {id}, but the guest " +
                        "listener on 3389 never came up (see the warnings for the failing stage: " +
                        "DHCP or listener). Retry, or switch the sandbox back to the named-pipe transport.",
                        0);
                }
            }
            else
            {
                // Pipe mode on a guest that once ran TCP: the leftover
                // container-mode flip (it persists on the user-data disk) lets
                // a pipe session connect but stalls it at Conn. Revert it — a
                // guest that dies mid-revert gets the same cleanup as the TCP
                // branch (a stale config stalls pipe sessions, so failing the
                // start beats booting into the stall).
                try
                {
                    RevertStaleTcpConfig(id);
                }
                catch
                {
                    StopFailedTcpStart(id, session);
                    throw;
                }
            }

            var runtime = new SandboxRuntimeInfo
            {
                SandboxId = id,
                VmId = id.Value,
                Transport = guestIp is not null ? RdpTransportKind.Tcp : RdpTransportKind.NamedPipe,
                IpAddress = guestIp ?? string.Empty,
                IpAddresses = guestIp is not null ? [guestIp] : Array.Empty<string>(),
                RailMode = recipe.RailMode,
                RailProgram = recipe.ResolvedRailProgram,
                FullScreen = recipe.FullScreen,
                WindowTitle = recipe.Name.Value,

                // The credential travels with the runtime. The RDP client must supply it
                // or the WDAG guest stays at its logon screen (the black desktop): it does
                // not auto-logon on its own, and RDP is the only way in.
                UserName = accountUser,
                Password = accountPassword,
                Redirections = recipe.Redirections,
            };

            // Keep the container handle (and the runtime info) for the instance's
            // lifetime; releasing it is what stops the sandbox.
            RememberSystem(key, session, runtime, adopted: false);

            return runtime;
        }
        catch
        {
            // A failure after the container is up must release it again, so no
            // container is left running behind a failed start.
            try
            {
                session.Dispose();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Releasing the container of {SandboxId} failed.", key);
            }

            throw;
        }
    }

    /// <summary>
    /// Adopts a compute system that is already running (typically one another
    /// process started, e.g. <c>wsm host</c>, and still up). It is already
    /// configured and provisioned with the deterministic credential, so it is
    /// taken as it is: no start, no guest re-provisioning beyond re-applying
    /// the credential (it is never persisted anywhere), and the caller still
    /// gets a usable runtime.
    /// </summary>
    private SandboxRuntimeInfo AdoptRunningSystem(SandboxInstanceId id, SandboxRecipe recipe)
    {
        var key = id.ToString();

        IDisposable handle;
        try
        {
            handle = _hcs.Open(key);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Unable to adopt the running compute system {SandboxId}.", id);
            throw;
        }

        try
        {
            var accountUser = string.IsNullOrWhiteSpace(recipe.AccountUser) ? DefaultGuestUser : recipe.AccountUser!;
            var accountPassword = string.IsNullOrWhiteSpace(recipe.AccountPassword)
                ? DefaultGuestPassword(id)
                : recipe.AccountPassword!;

            _logger.LogInformation(
                "Sandbox {SandboxId} was already running; adopted the existing compute system " +
                "(skipping start and guest provisioning).",
                id);

            // The credential is not persisted anywhere, so re-apply it: the account's
            // password may have been set by a previous process (or is simply unknown),
            // and RDP needs the current one or the logon is refused.
            CheckGuest(key, $"net user {accountUser} {accountPassword}");
            CheckGuest(key, $"net user {accountUser} /active:yes");

            // The adopted system was started by another process (with its own
            // endpoint attached at creation time), so only probe, and only when
            // the caller asked for TCP: the guest is long past boot, DHCP has
            // settled, and the listener must already be up — restarting
            // TermService would kick a live session.
            string? guestIp = null;
            if (recipe.Transport == RdpTransportKind.Tcp)
            {
                guestIp = EnableTcpRdp(id, waitForDhcp: false, allowListenerRestart: false);
                if (guestIp is null)
                {
                    throw new SandboxBackendException(
                        $"The TCP RDP transport was requested for sandbox {id}, but the adopted " +
                        "compute system has no reachable guest listener on 3389 (it may have been " +
                        "started without TCP, e.g. by another process in named-pipe mode). Stop it " +
                        "and start the sandbox again, or switch it back to the named-pipe transport.",
                        0);
                }
            }
            else if (HasStaleTcpConfig(key))
            {
                // Another process owns this system's lifecycle, so the revert
                // (which needs a TermService restart) is not safe to run here:
                // it would kick that process's live session. Warn instead.
                _logger.LogWarning(
                    "Sandbox {SandboxId} has a leftover TCP RDP configuration from a previous TCP run; " +
                    "a named-pipe session may stall against it. Stop and start the sandbox to revert it.",
                    id);
            }

            var runtime = new SandboxRuntimeInfo
            {
                SandboxId = id,
                VmId = id.Value,
                Transport = guestIp is not null ? RdpTransportKind.Tcp : RdpTransportKind.NamedPipe,
                IpAddress = guestIp ?? string.Empty,
                IpAddresses = guestIp is not null ? [guestIp] : Array.Empty<string>(),
                RailMode = recipe.RailMode,
                RailProgram = recipe.ResolvedRailProgram,
                FullScreen = recipe.FullScreen,
                WindowTitle = recipe.Name.Value,
                UserName = accountUser,
                Password = accountPassword,
                Redirections = recipe.Redirections,
            };

            RememberSystem(key, handle, runtime, adopted: true);

            return runtime;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    /// <summary>True when a compute system with this id currently exists.</summary>
    private bool IsRunning(SandboxInstanceId id)
    {
        try
        {
            return _hcs.Get(id.ToString()) is not null;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Default guest logon account used by the Windows Sandbox image.</summary>
    private const string DefaultGuestUser = "WDAGUtilityAccount";

    /// <summary>
    /// The platform's <c>Constants.VMSpecializationCommands</c> (mirrored from
    /// <c>WindowsSandboxServer</c>), run as SYSTEM right after the account set-up.
    /// </summary>
    private const string GuestSpecializationCommands =
        "cmd.exe /c " +
        "reg add \"HKLM\\SYSTEM\\CurrentControlSet\\Control\\Network\\NewNetworkWindowOff\" /f & " +
        "reg add \"HKLM\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Explorer\\FlyoutMenuSettings\" " +
        "/v ShowLockOption /t REG_DWORD /d 0 /f & " +
        "reg add \"HKCU\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Advanced\" " +
        "/v ShowTaskViewButton /t REG_DWORD /d 0 /f";

    /// <summary>
    /// The guest password used when the recipe does not specify one. It is derived
    /// <b>deterministically</b> from the sandbox id so any process can compute the
    /// same credential and actually log the RDP session on: the WDAG guest shows
    /// its logon screen (a black desktop) until a valid credential is supplied, and
    /// a random per-start password would be known only to the process that started
    /// the sandbox, so a separate <c>wsm connect</c> could never log in.
    /// </summary>
    private static string DefaultGuestPassword(SandboxInstanceId id)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(id.ToString()));
        return "Wsm!" + Convert.ToHexString(hash.AsSpan(0, 10));
    }

    /// <summary>How long to wait for the guest to accept processes after start.</summary>
    private const int GuestReadyTimeoutSeconds = 120;

    public Task<int> ExecuteAsync(SandboxInstanceId id, LogonCommand command, CancellationToken cancellationToken = default)
    {
        EnsureElevated();
        var result = _hcs.RunProcess(id.ToString(), command.Command);
        if (!string.IsNullOrWhiteSpace(result.StandardOutput))
        {
            _logger.LogInformation("Guest output for '{Command}': {Output}", command.Command, result.StandardOutput.Trim());
        }

        if (!string.IsNullOrWhiteSpace(result.StandardError))
        {
            _logger.LogWarning("Guest error for '{Command}': {Error}", command.Command, result.StandardError.Trim());
        }

        return Task.FromResult(result.ExitCode);
    }

    /// <summary>
    /// Returns the sandbox's guest addresses: the address recorded at start (the
    /// TCP transport's DHCP lease) when known, otherwise a live read of the
    /// guest NIC, and finally the HNS endpoint records. This is what makes an
    /// <c>mstsc</c> connect possible for a TCP sandbox.
    /// </summary>
    public Task<IReadOnlyList<string>> GetIpAddressesAsync(SandboxInstanceId id, CancellationToken cancellationToken = default)
    {
        EnsureElevated();
        var key = id.ToString();

        if (_systems.TryGetValue(key, out var live))
        {
            if (live.Runtime.IpAddresses.Count > 0)
            {
                return Task.FromResult<IReadOnlyList<string>>(live.Runtime.IpAddresses);
            }

            if (!string.IsNullOrWhiteSpace(live.Runtime.IpAddress))
            {
                return Task.FromResult<IReadOnlyList<string>>([live.Runtime.IpAddress]);
            }
        }

        var discovered = DiscoverGuestIp(key, waitForDhcp: false);
        if (discovered is not null)
        {
            return Task.FromResult<IReadOnlyList<string>>([discovered]);
        }

        return _network.GetIpAddressesAsync(key, cancellationToken);
    }

    /// <summary>
    /// Runs a guest command and returns its output. Unlike
    /// <see cref="ExecuteAsync"/> — which logs the streams at Information because
    /// the caller only wants the exit code — the captured output is logged at
    /// Debug, so a caller that inspects it (the session reclaim runs
    /// <c>qwinsta</c> on every connect) does not spam the log.
    /// </summary>
    public Task<GuestCommandResult> CaptureAsync(SandboxInstanceId id, LogonCommand command, CancellationToken cancellationToken = default)
    {
        EnsureElevated();
        var result = _hcs.RunProcess(id.ToString(), command.Command);

        _logger.LogDebug(
            "Captured guest command '{Command}' in sandbox {SandboxId} (exit {ExitCode}). {Output} {Error}",
            command.Command, id, result.ExitCode, result.StandardOutput.Trim(), result.StandardError.Trim());

        return Task.FromResult(new GuestCommandResult(result.ExitCode, result.StandardOutput, result.StandardError));
    }

    /// <summary>
    /// Provisions the guest logon account exactly like the platform's own
    /// <c>WindowsSandboxServer</c>: wait for the guest, set the account password,
    /// activate it and add it to the Users/Administrators groups. Returns the
    /// user/password the RDP session must use. Best effort: a failure is logged
    /// loudly and the sandbox still starts, but an RDP connect would then be
    /// refused, so the failure is never silent.
    /// </summary>
    private (string User, string Password) ProvisionGuestAccount(SandboxInstanceId id, SandboxRecipe recipe)
    {
        var user = string.IsNullOrWhiteSpace(recipe.AccountUser) ? DefaultGuestUser : recipe.AccountUser!;
        var password = string.IsNullOrWhiteSpace(recipe.AccountPassword)
            ? DefaultGuestPassword(id)
            : recipe.AccountPassword!;

        try
        {
            WaitForGuestReady(id.ToString());

            // The platform's own guest set-up (mirrored from WindowsSandboxServer):
            // activate the logon account with a known password, add it to the groups
            // Remote Desktop Services checks, flip the sandbox's own RDP listener
            // switch, run the platform's specialization commands, then complete the
            // image-prep handshake. This exact sequence is what makes an interactive
            // RDP session bootstrap on a custom VM: the WDAG guest otherwise shows
            // its logon screen (a black desktop) and refuses the remote logon.
            CheckGuest(id.ToString(), $"net user {user} {password}");
            CheckGuest(id.ToString(), $"net user {user} /active:yes");
            CheckGuest(id.ToString(), $"wcsetupagent.exe AddUserToUsersGroup {user}");
            CheckGuest(id.ToString(), $"wcsetupagent.exe AddUserToAdminGroup {user}");
            CheckGuest(id.ToString(), $"wcsetupagent.exe AddUserToRemoteDesktopUsers {user}");
            CheckGuest(
                id.ToString(),
                "reg add \"HKLM\\System\\CurrentControlSet\\Control\\Terminal Server\" " +
                "/v b8ba549e-fb39-441c-b71e-44e9e4818210 /t REG_DWORD /d 1 /f");
            CheckGuest(id.ToString(), GuestSpecializationCommands);
            CheckGuest(id.ToString(), "wcsetupagent.exe NotifyRestoreComplete");

            _logger.LogInformation("Provisioned guest account {User} for sandbox {SandboxId}.", user, id);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Failed to provision the guest account {User} for sandbox {SandboxId}; an RDP connect will likely be refused.",
                user, id);
        }

        return (user, password);
    }

    /// <summary>
    /// The deterministic name of the HNS endpoint an earlier, directly started
    /// compute system used. A container owns no endpoint of its own (its NIC
    /// belongs to the platform's runtime template), so this name is only used
    /// to clean up what such an earlier run left behind — without any state.
    /// </summary>
    private static string GuestEndpointName(SandboxInstanceId id) => $"wsm-{id.Value:N}";

    /// <summary>Best-effort endpoint cleanup; a name that matches nothing is a no-op.</summary>
    private void DeleteGuestEndpointQuietly(SandboxInstanceId id)
    {
        try
        {
            _network.DeleteEndpointByNameAsync(GuestEndpointName(id)).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Deleting the HNS endpoint of {SandboxId} failed (continuing).", id);
        }
    }

    /// <summary>
    /// Cleans up a container whose requested TCP transport never came up (or
    /// whose setup threw). The container handle is released first — that is
    /// what stops the container — and the compute system is then waited for, so
    /// a failed start never leaves a live VM behind. Never throws: the
    /// original failure is what the caller propagates.
    /// </summary>
    private void StopFailedTcpStart(SandboxInstanceId id, IDisposable container)
    {
        var key = id.ToString();

        try
        {
            container.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Releasing the container of {SandboxId} failed (continuing).", key);
        }

        try
        {
            if (!WaitUntilGone(key, StoppedPollTimeout, CancellationToken.None))
            {
                try
                {
                    _hcs.Terminate(key);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Terminating the container of {SandboxId} failed (continuing).", key);
                }

                WaitUntilGone(key, TerminatedPollTimeout, CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Waiting for the container of {SandboxId} to go away failed (continuing).", key);
        }

        DeleteGuestEndpointQuietly(id);
    }

    /// <summary>
    /// Turns the guest's RDP-Tcp listener into a usable TCP endpoint: finds the
    /// guest IPv4 address (waiting for ICS DHCP when the VM just booted),
    /// switches the guest's RDP stack out of container mode (container mode
    /// only ever instantiates the hvsocket listener — RDP-Tcp is silently
    /// skipped), disables NLA (the WSM RDP client has no CredSSP support) and
    /// opens the firewall for 3389. The container-mode flip only takes effect
    /// on a TermService (re)start, so when the listener has not bound 3389 the
    /// service is restarted — but only on a fresh boot
    /// (<paramref name="allowListenerRestart"/>); on an adopted system that
    /// would kick the live session (there the flip still applies at the next
    /// boot; the guest registry persists on the user-data disk). Only invoked
    /// when the sandbox opted into TCP. Returns the guest IP, or null when TCP
    /// RDP is not reachable (the caller then fails the start).
    /// </summary>
    private string? EnableTcpRdp(SandboxInstanceId id, bool waitForDhcp, bool allowListenerRestart)
    {
        var key = id.ToString();
        var ip = DiscoverGuestIp(key, waitForDhcp);
        if (ip is null)
        {
            _logger.LogWarning(
                "Sandbox {SandboxId} has a NIC but no guest IPv4 address could be discovered; the requested TCP transport is unavailable and the start will fail.",
                id);
            return null;
        }

        CheckGuest(
            key,
            "reg add \"HKLM\\SYSTEM\\CurrentControlSet\\Control\\Terminal Server\" /v ContainerMode /t REG_DWORD /d 0 /f");
        // Standard RDP security, not TLS: the mstscax connector is used without
        // CredSSP, and its early TLS negotiation against this container termsrv
        // dies before the handshake (client never reaches the username-hash
        // step). The pipe transport negotiates the same standard security.
        CheckGuest(
            key,
            "reg add \"HKLM\\SYSTEM\\CurrentControlSet\\Control\\Terminal Server\\WinStations\\RDP-Tcp\" " +
            "/v SecurityLayer /t REG_DWORD /d 0 /f");
        CheckGuest(
            key,
            "reg add \"HKLM\\SYSTEM\\CurrentControlSet\\Control\\Terminal Server\\WinStations\\RDP-Tcp\" " +
            "/v UserAuthentication /t REG_DWORD /d 0 /f");
        CheckGuest(key, "netsh advfirewall firewall delete rule name=WsmRdp3389");
        CheckGuest(key, "netsh advfirewall firewall add rule name=WsmRdp3389 protocol=TCP dir=in localport=3389 action=allow");

        if (!IsTcpListenerUp(key) && allowListenerRestart)
        {
            _logger.LogInformation(
                "The guest RDP-Tcp listener in sandbox {SandboxId} has not bound 3389; restarting TermService (container-mode flip needs it).",
                id);
            CheckGuest(key, "net stop termservice /y");
            Thread.Sleep(TermServiceStopSettle);
            CheckGuest(key, "net start termservice");
            Thread.Sleep(TermServiceStartSettle);
        }

        if (!IsTcpListenerUp(key))
        {
            _logger.LogWarning(
                "The guest RDP-Tcp listener on 3389 is not up in sandbox {SandboxId}; the requested TCP transport is unavailable and the start will fail.",
                id);
            return null;
        }

        _logger.LogInformation("Sandbox {SandboxId} accepts TCP RDP at {GuestIp}:3389.", id, ip);
        return ip;
    }

    /// <summary>
    /// True when the guest still carries a TCP RDP configuration from a previous
    /// TCP run (ContainerMode=0): the registry persists on the user-data disk.
    /// A guest in that state lets a named-pipe session connect but never
    /// complete its logon — the hvsocket listener and the full RDP stack
    /// coexist and the session stalls at Conn. Read-only; a probe failure is
    /// treated as "no leftover" so a pipe start is never blocked by a hiccup.
    /// </summary>
    private bool HasStaleTcpConfig(string key)
    {
        try
        {
            var query = _hcs.RunProcess(
                key,
                @"reg query ""HKLM\SYSTEM\CurrentControlSet\Control\Terminal Server"" /v ContainerMode");
            return query.ExitCode == 0 &&
                query.StandardOutput.Contains("0x0", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Checking {SandboxId} for a leftover TCP configuration failed; assuming none.", key);
            return false;
        }
    }

    /// <summary>
    /// Reverts a stale guest TCP configuration (see <see cref="HasStaleTcpConfig"/>)
    /// so the named-pipe session can initialize again: back to container mode,
    /// the 3389 firewall rule dropped, and TermService restarted (the
    /// container-mode flip only takes effect on a service restart). Called on
    /// fresh starts in pipe mode; clean guests pay a single registry query.
    /// </summary>
    private void RevertStaleTcpConfig(SandboxInstanceId id)
    {
        var key = id.ToString();
        if (!HasStaleTcpConfig(key))
        {
            return;
        }

        _logger.LogInformation(
            "Sandbox {SandboxId} has a leftover TCP RDP configuration from a previous TCP run; reverting it to container mode so the named-pipe session can initialize.",
            id);
        CheckGuest(
            key,
            "reg add \"HKLM\\SYSTEM\\CurrentControlSet\\Control\\Terminal Server\" /v ContainerMode /t REG_DWORD /d 1 /f");
        CheckGuest(key, "netsh advfirewall firewall delete rule name=WsmRdp3389");
        CheckGuest(key, "net stop termservice /y");
        Thread.Sleep(TermServiceStopSettle);
        CheckGuest(key, "net start termservice");
        Thread.Sleep(TermServiceStartSettle);
    }

    /// <summary>
    /// TCP probe for systems this process did not start (a separate
    /// <c>wsm connect</c>, the app after a restart): returns the guest IP when
    /// its RDP-Tcp listener answers, null otherwise. Read-only — it never
    /// touches the guest configuration.
    /// <para>
    /// When the host still has the deterministic HNS endpoint of an earlier run
    /// (its name is derived from the sandbox id and its MAC pins the guest NIC),
    /// that endpoint is the authoritative source and every process finds the
    /// same address. A container started by this engine owns no endpoint — its
    /// NIC belongs to the platform's runtime template — so the address is read
    /// from the guest itself, which is non-deterministic: adapter order varies
    /// between processes and a DHCP re-lease changes it.
    /// </para>
    /// </summary>
    private string? ProbeTcpTransport(SandboxInstanceId id)
    {
        var key = id.ToString();
        try
        {
            var endpoint = _network.GetEndpointByNameAsync(GuestEndpointName(id)).GetAwaiter().GetResult();
            if (endpoint is not null)
            {
                if (IsUsableGuestIpv4(endpoint.IpAddress) && IsTcpListenerUp(key))
                {
                    return endpoint.IpAddress;
                }

                if (endpoint.MacAddress is not null)
                {
                    var ip = DiscoverGuestIpByMac(key, endpoint.MacAddress);
                    if (ip is not null && IsTcpListenerUp(key))
                    {
                        return ip;
                    }
                }
            }

            var fallback = DiscoverGuestIp(key, waitForDhcp: false);
            return fallback is not null && IsTcpListenerUp(key) ? fallback : null;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Probing the TCP transport of {SandboxId} failed; assuming named pipe.", id);
            return null;
        }
    }

    private static bool IsUsableGuestIpv4(string? address)
        => address is not null
           && !address.StartsWith("169.254.", StringComparison.Ordinal)
           && System.Net.IPAddress.TryParse(address, out var parsed)
           && parsed.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork;

    /// <summary>
    /// Reads the guest IPv4 address of the NIC whose MAC matches
    /// <paramref name="macAddress"/> off <c>ipconfig /all</c>, retrying for a
    /// short window so a transient guest-command hiccup does not fail the
    /// connect. Locale-independent: the MAC line is matched by its digits, not
    /// by the "Physical Address" label.
    /// </summary>
    private string? DiscoverGuestIpByMac(string key, string macAddress)
    {
        var deadline = DateTime.UtcNow + ProbeDhcpWaitTimeout;
        var wanted = NormalizeMac(macAddress);

        while (true)
        {
            string output;
            try
            {
                output = _hcs.RunProcess(key, "cmd.exe /c ipconfig /all").StandardOutput;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Reading the guest IP configuration of {SandboxId} failed.", key);
                output = string.Empty;
            }

            var ip = ParseGuestIpv4ByMac(output, wanted);
            if (ip is not null || DateTime.UtcNow >= deadline)
            {
                return ip;
            }

            Thread.Sleep(DhcpPollInterval);
        }
    }

    private static string NormalizeMac(string text)
    {
        var chars = text.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray();
        return new string(chars);
    }

    /// <summary>
    /// Finds the line carrying the (normalized) MAC, then takes the first IPv4
    /// address listed after it — within an adapter section the addresses follow
    /// the physical address. APIPA addresses are rejected.
    /// </summary>
    private static string? ParseGuestIpv4ByMac(string ipconfigOutput, string normalizedMac)
    {
        if (normalizedMac.Length == 0)
        {
            return null;
        }

        var lines = ipconfigOutput.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (!NormalizeMac(lines[i]).Contains(normalizedMac, StringComparison.Ordinal))
            {
                continue;
            }

            for (var j = i + 1; j < lines.Length; j++)
            {
                // Adapter sections are separated by blank lines; do not leak
                // into the next adapter when this NIC has no IPv4 address.
                if (string.IsNullOrWhiteSpace(lines[j]))
                {
                    break;
                }

                var ip = ParseGuestIpv4(lines[j]);
                if (ip is not null)
                {
                    return ip;
                }
            }

            return null;
        }

        return null;
    }

    /// <summary>
    /// Reads the guest IPv4 address off <c>ipconfig</c>. An APIPA address
    /// (169.254.*) means DHCP has not answered yet and is not accepted; with
    /// <paramref name="waitForDhcp"/> the read is retried until
    /// <see cref="DhcpWaitTimeout"/> elapses, otherwise only for the short
    /// <see cref="ProbeDhcpWaitTimeout"/> window (a one-shot read made a
    /// transient guest-command hiccup fail the whole connect).
    /// </summary>
    private string? DiscoverGuestIp(string key, bool waitForDhcp)
    {
        var deadline = DateTime.UtcNow + (waitForDhcp ? DhcpWaitTimeout : ProbeDhcpWaitTimeout);

        while (true)
        {
            string output;
            try
            {
                output = _hcs.RunProcess(key, "cmd.exe /c ipconfig").StandardOutput;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Reading the guest IP configuration of {SandboxId} failed.", key);
                output = string.Empty;
            }

            var ip = ParseGuestIpv4(output);
            if (ip is not null || DateTime.UtcNow >= deadline)
            {
                return ip;
            }

            Thread.Sleep(DhcpPollInterval);
        }
    }

    private static string? ParseGuestIpv4(string ipconfigOutput)
    {
        foreach (var line in ipconfigOutput.Split('\n'))
        {
            if (!line.Contains("IPv4", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var colon = line.LastIndexOf(':');
            if (colon < 0)
            {
                continue;
            }

            var candidate = line[(colon + 1)..].Trim();
            if (candidate.StartsWith("169.254.", StringComparison.Ordinal))
            {
                continue;
            }

            if (System.Net.IPAddress.TryParse(candidate, out var address) &&
                address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            {
                return candidate;
            }
        }

        return null;
    }

    private bool IsTcpListenerUp(string key)
    {
        try
        {
            var output = _hcs.RunProcess(key, "cmd.exe /c netstat -ano -p tcp").StandardOutput;
            return output.Split('\n').Any(line =>
                line.Contains(":3389") && line.Contains("LISTENING", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Reading the guest listeners of {SandboxId} failed.", key);
            return false;
        }
    }

    /// <summary>
    /// Waits until the guest accepts process creation. The compute system reports
    /// "started" before the guest OS is ready to run commands, so the platform's
    /// <c>net user</c> set-up is retried until it succeeds.
    /// </summary>
    private void WaitForGuestReady(string id)
    {
        var deadline = DateTime.UtcNow.AddSeconds(GuestReadyTimeoutSeconds);
        Exception? last = null;

        while (DateTime.UtcNow < deadline)
        {
            try
            {
                if (RunGuest(id, "cmd.exe /c exit 0") == 0)
                {
                    return;
                }
            }
            catch (Exception ex)
            {
                last = ex;
            }

            Thread.Sleep(1000);
        }

        throw last ?? new SandboxBackendException("The sandbox guest did not become ready in time.", 0);
    }

    /// <summary>Runs a guest command and logs (but tolerates) a non-zero exit.</summary>
    private void CheckGuest(string id, string commandLine)
    {
        var result = _hcs.RunProcess(id, commandLine);
        if (result.ExitCode != 0)
        {
            _logger.LogWarning(
                "Guest command '{Command}' in sandbox {SandboxId} exited {ExitCode}. {Error}{Output}",
                commandLine, id, result.ExitCode, result.StandardError.Trim(), result.StandardOutput.Trim());
        }
        else
        {
            _logger.LogDebug(
                "Guest command '{Command}' in sandbox {SandboxId} exited 0. {Output}",
                commandLine, id, result.StandardOutput.Trim());
        }
    }

    private int RunGuest(string id, string commandLine)
    {
        var result = _hcs.RunProcess(id, commandLine);
        _logger.LogDebug(
            "Guest command '{Command}' in sandbox {SandboxId} exited {ExitCode}. {Output} {Error}",
            commandLine, id, result.ExitCode, result.StandardOutput.Trim(), result.StandardError.Trim());
        return result.ExitCode;
    }

    /// <summary>
    /// How long the CMS activity may take to report the started container.
    /// The container is created and started by the platform, so the budget
    /// covers the whole boot, not just the API call.
    /// </summary>
    internal TimeSpan CmsStartTimeout { get; set; } = TimeSpan.FromSeconds(120);

    // Stop/delete timing budgets. Mutable internally so tests can shrink them;
    // production uses the defaults.
    internal TimeSpan ShutdownWaitTimeout { get; set; } = TimeSpan.FromSeconds(45);

    internal TimeSpan StoppedPollTimeout { get; set; } = TimeSpan.FromSeconds(30);

    internal TimeSpan TerminatedPollTimeout { get; set; } = TimeSpan.FromSeconds(10);

    internal TimeSpan StoppedPollInterval { get; set; } = TimeSpan.FromMilliseconds(500);

    internal int DeleteMaxAttempts { get; set; } = 5;

    internal TimeSpan DeleteRetryDelay { get; set; } = TimeSpan.FromMilliseconds(500);

    // Guest DHCP discovery timing budgets. Mutable internally so tests can
    // shrink them; production uses the defaults.
    internal TimeSpan DhcpWaitTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Bound for the guest-IP read on the connect path (the sandbox booted long
    /// ago, so DHCP has answered; the window only absorbs transient
    /// guest-command hiccups).
    /// </summary>
    internal TimeSpan ProbeDhcpWaitTimeout { get; set; } = TimeSpan.FromSeconds(3);

    internal TimeSpan DhcpPollInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Settle delays around a TermService stop/start (the container-mode flip needs it).</summary>
    internal TimeSpan TermServiceStopSettle { get; set; } = TimeSpan.FromSeconds(2);

    internal TimeSpan TermServiceStartSettle { get; set; } = TimeSpan.FromSeconds(3);

    public async Task StopAsync(SandboxInstanceId id, CancellationToken cancellationToken = default)
    {
        EnsureElevated();
        var key = id.ToString();

        // Take the held handle out of the registry up front; it is disposed only
        // AFTER the compute system is gone. Teardown is driven by the
        // shutdown/terminate calls below, not by handle counting: the JSON
        // ShouldTerminateOnLastHandleClosed flag is not honoured reliably, so
        // dropping the handle alone used to leave the VM (and its file locks)
        // alive indefinitely.
        _systems.TryRemove(key, out var live);

        try
        {
            await Task.Run(() => StopComputeSystem(key, live, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (live is not null)
            {
                try
                {
                    live.Handle.Dispose();
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Releasing the {Kind} handle for {SandboxId} failed.",
                        live.Adopted ? "compute-system" : "container", key);
                }
            }

            // A checkpoint-restored system holds its handle in the checkpoint
            // service; release it so the system can terminate.
            _checkpoints.Release(key);
        }

        // HNS endpoints outlive their compute system. Only reached once the VM
        // is actually gone (a failed stop throws above), so the endpoint is
        // detached and safe to remove.
        DeleteGuestEndpointQuietly(id);
    }

    /// <summary>
    /// Deterministically stops the sandbox and returns only when the compute
    /// system is gone, so a caller that deletes the storage next does not race
    /// the platform's file handles.
    /// <para>
    /// A container this engine started is owned by its CMS container handle:
    /// releasing the handle is the stop (the platform shuts the container down
    /// and deletes the compute system it created for it). An adopted or
    /// foreign system is stopped the HCS way: a graceful ACPI shutdown first,
    /// a bounded poll for the system to disappear, then an explicit terminate
    /// when the graceful path stalls. Throws when the system survives every
    /// escalation — a survivor must never be reported as stopped.
    /// </para>
    /// </summary>
    private void StopComputeSystem(string key, LiveSystem? live, CancellationToken cancellationToken)
    {
        if (live is { Adopted: false })
        {
            ReleaseContainer(live, key);
        }
        else
        {
            try
            {
                _hcs.Shutdown(key, (uint)ShutdownWaitTimeout.TotalMilliseconds);
            }
            catch (SandboxNotFoundException)
            {
                return; // Already gone.
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Graceful shutdown of {SandboxId} could not be requested; escalating.", key);
            }
        }

        if (WaitUntilGone(key, StoppedPollTimeout, cancellationToken))
        {
            return;
        }

        _logger.LogWarning(
            "Sandbox {SandboxId} did not stop within {TimeoutSeconds}s of the stop request; terminating it.",
            key, StoppedPollTimeout.TotalSeconds);

        try
        {
            _hcs.Terminate(key);
        }
        catch (SandboxNotFoundException)
        {
            // The system vanished between the last poll and the terminate call.
            return;
        }

        if (!WaitUntilGone(key, TerminatedPollTimeout, cancellationToken))
        {
            // Returning normally here would let the caller mark (and persist)
            // the sandbox as stopped while the VM keeps running: the UI would
            // then hide Stop/Disconnect and its storage could be deleted under
            // a live vmwp. Fail loudly instead so the state stays live.
            throw new SandboxBackendException(
                $"Sandbox {key} is still present {TerminatedPollTimeout.TotalSeconds}s after Terminate; " +
                "it refuses to stop. Its state was left unchanged — try stopping it again.",
                0);
        }
    }

    /// <summary>
    /// Releases the CMS container handle, which is what stops a container this
    /// engine started: the platform shuts the container down and deletes the
    /// compute system it created for it.
    /// </summary>
    private void ReleaseContainer(LiveSystem live, string key)
    {
        try
        {
            live.Handle.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Releasing the container of {SandboxId} failed.", key);
        }
    }

    /// <summary>
    /// Polls until the compute system is gone (or reports <c>Stopped</c>), the
    /// timeout elapses, or the caller cancels. A query failure is treated as
    /// "still there" so a transient HCS hiccup does not skip the terminate
    /// escalation.
    /// </summary>
    private bool WaitUntilGone(string key, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            HcsComputeSystemInfo? info;
            var queryFailed = false;
            try
            {
                info = _hcs.Get(key);
            }
            catch (SandboxNotFoundException)
            {
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Querying the state of {SandboxId} failed; assuming it is still present.", key);
                info = null;
                queryFailed = true;
            }

            if (!queryFailed &&
                (info is null || string.Equals(info.State, "Stopped", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            if (DateTime.UtcNow >= deadline)
            {
                return false;
            }

            Thread.Sleep(StoppedPollInterval);
        }
    }

    public Task<SandboxRuntimeInfo?> GetRuntimeAsync(SandboxInstanceId id, CancellationToken cancellationToken = default)
        => GetRuntimeCoreAsync(id, transport: null, cancellationToken);

    public Task<SandboxRuntimeInfo?> GetRuntimeAsync(
        SandboxInstanceId id,
        RdpTransportKind transport,
        CancellationToken cancellationToken = default)
        => GetRuntimeCoreAsync(id, transport, cancellationToken);

    private Task<SandboxRuntimeInfo?> GetRuntimeCoreAsync(
        SandboxInstanceId id,
        RdpTransportKind? transport,
        CancellationToken cancellationToken)
    {
        EnsureElevated();

        // Prefer the runtime captured at start: it carries the real RAIL mode,
        // full-screen flag, title and redirections. A system we did not start in
        // this process can only be described with HCS defaults.
        if (_systems.TryGetValue(id.ToString(), out var live))
        {
            return Task.FromResult<SandboxRuntimeInfo?>(live.Runtime);
        }

        var info = _hcs.Get(id.ToString());
        if (info is null || info.IsStopped)
        {
            return Task.FromResult<SandboxRuntimeInfo?>(null);
        }

        // A cross-process TCP connect must re-probe the listener set up by the
        // starting process. Named-pipe instances never need HNS or guest network
        // probes; besides being unnecessary, those synchronous platform calls can
        // stall state reconciliation and leave the GUI indefinitely "Starting".
        var guestIp = transport is null or RdpTransportKind.Tcp ? ProbeTcpTransport(id) : null;

        return Task.FromResult<SandboxRuntimeInfo?>(new SandboxRuntimeInfo
        {
            SandboxId = id,
            VmId = id.Value,
            Transport = guestIp is not null ? RdpTransportKind.Tcp : RdpTransportKind.NamedPipe,
            IpAddress = guestIp ?? string.Empty,
            IpAddresses = guestIp is not null ? [guestIp] : Array.Empty<string>(),

            // A connecting process that did not start the sandbox (a separate CLI
            // `connect`, the app after a restart) still needs the credential, or the
            // RDP session stops at the guest logon screen. It is deterministic from
            // the sandbox id, so it can be recomputed here.
            UserName = DefaultGuestUser,
            Password = DefaultGuestPassword(id),
        });
    }

    /// <summary>
    /// Reclaims the instance's on-disk footprint: the storage directory (the
    /// differencing child, the VMGS and the crash-dump placeholder) and its
    /// snapshots directory. The instance is expected to be stopped (the storage
    /// is in use otherwise); <see cref="StopAsync"/> only returns once the
    /// compute system is gone, so by this point vmwp has released its handles.
    /// <para>
    /// The storage delete retries on lock/IO errors (teardown is asynchronous
    /// and the last handle release can lag the state change) and, when the
    /// directory still cannot be removed, throws a
    /// <see cref="SandboxBackendException"/> so the failure reaches the caller
    /// instead of leaving a half-deleted sandbox behind silently. The snapshots
    /// directory under the platform tree stays best-effort.
    /// </para>
    /// </summary>
    public async Task DeleteDataAsync(SandboxInstanceId id, CancellationToken cancellationToken = default)
    {
        var key = id.ToString();

        await Task.Run(
            () => DeleteStorageWithRetry(_layout.GetStorageDirectory(key), key, cancellationToken),
            cancellationToken).ConfigureAwait(false);

        DeleteDirectoryQuietly(Path.Combine(_layout.SnapshotsFolder, key), key, "snapshots");
    }

    private void DeleteStorageWithRetry(string directory, string id, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!Directory.Exists(directory))
            {
                return;
            }

            try
            {
                Directory.Delete(directory, recursive: true);
                _logger.LogInformation("Deleted storage directory '{Directory}' for sandbox {SandboxId}.", directory, id);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt >= DeleteMaxAttempts)
                {
                    throw new SandboxBackendException(
                        $"Failed to delete the storage directory '{directory}' for sandbox {id} " +
                        $"after {attempt} attempts; a file in it is still in use. {ex.Message}",
                        ex.HResult,
                        ex);
                }

                _logger.LogDebug(
                    ex,
                    "Deleting storage directory '{Directory}' for sandbox {SandboxId} failed (attempt {Attempt}/{MaxAttempts}); retrying.",
                    directory, id, attempt, DeleteMaxAttempts);
                Thread.Sleep(DeleteRetryDelay);
            }
        }
    }

    private void DeleteDirectoryQuietly(string directory, string id, string kind)
    {
        try
        {
            if (!Directory.Exists(directory))
            {
                return;
            }

            Directory.Delete(directory, recursive: true);
            _logger.LogInformation(
                "Deleted {Kind} directory '{Directory}' for sandbox {SandboxId}.",
                kind, directory, id);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Failed to delete {Kind} directory '{Directory}' for sandbox {SandboxId} (continuing).",
                kind, directory, id);
        }
    }

    /// <summary>
    /// Not supported: a container is created from the platform's runtime
    /// template, so its state cannot be captured into a checkpoint — and a
    /// checkpoint could not be restored into a container either. The engine
    /// reports this instead of producing an artefact that looks persistent but
    /// is not.
    /// </summary>
    public Task<SandboxCheckpoint> SaveCheckpointAsync(
        SandboxInstanceId id,
        string name,
        SandboxCheckpointType type,
        CancellationToken cancellationToken = default)
    {
        EnsureElevated();
        throw new SandboxNotSupportedException(
            "Checkpoints are not supported for a Windows Sandbox container: the container runs the " +
            "platform's runtime template and cannot be captured into a checkpoint that could be " +
            "restored. Use the Windows Sandbox engine for checkpoints.");
    }

    public Task<IReadOnlyList<SandboxCheckpoint>> ListCheckpointsAsync(
        SandboxInstanceId id,
        CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<SandboxCheckpoint>>(Array.Empty<SandboxCheckpoint>());

    /// <summary>
    /// Not supported: restoring a checkpoint creates a compute system directly
    /// (a cold start), and a directly started guest resets during
    /// specialization on this platform.
    /// </summary>
    public Task<Guid> RestoreCheckpointAsync(
        SandboxInstanceId id,
        SandboxCheckpoint checkpoint,
        CancellationToken cancellationToken = default)
    {
        EnsureElevated();
        throw new SandboxNotSupportedException(
            "Restoring a checkpoint is not supported for a Windows Sandbox container: the container is " +
            "created from the platform's runtime template, and the direct HCS start a restore would need " +
            "resets the guest during specialization.");
    }

    private void EnsureElevated()
    {
        if (!_elevation.IsElevated)
        {
            throw new SandboxNotSupportedException(ElevationMessage);
        }
    }

    private void RememberSystem(string key, IDisposable handle, SandboxRuntimeInfo runtime, bool adopted = false)
    {
        var live = new LiveSystem(handle, runtime, adopted);

        // A duplicate id should not occur (HCS rejects it), but never leak the
        // previous handle if it does.
        if (_systems.TryRemove(key, out var stale))
        {
            try
            {
                stale.Handle.Dispose();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Replacing the handle for {SandboxId} failed.", key);
            }
        }

        _systems[key] = live;
    }
}
