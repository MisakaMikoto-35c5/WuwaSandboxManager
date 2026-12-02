using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wsm.Container.Images.Internal;
using Wsm.Hcs.Layout;
using Wsm.Hcs.Storage;
using Wsm.Host.Elevation;

namespace Wsm.Container.Images;

/// <summary>
/// Registers the control-plane-safe container image services: the image catalog,
/// the isolation policy and the storage/layer modules they read. No
/// <c>ISandboxEngine</c> is registered here, so a WinUI/CLI host built with this
/// extension cannot host or start a VM.
/// </summary>
public static class ContainerImageServiceCollectionExtensions
{
    public static IServiceCollection AddContainerImageServices(this IServiceCollection services)
    {
        services.AddHcsStorage();
        services.AddHcsLayout();
        services.AddElevation();
        services.AddOptions<WindowsContainerEngineOptions>();

        services.TryAddSingleton<IHostOsInfoProvider, RegistryHostOsInfoProvider>();
        services.TryAddSingleton<IContainerImageCatalog, FileSystemContainerImageCatalog>();
        services.TryAddSingleton<IContainerIsolationPolicy, ContainerIsolationPolicy>();

        var configuredImage =
            Environment.GetEnvironmentVariable(WindowsContainerEngineOptions.ImageOverrideVariable)
            ?? Environment.GetEnvironmentVariable("WindowsContainer__BaseImageLayerPath");
        if (!string.IsNullOrWhiteSpace(configuredImage))
        {
            services.Configure<WindowsContainerEngineOptions>(
                options => options.BaseImageLayerPath = configuredImage);
        }

        return services;
    }
}
