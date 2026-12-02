using Microsoft.Extensions.DependencyInjection;
using Wsm.Domain.ValueObjects;
using Wsm.Engines.Abstractions;

namespace Wsm.Service.Client;

/// <summary>
/// Registers the control-plane command proxies for the three engines. The
/// proxies only speak to the WSM agent; no engine implementation is registered
/// in this assembly or in the host that composes it.
/// </summary>
public static class AgentSandboxEngineServiceCollectionExtensions
{
    public static IServiceCollection AddAgentSandboxEngines(
        this IServiceCollection services, string? dataFolder = null)
    {
        services.AddSandboxEngineAbstractions();
        services.AddWsmServiceClient();

        services.AddSingleton<ISandboxEngine>(provider => new AgentSandboxEngine(
            provider.GetRequiredService<IWsmServiceClient>(), SandboxEngineKind.HcsSandbox, dataFolder));
        services.AddSingleton<ISandboxEngine>(provider => new AgentSandboxEngine(
            provider.GetRequiredService<IWsmServiceClient>(), SandboxEngineKind.WindowsSandbox, dataFolder));
        services.AddSingleton<ISandboxEngine>(provider => new AgentSandboxEngine(
            provider.GetRequiredService<IWsmServiceClient>(), SandboxEngineKind.WindowsContainer, dataFolder));

        return services;
    }
}
