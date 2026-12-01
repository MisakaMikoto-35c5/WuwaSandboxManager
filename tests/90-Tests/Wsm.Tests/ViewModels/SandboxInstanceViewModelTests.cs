using System.Collections.ObjectModel;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using Wsm.Application;
using Wsm.Connection.ContainerDesktop;
using Wsm.Domain;
using Wsm.Domain.ValueObjects;
using Wsm.Engines.Abstractions;
using Wsm.Ui.WinUI.Localization;
using Wsm.Ui.WinUI.ViewModels;
using Xunit;

namespace Wsm.Tests.ViewModels;

public sealed class SandboxInstanceViewModelTests
{
    [Fact]
    public void Editing_an_instance_preserves_its_container_image_and_desktop_plan()
    {
        var original = SandboxRecipe.Default with
        {
            ContainerImagePath = @"C:\wsm-images\server-full-ltsc2022",
            Desktop = new SandboxDesktopPlan
            {
                Kind = ContainerDesktopKind.WindowMirror,
                InteractiveSession = true,
                Provider = ContainerDesktopProviderIds.WindowMirror,
            },
        };
        var viewModel = new SandboxInstanceViewModel(
            null!,
            null!,
            Dto(Guid.NewGuid(), original: original, engine: SandboxEngineKind.WindowsContainer),
            new TestLocalizer());

        var rebuilt = viewModel.BuildRecipe();

        Assert.Equal(original.ContainerImagePath, rebuilt.ContainerImagePath);
        Assert.Equal(original.Desktop, rebuilt.Desktop);
    }

    [Fact]
    public async Task Saving_preserves_the_original_when_the_update_fails()
    {
        var original = Dto(Guid.NewGuid(), name: "original");
        var manager = new RecordingManager(original) { UpdateException = new IOException("disk full") };
        var viewModel = CreateViewModel(manager, original);

        var saved = await viewModel.SaveFromDialogAsync();

        Assert.False(saved);
        Assert.Equal("original", manager.Definitions[original.Id].Name);
        Assert.Equal([$"update:{original.Id}"], manager.Operations);
    }

    [Fact]
    public async Task Saving_preserves_the_id_and_reports_success()
    {
        var original = Dto(Guid.NewGuid(), name: "original", engine: SandboxEngineKind.WindowsSandbox);
        var manager = new RecordingManager(original);
        var owner = CreateOwner(manager);
        var viewModel = CreateViewModel(manager, original, owner);
        viewModel.Name = "edited";

        var saved = await viewModel.SaveFromDialogAsync();

        Assert.True(saved);
        var updated = Assert.Single(manager.Definitions.Values);
        Assert.Equal(original.Id, updated.Id);
        Assert.Equal("edited", updated.Name);
        Assert.Equal(SandboxEngineKind.WindowsSandbox, updated.Engine);
        Assert.Equal(original.Id, viewModel.Id);
        Assert.Equal(original.Id, Assert.Single(owner.Instances).Id);
        Assert.Equal([$"update:{original.Id}"], manager.Operations);
        Assert.Equal("Status.Saved.Text", viewModel.Status);
        Assert.Equal("Status.Saved.Text", owner.Status);
    }

    [Fact]
    public async Task Deleting_reports_the_confirmation()
    {
        var original = Dto(Guid.NewGuid(), name: "original");
        var manager = new RecordingManager(original);
        var owner = CreateOwner(manager);
        var viewModel = CreateViewModel(manager, original, owner);

        await viewModel.DeleteCommand.ExecuteAsync(null);

        Assert.Empty(manager.Definitions);
        Assert.Equal("Status.Deleted.Text", viewModel.Status);
        Assert.Equal("Status.Deleted.Text", owner.Status);
    }

    [Fact]
    public void Runtime_mapping_uses_the_instances_explicit_engine()
    {
        var hcs = CreateEngineOption(SandboxEngineKind.HcsSandbox, supportsRuntimeMapping: false);
        var sandbox = CreateEngineOption(SandboxEngineKind.WindowsSandbox, supportsRuntimeMapping: true);
        var owner = CreateOwner(null, [hcs, sandbox], selectedEngine: hcs);
        var viewModel = CreateViewModel(
            null,
            Dto(Guid.NewGuid(), engine: SandboxEngineKind.WindowsSandbox),
            owner);

        Assert.True(viewModel.CanMapAtRuntime);
    }

    [Fact]
    public void Runtime_mapping_uses_the_selected_engine_for_auto_instances()
    {
        var hcs = CreateEngineOption(SandboxEngineKind.HcsSandbox, supportsRuntimeMapping: false);
        var sandbox = CreateEngineOption(SandboxEngineKind.WindowsSandbox, supportsRuntimeMapping: true);
        var owner = CreateOwner(null, [hcs, sandbox], selectedEngine: sandbox);
        var viewModel = CreateViewModel(null, Dto(Guid.NewGuid()), owner);

        Assert.True(viewModel.CanMapAtRuntime);
    }

    private static SandboxInstanceViewModel CreateViewModel(
        ISandboxManager? manager,
        SandboxInstanceDto dto,
        MainViewModel? owner = null)
        => new(manager!, owner ?? CreateOwner(manager), dto, new TestLocalizer());

    private static EngineOptionViewModel CreateEngineOption(SandboxEngineKind kind, bool supportsRuntimeMapping)
    {
        var option = (EngineOptionViewModel)RuntimeHelpers.GetUninitializedObject(typeof(EngineOptionViewModel));
        SetField(option, "<Kind>k__BackingField", kind);
        SetField(option, "<Capabilities>k__BackingField", new SandboxEngineCapabilities
        {
            SupportsRuntimeFolderMapping = supportsRuntimeMapping,
        });
        return option;
    }

    private static MainViewModel CreateOwner(
        ISandboxManager? manager,
        IEnumerable<EngineOptionViewModel>? engines = null,
        EngineOptionViewModel? selectedEngine = null)
    {
        var owner = (MainViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));
        SetField(owner, "_manager", manager!);
        SetField(owner, "_l", new TestLocalizer());
        SetField(owner, "<Instances>k__BackingField", new ObservableCollection<SandboxInstanceViewModel>());
        SetField(owner, "<GlobalRailApps>k__BackingField", new ObservableCollection<RailApp>());
        SetField(owner, "<Engines>k__BackingField", new ObservableCollection<EngineOptionViewModel>(engines ?? []));
        SetField(owner, "_selectedEngine", selectedEngine);
        return owner;
    }

    private static void SetField(object target, string name, object? value)
        => (target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(target.GetType().Name, name)).SetValue(target, value);

    private static SandboxInstanceDto Dto(
        Guid id,
        string name = "test",
        SandboxRecipe? original = null,
        SandboxEngineKind? engine = null)
        => new(
            id,
            name,
            SandboxState.Created,
            (original ?? SandboxRecipe.Default) with { Name = new SandboxName(name) },
            null,
            null,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            engine,
            $"{name}.wsm");

    private sealed class RecordingManager : ISandboxManager
    {
        public RecordingManager(SandboxInstanceDto original) => Definitions[original.Id] = original;

        public Dictionary<Guid, SandboxInstanceDto> Definitions { get; } = new();
        public List<string> Operations { get; } = [];
        public List<Guid> CreatedIds { get; } = [];
        public Exception? UpdateException { get; init; }

        public Task<SandboxInstanceDto> UpdateAsync(Guid id, string? name, SandboxRecipe recipe, CancellationToken cancellationToken = default)
        {
            Operations.Add($"update:{id}");
            if (UpdateException is not null)
            {
                throw UpdateException;
            }

            var current = Definitions[id];
            var dto = current with
            {
                Name = name ?? "Sandbox",
                Recipe = recipe with { Name = new SandboxName(name ?? "Sandbox") },
                UpdatedUtc = DateTimeOffset.UtcNow,
            };
            Definitions[id] = dto;
            return Task.FromResult(dto);
        }

        public Task<SandboxInstanceDto> CreateAsync(string? name, SandboxRecipe recipe, SandboxEngineKind? engine = null, CancellationToken cancellationToken = default)
        {
            var id = Guid.NewGuid();
            CreatedIds.Add(id);
            Operations.Add($"create:{id}");
            var dto = Dto(id, name ?? "Sandbox", recipe, engine);
            Definitions[id] = dto;
            return Task.FromResult(dto);
        }

        public Task<IReadOnlyList<SandboxInstanceDto>> ListAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<SandboxInstanceDto>>(Definitions.Values.ToArray());

        public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
        {
            Operations.Add($"delete:{id}");
            Definitions.Remove(id);
            return Task.CompletedTask;
        }

        public Task<SandboxInstanceDto> ImportAsync(string manifestPath, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<SandboxInstanceDto> GetAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<SandboxInstanceDto> StartAsync(Guid id, SandboxConnectionMode mode, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task StopAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Guid>> ListRunningAsync(SandboxEngineKind? preferredEngine = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<SandboxCheckpoint> SaveCheckpointAsync(Guid id, string name, SandboxCheckpointType type, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<SandboxCheckpoint>> ListCheckpointsAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<Guid> RestoreCheckpointAsync(Guid id, Guid checkpointId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<SandboxRuntimeInfo?> GetRuntimeAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<SandboxRuntimeInfo> PrepareConnectAsync(Guid id, SandboxConnectionMode mode, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task ConnectAsync(Guid id, SandboxConnectionMode mode, string? remoteAppProgram = null, string? remoteAppArguments = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<string>> GetIpAddressesAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task MapFolderAsync(Guid id, MappedFolder folder, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<int> ExecuteAsync(Guid id, string command, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<SandboxCapabilitiesDto> GetCapabilitiesAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class TestLocalizer : IAppLocalizer
    {
        public CultureInfo CurrentCulture { get; } = CultureInfo.InvariantCulture;
        public string this[string key] => key;
        public string Get(string key, params object[] args) => string.Format(this[key], args);
        public event EventHandler? CultureChanged { add { } remove { } }
        public Task SetCultureAsync(string cultureName) => Task.CompletedTask;
    }
}
