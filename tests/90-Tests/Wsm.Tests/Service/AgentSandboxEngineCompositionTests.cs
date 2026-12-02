using Microsoft.Extensions.DependencyInjection;
using Wsm.Domain.ValueObjects;
using Wsm.Engines.Abstractions;
using Wsm.Service.Client;
using Xunit;

namespace Wsm.Tests.Service;

/// <summary>
/// The control plane must compose command proxies only. A real engine in this
/// registry would mean VM hosting leaked back into WinUI/CLI.
/// </summary>
public sealed class AgentSandboxEngineCompositionTests
{
    [Fact]
    public void Agent_composition_registers_only_command_proxies()
    {
        var services = new ServiceCollection();
        services.AddAgentSandboxEngines();

        using var provider = services.BuildServiceProvider();
        var engines = provider.GetRequiredService<ISandboxEngineRegistry>().Engines;

        Assert.Equal(3, engines.Count);
        Assert.All(engines, engine => Assert.IsType<AgentSandboxEngine>(engine));
        Assert.Equal(
            new[] { SandboxEngineKind.HcsSandbox, SandboxEngineKind.WindowsSandbox, SandboxEngineKind.WindowsContainer },
            engines.Select(engine => engine.Kind).ToArray());
    }

    [Fact]
    public void Agent_command_proxies_are_always_available_but_do_not_host()
    {
        var services = new ServiceCollection();
        services.AddAgentSandboxEngines();

        using var provider = services.BuildServiceProvider();
        var engines = provider.GetRequiredService<ISandboxEngineRegistry>().Engines;

        Assert.All(engines, engine => Assert.True(engine.IsAvailable));
    }
}
