using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wsm.Hcs.Checkpoint.Internal;
using Wsm.Hcs.Interop;
using Wsm.Hcs.Json.Sandbox;
using Wsm.Hcs.Layout;

namespace Wsm.Hcs.Checkpoint;

/// <summary>Registers the HCS checkpoint capability.</summary>
public static class HcsCheckpointServiceCollectionExtensions
{
    public static IServiceCollection AddHcsCheckpoint(this IServiceCollection services)
    {
        services.AddHcsInterop();
        services.AddHcsLayout();
        services.AddSandboxVmJson();
        services.TryAddSingleton<ICheckpointService, CheckpointService>();
        return services;
    }
}
