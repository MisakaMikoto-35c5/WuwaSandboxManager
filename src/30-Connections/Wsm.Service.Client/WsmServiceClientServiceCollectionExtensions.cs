using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wsm.Host.Elevation;
using Wsm.Service.Client.Internal;

namespace Wsm.Service.Client;

/// <summary>
/// Registers the WSM agent client (named-pipe gRPC to <c>Wsm.Service.Host</c>)
/// and the standalone agent starter used when no service is installed.
/// </summary>
public static class WsmServiceClientServiceCollectionExtensions
{
    public static IServiceCollection AddWsmServiceClient(this IServiceCollection services)
    {
        services.AddElevation();
        services.TryAddSingleton<NamedPipeWsmServiceChannelFactory>();
        services.TryAddSingleton<IStandaloneAgentStarter, StandaloneAgentStarter>();
        services.TryAddSingleton<IWsmServiceClient, WsmServiceClient>();
        return services;
    }
}
