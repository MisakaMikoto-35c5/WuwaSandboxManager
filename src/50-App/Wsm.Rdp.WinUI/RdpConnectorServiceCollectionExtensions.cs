using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wsm.Application;
using Wsm.Connection.RdpBase;
using Wsm.Engine.Hcs;
using Wsm.Engine.WindowsContainer;
using Wsm.Engine.WindowsSandbox;
using Wsm.Localization;

namespace Wsm.Rdp.WinUI;

/// <summary>
/// Composition for the WinUI 3 RDP connector host: the application layer (for
/// the toolbar's lifecycle controls), all engines, the RDPBASE connector factory
/// and the non-UI localization resource.
/// </summary>
public static class RdpConnectorServiceCollectionExtensions
{
    public static IServiceCollection AddRdpConnectorServices(this IServiceCollection services)
    {
        services.AddLogging(builder => builder
            .AddConsole()
            .SetMinimumLevel(LogLevel.Warning));

        services.AddSandboxApplication();
        services.AddHcsEngine();
        services.AddWindowsSandboxEngine();
        services.AddWindowsContainerEngine();
        services.AddRdpBase();
        services.AddWsmLocalization();
        return services;
    }
}
