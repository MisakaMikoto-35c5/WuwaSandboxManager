using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wsm.Engines.Abstractions;
using Wsm.Hcs.Checkpoint;
using Wsm.Hcs.Interop;
using Wsm.Hcs.Json.Sandbox;
using Wsm.Hcs.Layout;
using Wsm.Hcs.Network;
using Wsm.Hcs.Storage;
using Wsm.Host.Elevation;

namespace Wsm.Engine.Hcs;

/// <summary>
/// Registers the HCS sandbox engine and the HCS capability modules it drives.
/// </summary>
public static class HcsEngineServiceCollectionExtensions
{
    public static IServiceCollection AddHcsEngine(this IServiceCollection services)
    {
        services.AddSandboxEngineAbstractions();
        services.AddHcsInterop();
        services.AddHcsLayout();
        services.AddSandboxVmJson();
        services.AddHcsStorage();
        services.AddHcsCheckpoint();
        services.AddHcsNetwork();
        services.AddElevation();
        services.AddSingleton<ISandboxEngine, HcsSandboxEngine>();
        return services;
    }
}
