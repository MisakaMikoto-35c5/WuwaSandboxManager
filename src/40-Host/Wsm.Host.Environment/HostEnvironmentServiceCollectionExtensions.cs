using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wsm.Host.Elevation;
using Wsm.Host.Environment.Internal;
using Wsm.Host.Policy;

namespace Wsm.Host.Environment;

/// <summary>
/// Registers the host environment probe (installed Windows Sandbox feature,
/// control-plane pipe names and executables).
/// </summary>
public static class HostEnvironmentServiceCollectionExtensions
{
    public static IServiceCollection AddHostEnvironment(this IServiceCollection services)
    {
        services.AddMultiInstancePolicy();
        services.AddElevation();
        services.TryAddSingleton<ISandboxEnvironment, SandboxEnvironment>();
        return services;
    }
}
