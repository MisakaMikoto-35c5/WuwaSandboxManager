using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wsm.Hcs.Interop;
using Wsm.Hcs.Layout;
using Wsm.Hcs.Storage.Internal;

namespace Wsm.Hcs.Storage;

/// <summary>
/// Registers the HCS user-data storage capability: virtual disks, WCOW layers,
/// image import/customization and the per-sandbox storage provisioner.
/// </summary>
public static class HcsStorageServiceCollectionExtensions
{
    public static IServiceCollection AddHcsStorage(this IServiceCollection services)
    {
        services.AddHcsInterop();
        services.AddHcsLayout();
        services.TryAddSingleton<IVirtualDiskFactory, VirtualDiskFactory>();
        services.TryAddSingleton<IWcowLayerService, WcowLayerService>();
        services.TryAddSingleton<IContainerImageImporter, ContainerImageImporter>();
        services.TryAddSingleton<IContainerImageCustomizer, ContainerImageCustomizer>();
        services.TryAddSingleton<ISandboxStorageProvisioner, SandboxStorageProvisioner>();
        return services;
    }
}
