using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wsm.Hcs.Network.Internal;

namespace Wsm.Hcs.Network;

/// <summary>Registers the HNS networking capability.</summary>
public static class HcsNetworkServiceCollectionExtensions
{
    public static IServiceCollection AddHcsNetwork(this IServiceCollection services)
    {
        services.TryAddSingleton<IHnsNetworkService, HnsNetworkService>();
        return services;
    }
}
