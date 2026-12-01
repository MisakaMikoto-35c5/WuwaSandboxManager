using Microsoft.Extensions.DependencyInjection;
using Wsm.Application;
using Wsm.Connection.ContainerDesktop;
using Wsm.Engine.Hcs;
using Wsm.Engine.WindowsContainer;
using Wsm.Engine.WindowsSandbox;
using Wsm.Localization;
using Wsm.Service.Client;

namespace Wsm.Cli;

/// <summary>
/// Composition used by the console host: the application layer, all three
/// engines, the agent client, the container desktop channel and the non-UI
/// localization resource.
/// </summary>
public static class WsmCliServiceCollectionExtensions
{
    public static IServiceCollection AddWsmCliCore(this IServiceCollection services)
    {
        services.AddSandboxApplication();
        services.AddHcsEngine();
        services.AddWindowsSandboxEngine();
        services.AddWindowsContainerEngine();
        services.AddContainerDesktop();
        services.AddWsmServiceClient();
        services.AddWsmLocalization();
        services.AddSingleton<CliApplication>();
        return services;
    }
}
