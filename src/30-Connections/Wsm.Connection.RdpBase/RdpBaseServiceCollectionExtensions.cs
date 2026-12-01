using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wsm.Connection.RdpBase.Internal;

namespace Wsm.Connection.RdpBase;

/// <summary>Registers the RDPBASE named-pipe connector factory.</summary>
public static class RdpBaseServiceCollectionExtensions
{
    public static IServiceCollection AddRdpBase(this IServiceCollection services)
    {
        services.TryAddSingleton<IRdpBaseConnectorFactory, RdpBaseConnectorFactory>();
        return services;
    }
}
