namespace Wsm.Service.Host.Internal;

/// <summary>How this process was asked to run.</summary>
public enum AgentMode
{
    /// <summary>SCM Windows service: owner host + per-session tray launcher.</summary>
    Service,

    /// <summary>Foreground owner host (development, diagnostics, wsm service run).</summary>
    Console,

    /// <summary>User-mode tray; resolves owner vs proxy at runtime.</summary>
    User,
}

/// <summary>Command-line mode selection for the shared service/tray binary.</summary>
public static class AgentModeSelector
{
    /// <summary>
    /// Selects the mode. <c>--console</c> and <c>--user</c> are explicit; a bare
    /// SCM launch is <see cref="AgentMode.Service"/>; a bare interactive launch is
    /// <see cref="AgentMode.User"/> so the same binary can be used as the
    /// user-mode owner/tray without a service installation.
    /// </summary>
    public static AgentMode Select(IReadOnlyList<string> args, bool userInteractive)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (HasFlag(args, "--console"))
        {
            return AgentMode.Console;
        }

        if (HasFlag(args, "--user"))
        {
            return AgentMode.User;
        }

        if (HasFlag(args, "--service"))
        {
            return AgentMode.Service;
        }

        return userInteractive ? AgentMode.User : AgentMode.Service;
    }

    /// <summary>True when the raw arguments contain <paramref name="flag"/>.</summary>
    public static bool HasFlag(IReadOnlyList<string> args, string flag)
        => args.Any(argument => string.Equals(argument, flag, StringComparison.OrdinalIgnoreCase));
}
