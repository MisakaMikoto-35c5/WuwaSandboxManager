using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wsm.Hcs.Interop.Internal;

namespace Wsm.Hcs.Interop;

/// <summary>
/// Registers the HCS interop surface over <c>computecore.dll</c> /
/// <c>cmclient.dll</c>.
/// </summary>
public static class HcsInteropServiceCollectionExtensions
{
    public static IServiceCollection AddHcsInterop(this IServiceCollection services)
    {
        services.TryAddSingleton<IHcsClient, HcsClient>();
        services.TryAddSingleton<ICmsClient, CmsClient>();
        return services;
    }
}
