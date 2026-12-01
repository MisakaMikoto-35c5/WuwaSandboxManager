using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wsm.Application;
using Wsm.Connection.ContainerDesktop;
using Wsm.Connection.RemoteApp;
using Wsm.Engine.Hcs;
using Wsm.Engine.WindowsContainer;
using Wsm.Engine.WindowsSandbox;
using Wsm.Hcs.Layout;
using Wsm.Localization;
using Wsm.Persistence;
using Wsm.Service.Client;
using Wsm.Ui.WinUI.Localization;

namespace Wsm.Ui.WinUI;

/// <summary>
/// Composition for the WinUI 3 host. Everything is registered through the
/// standard <see cref="IServiceCollection"/>; there is no module discovery or
/// convention-based registration.
/// </summary>
public static class WinUiServiceCollectionExtensions
{
    public static IServiceCollection AddWinUiServices(this IServiceCollection services)
    {
        services.AddLogging(builder => builder
            .AddConsole()
            .SetMinimumLevel(LogLevel.Warning));

        services.AddSandboxApplication();
        services.AddHcsEngine();
        services.AddWindowsSandboxEngine();
        services.AddWindowsContainerEngine();
        services.AddWsmServiceClient();
        services.AddContainerDesktop();
        services.AddRemoteApp();
        services.AddWsmLocalization();
        services.AddSingleton<IAppLocalizer, AppLocalizer>();

        // Resolve the config & data folder once, at startup, from the persisted
        // user settings, then point both persistence and the HCS layout at it. A
        // change persisted from the settings dialog takes effect after a relaunch.
        var settings = UiSettingsStore.Load();
        var configDataFolder = settings.ResolveConfigDataFolder();
        services.Configure<SandboxPersistenceOptions>(options => options.ConfigDataFolder = configDataFolder);
        services.Configure<HcsHostLayoutOptions>(options => options.SandboxDataFolder = configDataFolder);

        // The process-isolation engine's base image (an imported Windows Server
        // layer). Kept in the environment too so the engine and the isolation
        // policy agree even before the options bind.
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
