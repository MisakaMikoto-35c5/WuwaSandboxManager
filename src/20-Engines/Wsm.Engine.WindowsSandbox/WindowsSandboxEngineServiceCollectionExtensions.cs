using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wsm.Engines.Abstractions;
using Wsm.Host.Environment;
using Wsm.Udk.Sandbox;

namespace Wsm.Engine.WindowsSandbox;

/// <summary>
/// Registers the Windows Sandbox engine (UDK <c>ManagedWindowsVM</c> host) and
/// the host environment it probes.
/// </summary>
public static class WindowsSandboxEngineServiceCollectionExtensions
{
    public static IServiceCollection AddWindowsSandboxEngine(this IServiceCollection services)
    {
        services.AddSandboxEngineAbstractions();
        services.AddUdkSandbox();
        services.AddHostEnvironment();
        services.AddSingleton<ISandboxEngine, WindowsSandboxEngine>();
        return services;
    }
}
