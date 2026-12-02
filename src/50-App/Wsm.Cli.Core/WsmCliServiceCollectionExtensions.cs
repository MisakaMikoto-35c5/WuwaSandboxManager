using Microsoft.Extensions.DependencyInjection;
using Wsm.Application;
using Wsm.Container.Images;
using Wsm.Host.Policy;
using Wsm.Localization;
using Wsm.Persistence;
using Wsm.Service.Client;

namespace Wsm.Cli;

/// <summary>
/// Composition used by the CLI control plane: the definition layer, the agent
/// command proxies, image-preparation utilities and localization. No real
/// sandbox engine or container desktop host is registered here; all engine
/// work happens in the tray/Service.
/// </summary>
public static class WsmCliServiceCollectionExtensions
{
    public static IServiceCollection AddWsmCliCore(this IServiceCollection services)
    {
        var dataFolder = UiSettingsStore.Load().ResolveConfigDataFolder();

        services.AddSandboxApplication();
        services.AddAgentSandboxEngines(dataFolder);
        services.AddContainerImageServices();
        services.AddMultiInstancePolicy();
        services.AddWsmLocalization();
        services.AddSingleton<CliApplication>();
        return services;
    }
}
