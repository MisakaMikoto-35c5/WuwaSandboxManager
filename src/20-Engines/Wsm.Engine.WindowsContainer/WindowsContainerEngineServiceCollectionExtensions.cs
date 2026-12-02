using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wsm.Container.Images;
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
/// collaborators. Image options/catalog/isolation policy are shared with the
/// control plane through <see cref="ContainerImageServiceCollectionExtensions"/>.
/// </summary>
public static class WindowsContainerEngineServiceCollectionExtensions
{
    public static IServiceCollection AddWindowsContainerEngine(this IServiceCollection services)
    {
        services.AddSandboxEngineAbstractions();
        services.AddContainerImageServices();
        services.AddHcsInterop();
        services.AddHcsLayout();
        services.AddContainerJson();
        services.AddHcsProcess();
        services.AddHcsStorage();
        services.AddHcsNetwork();
        services.AddElevation();

        // One engine instance serves both interfaces: the container desktop
        // channel resolves IContainerFileSystemAccess to materialise its agent.
        services.TryAddSingleton<WindowsContainerEngine>();
        services.AddSingleton<ISandboxEngine>(provider => provider.GetRequiredService<WindowsContainerEngine>());
        services.TryAddSingleton<IContainerFileSystemAccess>(provider => provider.GetRequiredService<WindowsContainerEngine>());
        return services;
    }
}
