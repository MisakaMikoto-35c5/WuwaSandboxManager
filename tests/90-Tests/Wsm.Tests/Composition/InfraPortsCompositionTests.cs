using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Wsm.Application;
using Wsm.Connection.Legacy;
using Wsm.Connection.RdpBase;
using Wsm.Connection.Session;
using Wsm.Domain;
using Wsm.Domain.ValueObjects;
using Wsm.Host.Elevation;
using Wsm.Host.Environment;
using Wsm.Host.Policy;
using Wsm.Persistence;
using Wsm.Recipe.Serialization;
using Wsm.SandboxServer.Client;
using Xunit;

namespace Wsm.Tests.Composition;

/// <summary>
/// Composes the infrastructure assemblies through the .NET DI extensions and
/// proves the public ports are wired. It also covers the portable <c>.wsm</c>
/// persistence layout (one self-contained file per sandbox with relative
/// data/mapped paths).
/// </summary>
public sealed class InfraPortsCompositionTests
{
    private static ServiceProvider BuildProvider()
    {
        var configDataFolder = TestServices.NewConfigDataFolder();
        return TestServices.Build(services =>
        {
            services.AddRecipeSerialization();
            services.AddRdpBase();
            services.AddLegacyLauncher();
            services.AddSessionLaunch();
            services.AddSandboxServerClient();
            services.AddMultiInstancePolicy();
            services.AddElevation();
            services.AddHostEnvironment();
            services.AddSandboxPersistence();
            services.Configure<SandboxPersistenceOptions>(options => options.ConfigDataFolder = configDataFolder);
        });
    }

    [Fact]
    public void Infra_port_services_resolve_all_nine_ports()
    {
        using var provider = BuildProvider();

        Assert.NotNull(provider.GetRequiredService<ISandboxInstanceRepository>());
        Assert.NotNull(provider.GetRequiredService<ISandboxRecipeSerializer>());
        Assert.NotNull(provider.GetRequiredService<ISandboxEnvironment>());
        Assert.NotNull(provider.GetRequiredService<IMultiInstancePolicy>());
        Assert.NotNull(provider.GetRequiredService<IElevationService>());
        Assert.NotNull(provider.GetRequiredService<ISandboxServerClient>());
        Assert.NotNull(provider.GetRequiredService<ISessionLauncher>());
        Assert.NotNull(provider.GetRequiredService<ILegacySandboxLauncher>());
        Assert.NotNull(provider.GetRequiredService<IRdpBaseConnectorFactory>());
    }

    [Fact]
    public async Task Repository_round_trips_an_instance()
    {
        using var provider = BuildProvider();
        var repository = provider.GetRequiredService<ISandboxInstanceRepository>();
        var instance = SandboxInstance.Create(new SandboxName("T"));

        await repository.SaveAsync(instance);
        var loaded = await repository.GetAsync(instance.Id);

        Assert.NotNull(loaded);
        Assert.Equal(instance.Id, loaded!.Id);
        Assert.Equal(instance.Name, loaded.Name);
    }

    [Fact]
    public async Task Repository_writes_and_deletes_a_single_wsm_file()
    {
        using var provider = BuildProvider();
        var repository = provider.GetRequiredService<ISandboxInstanceRepository>();
        var instance = SandboxInstance.Create(new SandboxName("M"));

        await repository.SaveAsync(instance);
        var path = repository.GetManifestPath(instance.Id);

        Assert.True(File.Exists(path));
        Assert.EndsWith(".wsm", path, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(instance.Id.Value, SandboxManifest.TryReadFile(path)?.Id);

        // No separate instance.json / recipe.wsb sidecars.
        var folder = Path.GetDirectoryName(path)!;
        Assert.False(File.Exists(Path.Combine(folder, "instance.json")));
        Assert.False(File.Exists(Path.Combine(folder, "recipe.wsb")));

        await repository.DeleteAsync(instance.Id);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task Wsm_file_is_portable_with_relative_paths()
    {
        using var provider = BuildProvider();
        var configDataFolder = provider
            .GetRequiredService<IOptions<SandboxPersistenceOptions>>().Value
            .ResolveConfigDataFolder();

        var repository = provider.GetRequiredService<ISandboxInstanceRepository>();
        var recipe = SandboxRecipe.Default.WithMappedFolder(new MappedFolder(@"C:\external\share", readOnly: true));
        var instance = SandboxInstance.Create(new SandboxName("Portable"), recipe);

        await repository.SaveAsync(instance);
        var path = repository.GetManifestPath(instance.Id);

        // The .wsm sits in <configDataFolder>\<Name>\<Name>.wsm.
        Assert.Equal(
            Path.Combine(configDataFolder, "Portable"),
            Path.GetDirectoryName(path));
        Assert.Equal("Portable.wsm", Path.GetFileName(path));

        // On disk: relative data path, no absolute storage path, and an
        // outside-the-folder mapped folder stays absolute.
        var manifest = SandboxManifest.TryReadFile(path);
        Assert.NotNull(manifest);
        Assert.False(Path.IsPathFullyQualified(manifest!.DataPath!));
        Assert.Null(manifest.Recipe.Storage.StoragePath);
        Assert.Equal(@"C:\external\share", Assert.Single(manifest.Recipe.MappedFolders).HostFolder);

        // Move the whole folder elsewhere, then open the .wsm from there: the
        // relative data path resolves against the new location.
        var movedFolder = Path.Combine(Path.GetTempPath(), "wsm-moved-" + Guid.NewGuid());
        Directory.CreateDirectory(movedFolder);
        try
        {
            var movedPath = Path.Combine(movedFolder, Path.GetFileName(path));
            File.Copy(path, movedPath);

            var imported = await repository.ImportAsync(movedPath);

            Assert.Equal(instance.Id, imported.Id);
            Assert.Equal(movedFolder, imported.Recipe.Storage.StoragePath);
        }
        finally
        {
            Directory.Delete(movedFolder, recursive: true);
        }
    }
}
