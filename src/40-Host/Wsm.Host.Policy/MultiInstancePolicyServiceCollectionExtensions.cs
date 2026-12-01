using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wsm.Host.Elevation;
using Wsm.Host.Policy.Internal;

namespace Wsm.Host.Policy;

/// <summary>Registers the multi-instance policy reader/toggle.</summary>
public static class MultiInstancePolicyServiceCollectionExtensions
{
    public static IServiceCollection AddMultiInstancePolicy(this IServiceCollection services)
    {
        services.AddElevation();
        services.TryAddSingleton<IMultiInstancePolicy, MultiInstancePolicy>();
        return services;
    }
}
