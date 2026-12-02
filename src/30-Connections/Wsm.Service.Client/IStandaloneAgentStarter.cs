namespace Wsm.Service.Client;

/// <summary>
/// Ensures the per-session user-mode tray/proxy exists. With a service installed
/// it starts a <c>--proxy-only</c> tray; otherwise it starts the owner tray
/// (<c>--user</c>), which self-elevates and hosts the engines when no service is
/// installed. Control-plane clients never start a local engine themselves.
/// </summary>
public interface IStandaloneAgentStarter
{
    /// <summary>
    /// Probes the tray and, when it is absent, spawns it and waits for the user
    /// proxy pipe to come up. Returns true when the proxy answers afterwards. Spawning is attempted at most once per process (a failed
    /// attempt is not retried); a non-elevated caller never spawns (the agent
    /// could not drive HCS anyway). Never throws.
    /// </summary>
    /// <param name="probe">The availability probe (typically the service client's own).</param>
    /// <param name="dataFolder">Optional <c>--data</c> folder override for the agent.</param>
    Task<bool> EnsureRunningAsync(
        Func<CancellationToken, Task<bool>> probe,
        string? dataFolder,
        CancellationToken ct = default);
}
