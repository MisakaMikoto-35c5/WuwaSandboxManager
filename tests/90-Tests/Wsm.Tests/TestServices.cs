using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Wsm.Tests;

/// <summary>
/// Builds a real <see cref="ServiceProvider"/> from the same per-assembly
/// <c>Add*</c> extensions the production hosts use. There is no test-only module
/// system: a test composes exactly the services it needs.
/// </summary>
internal static class TestServices
{
    public static ServiceProvider Build(Action<IServiceCollection> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);

        var services = new ServiceCollection();
        services.AddLogging();
        configure(services);
        return services.BuildServiceProvider();
    }

    /// <summary>A throw-away config &amp; data folder so tests never touch the real one.</summary>
    public static string NewConfigDataFolder()
        => Path.Combine(Path.GetTempPath(), "wsm-tests-" + Guid.NewGuid());
}
