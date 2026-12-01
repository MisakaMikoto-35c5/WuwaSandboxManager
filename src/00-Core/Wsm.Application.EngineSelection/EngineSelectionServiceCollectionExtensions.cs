using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wsm.Application.EngineSelection.Internal;
using Wsm.Engines.Abstractions;

namespace Wsm.Application.EngineSelection;

/// <summary>
/// Registers engine selection. <see cref="ISandboxEngineSelector"/> picks the
/// engine that serves a start request (HCS first by default).
/// </summary>
public static class EngineSelectionServiceCollectionExtensions
{
    public static IServiceCollection AddEngineSelection(this IServiceCollection services)
    {
        services.AddSandboxEngineAbstractions();
        services.TryAddSingleton<ISandboxEngineSelector, EngineSelector>();
        return services;
    }
}
