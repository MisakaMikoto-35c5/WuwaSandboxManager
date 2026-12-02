using Wsm.Domain.ValueObjects;
using Wsm.Engines.Abstractions;

namespace Wsm.Service.Client;

/// <summary>
/// Control-plane client for the per-session tray proxy
/// (<c>\\.\pipe\wsm-agent-user-&lt;session&gt;</c>) via gRPC. The tray forwards to
/// the WsmAgent service or to its own owner host; the control plane never dials
/// the engine pipe directly. Failures surface as <c>Wsm.Domain</c> exceptions.
/// </summary>
public interface IWsmServiceClient
{
    /// <summary>Lists the ids of the sandboxes known to the service.</summary>
    Task<IReadOnlyList<Guid>> EnumerateAsync(CancellationToken ct = default);

    /// <summary>Lists the running sandbox ids served by one engine on the service.</summary>
    Task<IReadOnlyList<Guid>> EnumerateByEngineAsync(SandboxEngineKind engine, CancellationToken ct = default)
        => EnumerateAsync(ct);

    /// <summary>Starts the sandbox <paramref name="id"/> and returns its live runtime.</summary>
    Task<SandboxRuntimeInfo> StartAsync(Guid id, SandboxConnectionMode mode, CancellationToken ct = default);

    /// <summary>Stops the sandbox <paramref name="id"/>. Already-stopped instances are ignored.</summary>
    Task StopAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// Returns the live runtime for <paramref name="id"/>. Returns <c>null</c> when
    /// the instance exists but is not currently running; a missing instance surfaces
    /// as <see cref="Wsm.Domain.Exceptions.SandboxNotFoundException"/>.
    /// </summary>
    Task<SandboxRuntimeInfo?> GetRuntimeAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// Server-side pre-connect preparation: the service reclaims any orphaned
    /// guest sessions and returns the engine-backed live runtime, which the caller
    /// then uses to establish the RDP session itself. A not-running instance
    /// surfaces as <see cref="Wsm.Domain.Exceptions.SandboxDomainException"/>; a
    /// missing instance surfaces as
    /// <see cref="Wsm.Domain.Exceptions.SandboxNotFoundException"/>.
    /// </summary>
    /// <param name="mode">
    /// The connection mode the caller is about to establish. The service needs it
    /// because it owns the guest: a RemoteApp prepare replaces the guest's
    /// still-connected session (the single-session guest refuses a RAIL logon
    /// while another session exists) and opens the guest's RemoteApp surface,
    /// while a full-desktop prepare leaves both alone.
    /// </param>
    Task<SandboxRuntimeInfo> PrepareConnectAsync(Guid id, SandboxConnectionMode mode, CancellationToken ct = default);

    /// <summary>Runs <paramref name="commandLine"/> in the guest and returns its result.</summary>
    Task<GuestCommandResult> ExecuteAsync(Guid id, string commandLine, CancellationToken ct = default);

    /// <summary>Shares <paramref name="folder"/> into the sandbox <paramref name="id"/>.</summary>
    Task MapFolderAsync(Guid id, MappedFolder folder, CancellationToken ct = default);

    /// <summary>Returns the guest IP addresses for <paramref name="id"/>.</summary>
    Task<IReadOnlyList<string>> GetIpAddressesAsync(Guid id, CancellationToken ct = default);

    /// <summary>Saves an engine checkpoint for <paramref name="id"/>.</summary>
    Task<SandboxCheckpoint> SaveCheckpointAsync(
        Guid id, string name, SandboxCheckpointType type, CancellationToken ct = default)
        => Task.FromException<SandboxCheckpoint>(new NotSupportedException("Checkpoints require the WSM agent."));

    /// <summary>Lists the engine checkpoints of <paramref name="id"/>.</summary>
    Task<IReadOnlyList<SandboxCheckpoint>> ListCheckpointsAsync(Guid id, CancellationToken ct = default)
        => Task.FromException<IReadOnlyList<SandboxCheckpoint>>(
            new NotSupportedException("Checkpoints require the WSM agent."));

    /// <summary>Restores a checkpoint and returns the resulting VM id (or <see cref="Guid.Empty"/>).</summary>
    Task<Guid> RestoreCheckpointAsync(Guid id, Guid checkpointId, CancellationToken ct = default)
        => Task.FromException<Guid>(new NotSupportedException("Checkpoints require the WSM agent."));

    /// <summary>Reclaims the on-disk data owned by the instance's engine.</summary>
    Task DeleteDataAsync(Guid id, CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>
    /// Starts the container desktop channel for a process-isolated container (or
    /// adopts the live one) and reports its status. The channel runs in the agent
    /// process, which owns the container; the caller presents the desktop itself
    /// by launching a viewer on <see cref="Wsm.Service.Contracts.ContainerDesktopStatus.FramePath"/>
    /// unless <paramref name="present"/> asks the agent to present it into the
    /// interactive session.
    /// </summary>
    /// <param name="id">The sandbox whose desktop to start.</param>
    /// <param name="provider">Optional explicit provider id override (e.g. <c>window-mirror</c>).</param>
    /// <param name="kind">Optional kind override; <c>null</c> = the recipe decides.</param>
    /// <param name="present">Present the desktop into the interactive session immediately.</param>
    Task<Wsm.Service.Contracts.ContainerDesktopStatus> StartDesktopAsync(
        Guid id, string? provider = null, ContainerDesktopKind? kind = null, bool present = false, CancellationToken ct = default);

    /// <summary>Stops the container desktop channel for <paramref name="id"/>; no live channel is a no-op.</summary>
    Task StopDesktopAsync(Guid id, CancellationToken ct = default);

    /// <summary>Reports the container desktop channel's status without changing it.</summary>
    Task<Wsm.Service.Contracts.ContainerDesktopStatus> GetDesktopStatusAsync(Guid id, CancellationToken ct = default);

    /// <summary>Lists the desktop provider ids the agent can start.</summary>
    Task<IReadOnlyList<string>> ListDesktopProvidersAsync(CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

    /// <summary>Adopts a raw container compute system for the desktop channel.</summary>
    Task<Wsm.Service.Contracts.ContainerDesktopStatus> AttachDesktopAsync(
        string computeSystemId, string containerRoot, CancellationToken ct = default)
        => Task.FromException<Wsm.Service.Contracts.ContainerDesktopStatus>(
            new NotSupportedException("Raw desktop attach requires the WSM agent."));

    /// <summary>Stops the desktop channel of an adopted raw container.</summary>
    Task StopAttachedDesktopAsync(
        string computeSystemId, string containerRoot, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Sends a command to a live container desktop channel.</summary>
    Task SendDesktopInputAsync(Guid id, string command, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>
    /// Cheap availability probe: attempts a trivial RPC with a short timeout.
    /// Any failure (including no service listening) returns <c>false</c>; never throws.
    /// </summary>
    Task<bool> IsAvailableAsync(CancellationToken ct = default);

    /// <summary>
    /// Asks the agent to shut down (for stopping a standalone console agent; an
    /// SCM-installed service is stopped through the Service Control Manager).
    /// A transport failure right after the reply — the agent exiting — is
    /// treated as success.
    /// </summary>
    Task ShutdownAsync(CancellationToken ct = default);

    /// <summary>
    /// Probes the per-session tray proxy and, when it is absent, starts the tray
    /// (proxy-only when the service is installed, otherwise the owner tray) and
    /// waits for its pipe. Returns true when the proxy answers afterwards. Never
    /// throws.
    /// </summary>
    Task<bool> EnsureAvailableAsync(string? dataFolder = null, CancellationToken ct = default);
}
