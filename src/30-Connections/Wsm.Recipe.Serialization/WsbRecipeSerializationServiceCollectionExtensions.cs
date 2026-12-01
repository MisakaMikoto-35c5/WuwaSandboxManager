using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wsm.Recipe.Serialization.Internal;

namespace Wsm.Recipe.Serialization;

/// <summary>
/// Registers the <c>.wsb</c> recipe (de)serializer used by Windows Sandbox and
/// the legacy connection path.
/// </summary>
public static class WsbRecipeSerializationServiceCollectionExtensions
{
    public static IServiceCollection AddRecipeSerialization(this IServiceCollection services)
    {
        services.TryAddTransient<ISandboxRecipeSerializer, WsbRecipeXmlSerializer>();
        return services;
    }
}
