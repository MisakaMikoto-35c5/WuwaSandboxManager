using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wsm.Udk.Sandbox.Internal;

namespace Wsm.Udk.Sandbox;

/// <summary>
/// Registers the Windows UDK host that creates and drives
/// <c>ManagedWindowsVM</c> instances exactly like Windows Sandbox itself.
/// </summary>
public static class UdkSandboxServiceCollectionExtensions
{
    public static IServiceCollection AddUdkSandbox(this IServiceCollection services)
    {
        services.TryAddSingleton<IUdkSandboxHost, ManagedWindowsVmHost>();
        return services;
    }
}
