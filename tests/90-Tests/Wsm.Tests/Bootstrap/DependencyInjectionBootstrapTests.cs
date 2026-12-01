using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using Wsm.Application;
using Wsm.Engines.Abstractions;
using Wsm.Localization;
using Wsm.Persistence;
using Wsm.Recipe.Serialization;
using Xunit;

namespace Wsm.Tests.Bootstrap;

/// <summary>
/// Verifies the standard .NET DI graph boots: the core services are wired by the
/// per-assembly <c>Add*</c> extensions, and composing the same graph twice does
/// not duplicate registrations.
/// </summary>
public sealed class DependencyInjectionBootstrapTests
{
    [Fact]
    public void Composition_resolves_core_services()
    {
        using var provider = TestServices.Build(services =>
        {
            services.AddSandboxApplication();
            services.AddWsmLocalization();
        });

        var registry = provider.GetRequiredService<ISandboxEngineRegistry>();
        Assert.NotNull(registry);
        Assert.Empty(registry.Engines);

        Assert.NotNull(provider.GetRequiredService<ISandboxManager>());
        Assert.NotNull(provider.GetRequiredService<ISandboxRecipeSerializer>());
        Assert.NotNull(provider.GetRequiredService<IOptions<SandboxPersistenceOptions>>());
        Assert.NotNull(provider.GetRequiredService<IStringLocalizer<WindowsSandboxManagerResource>>());
    }

    [Fact]
    public void Composition_is_idempotent()
    {
        using var provider = TestServices.Build(services =>
        {
            services.AddSandboxApplication();
            services.AddSandboxApplication();
            services.AddWsmLocalization();
            services.AddWsmLocalization();
        });

        Assert.Single(provider.GetServices<ISandboxManager>());
        Assert.Single(provider.GetServices<ISandboxEngineRegistry>());
        Assert.Single(provider.GetServices<ISandboxRecipeSerializer>());
    }
}
