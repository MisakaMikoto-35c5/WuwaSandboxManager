namespace Wsm.Service.Contracts;

/// <summary>
/// Named pipes used by the WSM agent. The control plane never opens
/// <see cref="Service"/> directly: it connects to its per-session
/// <see cref="User"/> proxy, which forwards to the service (or to the owner
/// host when no service is installed).
/// </summary>
public static class WsmAgentPipes
{
    /// <summary>The service/owner-host engine pipe.</summary>
    public const string Service = "wsm-agent";

    /// <summary>The per-session tray proxy pipe the control plane connects to.</summary>
    public static string User(int sessionId) => $"wsm-agent-user-{sessionId}";
}

/// <summary>Names shared by the installer, CLI, service host and tests.</summary>
public static class WsmAgentService
{
    /// <summary>The Windows service name installed by the product.</summary>
    public const string Name = "WsmAgent";
}
