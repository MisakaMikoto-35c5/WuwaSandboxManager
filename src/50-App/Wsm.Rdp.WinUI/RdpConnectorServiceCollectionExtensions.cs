using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wsm.Application;
using Wsm.Connection.RdpBase;
using Wsm.Localization;
using Wsm.Service.Client;

namespace Wsm.Rdp.WinUI;

/// <summary>
/// Composition for the WinUI 3 RDP connector host. The connector only presents
/// the session and drives lifecycle commands; VM hosting lives in the WSM agent,
/// so this host composes the agent command proxies instead of real engines.
/// </summary>
public static class RdpConnectorServiceCollectionExtensions
{
    public static IServiceCollection AddRdpConnectorServices(this IServiceCollection services)
    {
        services.AddLogging(builder => builder
            .AddConsole()
            .SetMinimumLevel(LogLevel.Warning));

        services.AddSandboxApplication();
        services.AddAgentSandboxEngines();
        services.AddRdpBase();
        services.AddWsmLocalization();
        return services;
    }
}
