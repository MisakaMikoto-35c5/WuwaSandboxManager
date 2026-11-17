using AxMSTSCLib;
using Wsm.Connection.RdpBase;

namespace Wsm.Connection.RailClient.Internal;

/// <summary>
/// Writes the RemoteApp (RAIL) settings into the <c>mstscax</c> ActiveX
/// control the rail client hosts.
/// <para>
/// The RAIL program and its arguments are write-only properties of the COM
/// control, so this sink is the only place that talks to them; a test can
/// substitute its own sink to observe what a session asks the guest for.
/// </para>
/// </summary>
internal sealed class AxRailRemoteAppSettings : IRdpRemoteAppSettings
{
    private readonly AxMsRdpClient10NotSafeForScripting _client;

    public AxRailRemoteAppSettings(AxMsRdpClient10NotSafeForScripting client)
    {
        _client = client;
    }

    public bool RemoteProgramMode
    {
        set => _client.RemoteProgram3.RemoteProgramMode = value;
    }

    public string RemoteApplicationName
    {
        set => _client.RemoteProgram3.RemoteApplicationName = value;
    }

    public string RemoteApplicationProgram
    {
        set => _client.RemoteProgram3.RemoteApplicationProgram = value;
    }

    public string RemoteApplicationArgs
    {
        set => _client.RemoteProgram3.RemoteApplicationArgs = value;
    }

    public string StartProgram
    {
        set => _client.SecuredSettings3.StartProgram = value;
    }

    public void ServerStartProgram(string program, string arguments) =>
        _client.RemoteProgram3.ServerStartProgram(program, string.Empty, string.Empty, false, arguments, false);
}
