using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wsm.Connection.RailClient.Internal;
using Wsm.Connection.RdpBase;

namespace Wsm.Connection.RailClient;

/// <summary>
/// Registers the WDAG-style RemoteApp client: one dedicated client process per
/// session, hosting <c>mstscax</c> over the RDPBASE named pipe and presenting
/// each remote application as a free-floating top-level window.
/// </summary>
public static class RailClientServiceCollectionExtensions
{
    public static IServiceCollection AddRailClient(this IServiceCollection services)
    {
        services.AddRdpBase();
        services.TryAddSingleton<IRailClientSessionHost, WinFormsRailClientSessionHost>();
        return services;
    }
}
