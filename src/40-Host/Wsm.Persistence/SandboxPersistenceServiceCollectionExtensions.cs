using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wsm.Persistence.Internal;
using Wsm.Recipe.Serialization;

namespace Wsm.Persistence;

/// <summary>
/// Registers sandbox persistence: one portable <c>.wsm</c> file per sandbox,
/// carrying its complete configuration and relative user-data path.
/// </summary>
public static class SandboxPersistenceServiceCollectionExtensions
{
    public static IServiceCollection AddSandboxPersistence(this IServiceCollection services)
    {
        services.AddOptions<SandboxPersistenceOptions>();
        services.AddRecipeSerialization();
        services.TryAddSingleton<ISandboxInstanceRepository, FileSandboxRepository>();
        return services;
    }
}
