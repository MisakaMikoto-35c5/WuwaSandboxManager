using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wsm.Application;
using Wsm.Connection.RemoteApp;
using Wsm.Container.Images;
using Wsm.Hcs.Layout;
using Wsm.Host.Policy;
using Wsm.Localization;
using Wsm.Persistence;
using Wsm.Service.Client;
using Wsm.Ui.WinUI.Localization;

namespace Wsm.Ui.WinUI;

/// <summary>
/// Composition for the WinUI 3 control plane. It registers only the application
/// definition layer, the agent command proxies and image-preparation utilities;
/// no real sandbox engine and no container desktop host live in this process.
/// </summary>
public static class WinUiServiceCollectionExtensions
{
    public static IServiceCollection AddWinUiServices(this IServiceCollection services)
    {
        services.AddLogging(builder => builder
            .AddConsole()
            .SetMinimumLevel(LogLevel.Warning));

        var settings = UiSettingsStore.Load();
        var configDataFolder = settings.ResolveConfigDataFolder();

        services.AddSandboxApplication();
        services.AddAgentSandboxEngines(configDataFolder);
        services.AddContainerImageServices();
        services.AddMultiInstancePolicy();
        services.AddRemoteApp();
        services.AddWsmLocalization();
        services.AddSingleton<IAppLocalizer, AppLocalizer>();

        // Definitions are read/written locally; the engine/VM host reads the same
        // folder through its own --data argument. The HCS layout option is kept
        // for the control plane's image-preparation policy.
        services.Configure<SandboxPersistenceOptions>(options => options.ConfigDataFolder = configDataFolder);
        services.Configure<HcsHostLayoutOptions>(options => options.SandboxDataFolder = configDataFolder);

        // The process-isolation base image (an imported Windows Server layer).
        // Kept in the environment too so the image policy agrees even before the
        // options bind.
        if (!string.IsNullOrWhiteSpace(settings.ContainerBaseImagePath))
        {
            services.Configure<WindowsContainerEngineOptions>(options =>
                options.BaseImageLayerPath = settings.ContainerBaseImagePath);
            Environment.SetEnvironmentVariable(
                WindowsContainerEngineOptions.ImageOverrideVariable, settings.ContainerBaseImagePath);
        }

        return services;
    }
}
