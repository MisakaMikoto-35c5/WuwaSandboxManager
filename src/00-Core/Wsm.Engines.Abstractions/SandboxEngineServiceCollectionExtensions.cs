using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wsm.Engines.Abstractions.Internal;

namespace Wsm.Engines.Abstractions;

/// <summary>
/// Registers the engine abstraction layer with the standard
/// <see cref="IServiceCollection"/>. The registry is a singleton: engines hold
/// native handles and are shared by every consumer.
/// </summary>
public static class SandboxEngineServiceCollectionExtensions
{
    public static IServiceCollection AddSandboxEngineAbstractions(this IServiceCollection services)
    {
        services.TryAddSingleton<ISandboxEngineRegistry, SandboxEngineRegistry>();
        return services;
    }
}
