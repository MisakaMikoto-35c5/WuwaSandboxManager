namespace Wsm.Connection.RdpBase;

/// <summary>
/// The RemoteApp (RAIL) settings an RDP session writes into the
/// <c>mstscax</c> ActiveX control.
/// <para>
/// The control exposes the RAIL program and its arguments write-only
/// (<c>IMsRdpRemoteProgram.put_RemoteApplicationProgram</c>), so what was
/// written cannot be read back from the control. Routing every write through
/// this contract keeps the two RemoteApp hosts — the WDAG-style rail client
/// and the shared <c>mstscax</c> host — on one implementation, and lets a test
/// observe exactly which values were handed to the control.
/// </para>
/// <para>
/// Settings are written before the connection. Once the interactive session is
/// ready, <see cref="ServerStartProgram"/> launches the application through the
/// RAIL channel.
/// </para>
/// </summary>
public interface IRdpRemoteAppSettings
{
    /// <summary>Switches the client into RemoteApp (RAIL) mode.</summary>
    bool RemoteProgramMode { set; }

    /// <summary>The application display name the guest shows for the session.</summary>
    string RemoteApplicationName { set; }

    /// <summary>The program the guest is asked to start.</summary>
    string RemoteApplicationProgram { set; }

    /// <summary>The command line of <see cref="RemoteApplicationProgram"/>.</summary>
    string RemoteApplicationArgs { set; }

    /// <summary>The optional alternate-shell value; the RAIL client clears it.</summary>
    string StartProgram { set; }

    /// <summary>Starts a program through the RDP RemoteApp channel.</summary>
    void ServerStartProgram(string program, string arguments);
}
