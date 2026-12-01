using Wsm.Domain.ValueObjects;

namespace Wsm.Application;

/// <summary>
/// Opens the user-visible session for a running sandbox. This is an application
/// port: the application layer only knows that a session can be presented; the
/// concrete connector (WPF / WinUI 3 / RAIL, or a process-forwarding bridge in
/// the Native AOT CLI) is composed by the host.
/// </summary>
public interface ISessionLauncher
{
    Task LaunchAsync(
        SandboxInstanceId id,
        SandboxRuntimeInfo runtime,
        SandboxConnectionMode mode,
        SandboxEngineKind engineKind,
        string? remoteAppProgram = null,
        string? remoteAppArguments = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Ends every open presentation session (graceful client disconnect, not a
    /// process kill). Called before a sandbox is stopped so a session host with
    /// auto-reconnect cannot hold the guest session — or reconnect into it —
    /// while the compute system is shutting down.
    /// </summary>
    void CloseAll();
}
