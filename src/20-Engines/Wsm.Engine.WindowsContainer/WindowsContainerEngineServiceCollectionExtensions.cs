using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wsm.Engines.Abstractions;
using Wsm.Hcs.Interop;
using Wsm.Hcs.Json.Container;
using Wsm.Hcs.Layout;
using Wsm.Hcs.Network;
using Wsm.Hcs.Process;
using Wsm.Hcs.Storage;
using Wsm.Host.Elevation;
using Wsm.Engine.WindowsContainer.Internal;

namespace Wsm.Engine.WindowsContainer;

/// <summary>
/// Registers the Windows Container (HCS process isolation) engine and its
/// collaborators. <see cref="WindowsContainerEngineOptions"/> is primed from the
/// <c>WSM_CONTAINER_BASE_IMAGE</c> / <c>WindowsContainer__BaseImageLayerPath</c>
/// environment variables so an imported image takes effect without a code path
/// change.
/// </summary>
public static class WindowsContainerEngineServiceCollectionExtensions
{
    public static IServiceCollection AddWindowsContainerEngine(this IServiceCollection services)
    {
        services.AddSandboxEngineAbstractions();
        services.AddHcsInterop();
        services.AddHcsLayout();
        services.AddContainerJson();
        services.AddHcsProcess();
        services.AddHcsStorage();
        services.AddHcsNetwork();
        services.AddElevation();

        services.AddOptions<WindowsContainerEngineOptions>();

        var configuredImage =
            Environment.GetEnvironmentVariable(WindowsContainerEngineOptions.ImageOverrideVariable)
            ?? Environment.GetEnvironmentVariable("WindowsContainer__BaseImageLayerPath");
        if (!string.IsNullOrWhiteSpace(configuredImage))
        {
            services.Configure<WindowsContainerEngineOptions>(
                options => options.BaseImageLayerPath = configuredImage);
        }

        services.TryAddSingleton<IHostOsInfoProvider, RegistryHostOsInfoProvider>();
        services.TryAddSingleton<IContainerImageCatalog, FileSystemContainerImageCatalog>();
        services.TryAddSingleton<IContainerIsolationPolicy, ContainerIsolationPolicy>();

        // One engine instance serves both interfaces: the container desktop
        // channel resolves IContainerFileSystemAccess to materialise its agent.
        services.TryAddSingleton<WindowsContainerEngine>();
        services.AddSingleton<ISandboxEngine>(provider => provider.GetRequiredService<WindowsContainerEngine>());
        services.TryAddSingleton<IContainerFileSystemAccess>(provider => provider.GetRequiredService<WindowsContainerEngine>());
        return services;
    }
}
