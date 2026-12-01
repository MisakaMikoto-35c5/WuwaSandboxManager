using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wsm.Hcs.Json.Sandbox.Internal;

namespace Wsm.Hcs.Json.Sandbox;

/// <summary>Registers the Sandbox (VM) HCS JSON builder.</summary>
public static class SandboxVmJsonServiceCollectionExtensions
{
    public static IServiceCollection AddSandboxVmJson(this IServiceCollection services)
    {
        services.TryAddTransient<ISandboxVmJsonBuilder, SandboxVmJsonBuilder>();
        return services;
    }
}
