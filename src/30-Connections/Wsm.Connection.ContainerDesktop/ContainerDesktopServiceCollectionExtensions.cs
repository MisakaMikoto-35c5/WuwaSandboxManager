using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wsm.Connection.ContainerDesktop.Internal;
using Wsm.Engines.Abstractions;

namespace Wsm.Connection.ContainerDesktop;

/// <summary>
/// Registers the container desktop channel: the provider registry plus the
/// built-in providers (<c>frame-buffer</c> and <c>window-mirror</c>). The set of
/// providers is the replaceable surface of the feature, so registration is one
/// explicit list rather than assembly scanning.
/// </summary>
public static class ContainerDesktopServiceCollectionExtensions
{
    public static IServiceCollection AddContainerDesktop(this IServiceCollection services)
    {
        services.AddSandboxEngineAbstractions();
        services.AddOptions<ContainerDesktopOptions>();

        services.TryAddSingleton<FrameBufferDesktopProvider>();
        services.AddSingleton<IContainerDesktopProvider>(provider => provider.GetRequiredService<FrameBufferDesktopProvider>());
        services.AddSingleton<IContainerDesktopRootStop>(provider => provider.GetRequiredService<FrameBufferDesktopProvider>());

        services.TryAddSingleton<WindowMirrorDesktopProvider>();
        services.AddSingleton<IContainerDesktopProvider>(provider => provider.GetRequiredService<WindowMirrorDesktopProvider>());
        services.AddSingleton<IContainerDesktopRootStop>(provider => provider.GetRequiredService<WindowMirrorDesktopProvider>());

        services.TryAddSingleton<ISessionProcessLauncher, SessionProcessLauncher>();
        services.TryAddSingleton<IContainerDesktopProviderRegistry, ContainerDesktopProviderRegistry>();
        services.TryAddSingleton<IContainerDesktopHost, ContainerDesktopHost>();
        return services;
    }
}
