using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wsm.Hcs.Process.Internal;

namespace Wsm.Hcs.Process;

/// <summary>Registers in-compute-system process execution.</summary>
public static class HcsProcessServiceCollectionExtensions
{
    public static IServiceCollection AddHcsProcess(this IServiceCollection services)
    {
        services.TryAddSingleton<IComputeProcessExecutor, ComputeProcessExecutor>();
        return services;
    }
}
