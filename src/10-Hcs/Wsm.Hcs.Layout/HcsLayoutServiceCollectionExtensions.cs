using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wsm.Hcs.Layout.Internal;

namespace Wsm.Hcs.Layout;

/// <summary>
/// Registers the HCS host layout capability (on-disk container layout, base OS
/// image layer and elevation-aware paths).
/// </summary>
public static class HcsLayoutServiceCollectionExtensions
{
    public static IServiceCollection AddHcsLayout(this IServiceCollection services)
    {
        services.AddOptions<HcsHostLayoutOptions>();
        services.TryAddSingleton<IHcsHostLayout, HcsHostLayout>();
        return services;
    }
}
