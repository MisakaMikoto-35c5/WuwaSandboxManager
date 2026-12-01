using System.Collections.ObjectModel;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using Wsm.Application;
using Wsm.Domain;
using Wsm.Domain.ValueObjects;
using Wsm.Engines.Abstractions;
using Wsm.Ui.WinUI.Localization;
using Wsm.Ui.WinUI.ViewModels;
using Xunit;

namespace Wsm.Tests.ViewModels;

public sealed class MainViewModelBatchDeleteTests
{
    [Fact]
    public void Selection_changes_update_count_and_delete_availability()
    {
        var owner = CreateOwner(new RecordingManager(), Dto(Guid.NewGuid()), Dto(Guid.NewGuid()));

        Assert.False(owner.CanDeleteSelected);

        owner.IsMultiSelectMode = true;
        owner.UpdateSelectedInstances(owner.Instances);

        Assert.Equal(2, owner.SelectedCount);
        Assert.True(owner.HasSelectedInstances);
        Assert.True(owner.CanDeleteSelected);

        owner.UpdateSelectedInstances([]);

        Assert.Equal(0, owner.SelectedCount);
        Assert.False(owner.HasSelectedInstances);
        Assert.False(owner.CanDeleteSelected);
    }

    [Fact]
    public async Task Batch_delete_with_empty_selection_does_nothing()
    {
        var manager = new RecordingManager();
        var owner = CreateOwner(manager, Dto(Guid.NewGuid()));

        await owner.DeleteSelectedAsync();

        Assert.Empty(manager.Operations);
        Assert.Equal(0, manager.ListCalls);
    }

    [Fact]
    public async Task Batch_delete_requires_multi_select_mode()
    {
        var original = Dto(Guid.NewGuid());
        var manager = new RecordingManager(original);
        var owner = CreateOwner(manager, original);
        owner.UpdateSelectedInstances(owner.Instances);

        await owner.DeleteSelectedAsync();

        Assert.Empty(manager.Operations);
        Assert.Equal(0, manager.ListCalls);
        Assert.Single(manager.Definitions);
    }

    [Fact]
    public async Task Batch_delete_removes_every_selected_instance_and_reloads_once()
    {
        var first = Dto(Guid.NewGuid(), "first");
        var second = Dto(Guid.NewGuid(), "second");
        var remaining = Dto(Guid.NewGuid(), "remaining");
        var manager = new RecordingManager(first, second, remaining);
        var owner = CreateOwner(manager, first, second, remaining);
        owner.IsMultiSelectMode = true;
        owner.UpdateSelectedInstances(owner.Instances.Take(2));

        await owner.DeleteSelectedAsync();

        Assert.Equal([$"delete:{first.Id}", $"delete:{second.Id}"], manager.Operations);
        Assert.Equal(1, manager.ListCalls);
        Assert.Equal(remaining.Id, Assert.Single(manager.Definitions.Values).Id);
        Assert.Equal(remaining.Id, Assert.Single(owner.Instances).Id);
        Assert.Same(Assert.Single(owner.Instances), Assert.Single(owner.SelectedInstances));
        Assert.Equal("Deleted 2 of 2.", owner.Status);
        Assert.False(owner.IsBusy);
    }

    [Fact]
    public async Task Batch_delete_continues_after_a_failure_and_reports_partial_success()
    {
        var first = Dto(Guid.NewGuid(), "first");
        var second = Dto(Guid.NewGuid(), "second");
        var third = Dto(Guid.NewGuid(), "third");
        var manager = new RecordingManager(first, second, third);
        manager.DeleteExceptions[second.Id] = new IOException("disk full");
        var owner = CreateOwner(manager, first, second, third);
        owner.IsMultiSelectMode = true;
        owner.UpdateSelectedInstances(owner.Instances);

        await owner.DeleteSelectedAsync();

        Assert.Equal(
            [$"delete:{first.Id}", $"delete:{second.Id}", $"delete:{third.Id}"],
            manager.Operations);
        Assert.Equal(1, manager.ListCalls);
        Assert.Equal(second.Id, Assert.Single(manager.Definitions.Values).Id);
        Assert.Equal(second.Id, Assert.Single(owner.Instances).Id);
        Assert.Equal("Deleted 2 of 3; 1 failed: second: disk full", owner.Status);
        Assert.False(owner.IsBusy);
    }

    private static MainViewModel CreateOwner(RecordingManager manager, params SandboxInstanceDto[] dtos)
    {
        var owner = (MainViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));
        SetField(owner, "_manager", manager);
        SetField(owner, "_l", new TestLocalizer());
        SetField(owner, "<Instances>k__BackingField", new ObservableCollection<SandboxInstanceViewModel>());
        SetField(owner, "<SelectedInstances>k__BackingField", new ObservableCollection<SandboxInstanceViewModel>());
        SetField(owner, "<GlobalRailApps>k__BackingField", new ObservableCollection<RailApp>());
        SetField(owner, "<Engines>k__BackingField", new ObservableCollection<EngineOptionViewModel>());

        foreach (var dto in dtos)
        {
            owner.Instances.Add(new SandboxInstanceViewModel(manager, owner, dto, new TestLocalizer()));
        }

        return owner;
    }

    private static void SetField(object target, string name, object? value)
        => (target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(target.GetType().Name, name)).SetValue(target, value);

    private static SandboxInstanceDto Dto(Guid id, string name = "test")
        => new(
            id,
            name,
            SandboxState.Created,
            SandboxRecipe.Default with { Name = new SandboxName(name) },
            null,
            null,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            null,
            $"{name}.wsm");

    private sealed class RecordingManager(params SandboxInstanceDto[] originals) : ISandboxManager
    {
        public Dictionary<Guid, SandboxInstanceDto> Definitions { get; } = originals.ToDictionary(x => x.Id);
        public Dictionary<Guid, Exception> DeleteExceptions { get; } = [];
        public List<string> Operations { get; } = [];
        public int ListCalls { get; private set; }

        public Task<IReadOnlyList<SandboxInstanceDto>> ListAsync(CancellationToken cancellationToken = default)
        {
            ListCalls++;
            return Task.FromResult<IReadOnlyList<SandboxInstanceDto>>(Definitions.Values.ToArray());
        }

        public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
        {
            Operations.Add($"delete:{id}");
            if (DeleteExceptions.TryGetValue(id, out var exception))
            {
                throw exception;
            }

            Definitions.Remove(id);
            return Task.CompletedTask;
        }

        public Task<SandboxInstanceDto> CreateAsync(string? name, SandboxRecipe recipe, SandboxEngineKind? engine = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<SandboxInstanceDto> UpdateAsync(Guid id, string? name, SandboxRecipe recipe, CancellationToken cancellationToken = default) => throw new NotSupportedException();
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
        public event EventHandler? CultureChanged { add { } remove { } }
        public Task SetCultureAsync(string cultureName) => Task.CompletedTask;

        public string Get(string key, params object[] args) => key switch
        {
            "Status.BatchDeleted.Text" => $"Deleted {args[0]} of {args[1]}.",
            "Status.BatchDeletePartial.Text" => $"Deleted {args[0]} of {args[1]}; {args[2]} failed: {args[3]}",
            _ => string.Format(this[key], args),
        };
    }
}
