using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wsm.Application.EngineSelection;
using Wsm.Application.Internal;
using Wsm.Connection.RdpHost;
using Wsm.Persistence;

namespace Wsm.Application;

/// <summary>
/// Registers the application layer. The use cases orchestrate the domain model,
/// the instance repository and the engine chosen by the selector. Session
/// presentation is <b>not</b> part of this graph: hosts compose a connection
/// module (or a forwarding implementation) separately.
/// </summary>
public static class SandboxApplicationServiceCollectionExtensions
{
    public static IServiceCollection AddSandboxApplication(this IServiceCollection services)
    {
        services.AddEngineSelection();
        services.AddSandboxPersistence();
        services.TryAddSingleton<ISandboxManager, SandboxManager>();
        services.TryAddTransient<IRdpSandboxControl, SandboxManagerRdpControl>();
        return services;
    }
}
