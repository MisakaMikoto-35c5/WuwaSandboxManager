using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wsm.Hcs.Json.Container.Internal;

namespace Wsm.Hcs.Json.Container;

/// <summary>Registers the Windows Container HCS JSON builder.</summary>
public static class ContainerJsonServiceCollectionExtensions
{
    public static IServiceCollection AddContainerJson(this IServiceCollection services)
    {
        services.TryAddTransient<IContainerJsonBuilder, ContainerJsonBuilder>();
        return services;
    }
}
