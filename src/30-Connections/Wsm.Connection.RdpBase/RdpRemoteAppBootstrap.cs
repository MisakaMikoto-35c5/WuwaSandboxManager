using System.Runtime.InteropServices;

namespace Wsm.Connection.RdpBase;

/// <summary>
/// The RemoteApp (RAIL) bootstrap both RemoteApp hosts apply to the
/// <c>mstscax</c> control before they connect: the client switches into RAIL
/// mode, names the program to start and asks the guest for the
/// <c>rdpinit.exe</c> session shell that serves the RAIL channel.
/// <para>
/// Both hosts share this one implementation, so they also share its failure
/// semantics: the RAIL configuration is required, and a write that fails aborts
/// the session instead of degrading it into a desktop session. The exception
/// is propagated to the caller, which surfaces it.
/// </para>
/// </summary>
public static class RdpRemoteAppBootstrap
{
    /// <summary>
    /// The session shell a RemoteApp connection requests: the
    /// <c>alternate shell:s:rdpinit.exe</c> of a published-application
    /// <c>.rdp</c>, i.e. the guest's "RemoteApp Logon Application" that serves
    /// the RAIL channel and launches the requested program.
    /// </summary>
    public const string RemoteAppSessionShell = "rdpinit.exe";

    /// <summary>
    /// Writes the RemoteApp (RAIL) bootstrap into <paramref name="settings"/>.
    /// </summary>
    /// <param name="settings">The sink the settings are written to.</param>
    /// <param name="program">The program the guest is asked to start.</param>
    /// <param name="arguments">The command line of the program, if any.</param>
    /// <param name="applicationName">The display name the guest shows, if any.</param>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="program"/> is empty: a RemoteApp session must name the
    /// program to start, because the guest publishes no application list.
    /// </exception>
    /// <exception cref="COMException">
    /// The control refused one of the required settings. The session is
    /// aborted; a RemoteApp session without the program and the session shell
    /// would silently become a desktop session.
    /// </exception>
    public static void Apply(
        IRdpRemoteAppSettings settings,
        string program,
        string? arguments,
        string? applicationName = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (string.IsNullOrWhiteSpace(program))
        {
            throw new InvalidOperationException(
                "A RemoteApp (RAIL) session must name the program to start; the guest publishes no application list.");
        }

        settings.RemoteProgramMode = true;

        if (!string.IsNullOrWhiteSpace(applicationName))
        {
            settings.RemoteApplicationName = applicationName;
        }

        settings.RemoteApplicationProgram = program;

        if (!string.IsNullOrWhiteSpace(arguments))
        {
            settings.RemoteApplicationArgs = arguments;
        }

        // Required: the guest's session shell becomes rdpinit.exe (the "RemoteApp
        // Logon Application"), which serves the RAIL channel and launches the
        // program named above. Without it the guest runs a normal desktop
        // session and the RAIL exec order has no server-side listener.
        settings.StartProgram = RemoteAppSessionShell;
    }

    /// <summary>
    /// Drops the RemoteApp (RAIL) configuration of a previous session, so a
    /// reused control does not ask the guest for the RemoteApp session shell
    /// of a session that is no longer a RemoteApp one.
    /// </summary>
    public static void Clear(IRdpRemoteAppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        settings.StartProgram = string.Empty;
        settings.RemoteProgramMode = false;
    }
}
