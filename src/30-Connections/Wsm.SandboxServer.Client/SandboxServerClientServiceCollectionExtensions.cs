using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wsm.Host.Environment;

namespace Wsm.SandboxServer.Client;

/// <summary>
/// Registers the Windows Sandbox control-plane client (named-pipe gRPC to
/// <c>WindowsSandboxServer.exe</c>).
/// </summary>
public static class SandboxServerClientServiceCollectionExtensions
{
    public static IServiceCollection AddSandboxServerClient(this IServiceCollection services)
    {
        services.AddHostEnvironment();
        services.TryAddSingleton<Internal.NamedPipeGrpcChannelFactory>();
        services.TryAddSingleton<ISandboxServerClient, Internal.WindowsSandboxServerClient>();
        return services;
    }
}
