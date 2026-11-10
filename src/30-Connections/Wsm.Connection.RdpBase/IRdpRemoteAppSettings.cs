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
/// Every member is required configuration: a RemoteApp session without the
/// program and the <c>rdpinit.exe</c> session shell runs a plain desktop
/// session, and the RAIL exec order has no server-side listener. A failed
/// write is therefore fatal for the session and must surface, not be swallowed.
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

    /// <summary>The session shell the guest is asked to serve.</summary>
    string StartProgram { set; }
}
