using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wsm.Connection.Legacy.Internal;
using Wsm.Host.Environment;
using Wsm.Recipe.Serialization;

namespace Wsm.Connection.Legacy;

/// <summary>
/// Registers the legacy connection path: a temporary <c>.wsb</c> recipe handed
/// to the classic <c>WindowsSandbox.exe</c> full-desktop client.
/// </summary>
public static class LegacyLauncherServiceCollectionExtensions
{
    public static IServiceCollection AddLegacyLauncher(this IServiceCollection services)
    {
        services.AddRecipeSerialization();
        services.AddHostEnvironment();
        services.TryAddSingleton<ILegacySandboxLauncher, LegacySandboxLauncher>();
        return services;
    }
}
