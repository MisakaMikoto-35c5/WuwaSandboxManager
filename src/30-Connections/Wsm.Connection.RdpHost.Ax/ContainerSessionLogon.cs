using Wsm.Connection.RdpHost;

namespace Wsm.Connection.RdpHost.Ax;

internal static class ContainerSessionLogon
{
    public static async Task ReleaseAsync(RdpSessionRequest request, Func<Guid, Task> release)
    {
        if (request.ReleaseContainerSessionAfterLogon)
        {
            await release(request.VmId);
        }
    }
}
