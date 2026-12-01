using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wsm.Host.Elevation.Internal;

namespace Wsm.Host.Elevation;

/// <summary>Registers elevation detection and UAC relaunch.</summary>
public static class ElevationServiceCollectionExtensions
{
    public static IServiceCollection AddElevation(this IServiceCollection services)
    {
        services.TryAddSingleton<IElevationService, ElevationService>();
        return services;
    }
}
