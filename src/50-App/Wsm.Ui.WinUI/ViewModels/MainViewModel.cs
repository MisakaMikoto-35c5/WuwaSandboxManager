using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Wsm.Container.Images;
using Wsm.Domain.Exceptions;
using Wsm.Domain.ValueObjects;
using Wsm.Application;
using Wsm.Engines.Abstractions;
using Wsm.Hcs.Storage;
using Wsm.Host.Elevation;
using Wsm.Host.Policy;
using Wsm.Persistence;
using Wsm.Service.Client;
using Wsm.Connection.ContainerDesktop;
using Wsm.Ui.WinUI.Localization;

namespace Wsm.Ui.WinUI.ViewModels;

/// <summary>
/// Root view model: the instance list, the creation dialog fields, the engine
/// routing choice, the language choice and the host status line. Everything is
/// driven by the new <see cref="ISandboxManager"/> API.
/// </summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly ISandboxManager _manager;
    private readonly ISandboxEngineRegistry _registry;
    private readonly IMultiInstancePolicy _policy;
    private readonly IAppLocalizer _l;
    private readonly IContainerImageImporter _imageImporter;
    private readonly IContainerIsolationPolicy _isolation;
    private readonly IServiceProvider _services;
    private readonly DispatcherQueue _dispatcher =
        DispatcherQueue.GetForCurrentThread()
        ?? throw new InvalidOperationException("The main view model must be created on the UI thread.");

    public MainViewModel(
        ISandboxManager manager,
        ISandboxEngineRegistry registry,
        IMultiInstancePolicy policy,
        IElevationService elevation,
        IAppLocalizer localizer,
        IContainerImageImporter imageImporter,
        IContainerIsolationPolicy isolation,
        IServiceProvider services,
        IWsmServiceClient? serviceClient = null)
    {
        _manager = manager;
        _registry = registry;
        _policy = policy;
        _l = localizer;
        _imageImporter = imageImporter;
        _isolation = isolation;
        _services = services;

        ContainerDesktop = new ContainerDesktopConnector(
            serviceClient ?? throw new InvalidOperationException("The WinUI control plane requires the WSM agent client."),
            UiSettingsStore.Load().ResolveConfigDataFolder());

        IsElevated = elevation.IsElevated;
        BuildBranch = _policy.CurrentBuildBranch ?? "—";
        MultiInstanceAllowed = _policy.AllowsMultipleInstances;
        Status = _l["Status.Ready.Text"];

        var settings = UiSettingsStore.Load();
        ConfigDataFolder = settings.ResolveConfigDataFolder();
        foreach (var app in settings.QuickLaunchApps ?? [])
        {
            GlobalRailApps.Add(app);
        }

        ContainerImageOptions = new ObservableCollection<ContainerImageOption>(
            _imageImporter.ImageCatalog.Select(info => new ContainerImageOption(info, _l)));
        // Keep Server Core 2022 the default suggestion: it is the smallest image
        // and the one the importer falls back to for a bare reference.
        _selectedContainerImageReference =
            ContainerImageOptions.FirstOrDefault(
                option => option.Reference == "mcr.microsoft.com/windows/servercore:ltsc2022")?.Reference
            ?? ContainerImageOptions.FirstOrDefault()?.Reference;
        _containerImageFolder = ContainerImagePaths.GetDefaultLayerPath(_selectedContainerImageReference);
        RefreshContainerImageInstallState();

        Instances.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasInstances));
        BuildEngines();
        BuildEngineOptions();
        NewDesktopKindOptions = new ObservableCollection<EnumOption<ContainerDesktopKind>>
        {
            new(ContainerDesktopKind.None, _l["DesktopKind.None.Text"]),
            new(ContainerDesktopKind.FrameBuffer, _l["DesktopKind.FrameBuffer.Text"]),
            new(ContainerDesktopKind.WindowMirror, _l["DesktopKind.WindowMirror.Text"]),
        };
        UpdateContainerIsolationStatus();
        Languages = new ObservableCollection<LanguageOption>(LanguageOption.CreateDefaults());
        SelectedLanguage = LanguageOption.Resolve(_l.CurrentCulture.Name);
        RdpConnectors = new ObservableCollection<RdpConnectorOption>(RdpConnectorOption.CreateDefaults());
        SelectedRdpConnector = RdpConnectorOption.Resolve(UiSettingsStore.Load().RdpConnector);
        UpdateEnvironmentSummary();
        ResetNewInstance();

        SessionProcessManager.SessionEnded += OnSessionEnded;
    }

    public ObservableCollection<SandboxInstanceViewModel> Instances { get; } = [];

    public ObservableCollection<SandboxInstanceViewModel> SelectedInstances { get; } = [];

    /// <summary>
    /// Applications added by the user to the launch list, shared by every
    /// sandbox (persisted in <c>ui-settings.json</c>). Each sandbox may add its
    /// own entries on top.
    /// </summary>
    public ObservableCollection<RailApp> GlobalRailApps { get; } = [];

    public ObservableCollection<EngineOptionViewModel> Engines { get; } = [];

    /// <summary>Engine choices for the creation dialog ("Auto" first, then engines).</summary>
    public ObservableCollection<EngineSelectOption> NewEngineOptions { get; } = [];

    public ObservableCollection<LanguageOption> Languages { get; }

    /// <summary>The selectable RDP connector presentations (WPF, WinUI 3).</summary>
    public ObservableCollection<RdpConnectorOption> RdpConnectors { get; }

    /// <summary>
    /// The user-selectable config &amp; data folder. Resolved once at startup from
    /// the persisted settings; changing it relaunches the app.
    /// </summary>
    [ObservableProperty] private string _configDataFolder;

    [ObservableProperty] private SandboxInstanceViewModel? _selected;

    [ObservableProperty] private EngineOptionViewModel? _selectedEngine;

    [ObservableProperty] private LanguageOption? _selectedLanguage;

    [ObservableProperty] private RdpConnectorOption? _selectedRdpConnector;

    [ObservableProperty] private string _status;

    [ObservableProperty] private bool _isBusy;

    [ObservableProperty] private bool _isMultiSelectMode;

    [ObservableProperty] private string _environmentSummary = string.Empty;

    [ObservableProperty] private bool _isElevated;

    [ObservableProperty] private bool _multiInstanceAllowed;

    [ObservableProperty] private string _buildBranch;

    // --- New sandbox (creation dialog) ---

    [ObservableProperty] private string _newName = string.Empty;

    // --- Add application (global launch list) ---

    [ObservableProperty] private string _newGlobalAppName = string.Empty;

    [ObservableProperty] private string _newGlobalAppProgram = string.Empty;

    [ObservableProperty] private string _newGlobalAppArguments = string.Empty;

    /// <summary>0 = RemoteApp (RAIL), 1 = full desktop.</summary>
    [ObservableProperty] private int _newTypeIndex = 1;

    /// <summary>
    /// The program a RAIL sandbox launches by default, e.g.
    /// <c>C:\Windows\explorer.exe</c>. Only meaningful for the RAIL type.
    /// </summary>
    [ObservableProperty] private string _newRailProgram = SandboxRecipe.DefaultRailProgram;

    [ObservableProperty] private double _newMemoryMb = SandboxMemoryConfiguration.DefaultMemoryMb;

    [ObservableProperty] private double _newCpuCores = 4;

    /// <summary>The engine chosen for a new sandbox; the "Auto" entry has a null kind.</summary>
    [ObservableProperty] private EngineSelectOption? _newEngineOption;

    /// <summary>True when the creation dialog pins the process-isolation (container) engine.</summary>
    public bool IsNewContainerEngine => NewEngine == SandboxEngineKind.WindowsContainer;

    /// <summary>Container desktop kinds offered when the container engine is pinned.</summary>
    public ObservableCollection<EnumOption<ContainerDesktopKind>> NewDesktopKindOptions { get; }

    /// <summary>The desktop kind a new container sandbox gets (<see cref="SandboxRecipe.Desktop"/>).</summary>
    [ObservableProperty] private EnumOption<ContainerDesktopKind>? _newDesktopKindOption;

    /// <summary>Whether a new container sandbox presents its desktop into the user's session.</summary>
    [ObservableProperty] private bool _newDesktopPresent = true;

    /// <summary>The engine kind pinned for the new sandbox, or <c>null</c> for auto.</summary>
    public SandboxEngineKind? NewEngine => NewEngineOption?.Kind;

    /// <summary>Starts container desktop channels (agent-routed, in-process fallback).</summary>
    internal ContainerDesktopConnector ContainerDesktop { get; }

    public bool HasSelection => Selected is not null;

    public bool HasInstances => Instances.Count > 0;

    public int SelectedCount => SelectedInstances.Count;

    public bool HasSelectedInstances => SelectedInstances.Count > 0;

    public bool CanDeleteSelected => IsMultiSelectMode && HasSelectedInstances && !IsBusy;

    /// <summary>True when the creation dialog is set to the RemoteApp (RAIL) type.</summary>
    public bool IsNewRailMode => NewTypeIndex == 0;

    partial void OnSelectedChanged(SandboxInstanceViewModel? value) => OnPropertyChanged(nameof(HasSelection));

    partial void OnIsMultiSelectModeChanged(bool value) => OnPropertyChanged(nameof(CanDeleteSelected));

    partial void OnNewTypeIndexChanged(int value) => OnPropertyChanged(nameof(IsNewRailMode));

    partial void OnNewEngineOptionChanged(EngineSelectOption? value) => OnPropertyChanged(nameof(IsNewContainerEngine));

    public Task InitializeAsync(Guid? selectId = null) => ReloadAsync(selectId);

    /// <summary>
    /// Opens a portable <c>.wsm</c> from an arbitrary path (association / open
    /// dialog / cli argument) and starts it with zero configuration.
    /// </summary>
    public async Task OpenManifestAsync(string manifestPath)
    {
        try
        {
            IsBusy = true;
            var dto = await _manager.ImportAsync(manifestPath);
            await ReloadAsync(dto.Id);
            Status = _l["Status.Opened.Text"];

            if (Selected is { } vm)
            {
                await vm.PrimaryActionCommand.ExecuteAsync(null);
            }
        }
        catch (Exception ex)
        {
            GuiErrorLog.Write(ex, nameof(MainViewModel));
            Status = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Resets the creation dialog fields to their defaults.</summary>
    public void ResetNewInstance()
    {
        NewName = string.Empty;
        NewTypeIndex = 1;
        NewMemoryMb = SandboxMemoryConfiguration.DefaultMemoryMb;
        NewCpuCores = Math.Max(1, Math.Min(Environment.ProcessorCount / 2, 64));
        NewRailProgram = SandboxRecipe.DefaultRailProgram;
        NewEngineOption = NewEngineOptions.FirstOrDefault();
        NewDesktopKindOption = NewDesktopKindOptions.FirstOrDefault(o => o.Value == ContainerDesktopKind.FrameBuffer);
        NewDesktopPresent = true;
    }

    /// <summary>
    /// Creates an instance from the creation-dialog fields. Returns false (and
    /// surfaces the message in <see cref="Status"/>) when creation fails so the
    /// dialog can stay open.
    /// </summary>
    public async Task<bool> CreateFromDialogAsync()
    {
        try
        {
            IsBusy = true;

            var recipe = new SandboxRecipe
            {
                Memory = new SandboxMemoryConfiguration(
                    double.IsFinite(NewMemoryMb) ? (int)Math.Round(NewMemoryMb) : SandboxMemoryConfiguration.DefaultMemoryMb),
                Cpu = new SandboxCpuConfiguration(
                    double.IsFinite(NewCpuCores) ? (int)Math.Round(NewCpuCores) : 4),
                RailMode = NewTypeIndex == 0,
                RailProgram = string.IsNullOrWhiteSpace(NewRailProgram) ? SandboxRecipe.DefaultRailProgram : NewRailProgram.Trim(),
                Storage = SandboxStorageOptions.Default,
                ContainerImagePath = IsNewContainerEngine ? _isolation.Evaluate().ImagePath : null,
                // Only the process-isolation engine has a desktop to plan; other
                // engines keep the recipe default.
                Desktop = IsNewContainerEngine
                    ? new SandboxDesktopPlan
                    {
                        Kind = NewDesktopKindOption?.Value ?? ContainerDesktopKind.FrameBuffer,
                        InteractiveSession = NewDesktopKindOption?.Value is
                            ContainerDesktopKind.FrameBuffer or ContainerDesktopKind.WindowMirror,
                        PresentToInteractiveSession = NewDesktopPresent,
                    }
                    : SandboxDesktopPlan.Default,
            };

            var name = string.IsNullOrWhiteSpace(NewName) ? null : NewName.Trim();
            var dto = await _manager.CreateAsync(name, recipe, NewEngine);
            await ReloadAsync(dto.Id);
            Status = _l["Status.Created.Text"];
            return true;
        }
        catch (Exception ex)
        {
            GuiErrorLog.Write(ex, nameof(MainViewModel));
            Status = ex.Message;
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RefreshAsync() => await ReloadAsync(Selected?.Id);

    public void UpdateSelectedInstances(IEnumerable<SandboxInstanceViewModel> selected)
    {
        var items = selected.Distinct().ToArray();
        if (SelectedInstances.SequenceEqual(items))
        {
            return;
        }

        SelectedInstances.Clear();
        foreach (var item in items)
        {
            SelectedInstances.Add(item);
        }

        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(HasSelectedInstances));
        OnPropertyChanged(nameof(CanDeleteSelected));
    }

    public async Task DeleteSelectedAsync()
    {
        if (!CanDeleteSelected)
        {
            return;
        }

        var selected = SelectedInstances.Select(instance => (instance.Id, instance.Name)).ToArray();
        var failures = new List<string>();
        var deleted = 0;
        IsBusy = true;
        try
        {
            foreach (var instance in selected)
            {
                try
                {
                    await SessionProcessManager.EndAsync(instance.Id);
                    await _manager.DeleteAsync(instance.Id);
                    deleted++;
                }
                catch (Exception ex)
                {
                    GuiErrorLog.Write(ex, nameof(DeleteSelectedAsync));
                    failures.Add($"{instance.Name}: {ex.Message}");
                }
            }

            await ReloadAsync(null);
            Status = failures.Count == 0
                ? _l.Get("Status.BatchDeleted.Text", deleted, selected.Length)
                : _l.Get("Status.BatchDeletePartial.Text", deleted, selected.Length, failures.Count, string.Join("; ", failures));
        }
        finally
        {
            IsBusy = false;
        }
    }

    // --------------------------- Global launch list ---------------------------

    /// <summary>
    /// Adds an application to the global launch list, persists it and refreshes
    /// the visible quick-launch row.
    /// </summary>
    public void AddGlobalRailApp(RailApp app)
    {
        GlobalRailApps.Add(app);
        PersistGlobalRailApps();
        RefreshQuickLaunchRows();
    }

    public void RemoveGlobalRailApp(RailApp app)
    {
        if (GlobalRailApps.Remove(app))
        {
            PersistGlobalRailApps();
            RefreshQuickLaunchRows();
        }
    }

    private void RefreshQuickLaunchRows()
    {
        foreach (var instance in Instances)
        {
            instance.RefreshQuickLaunchPrograms();
        }
    }

    private void PersistGlobalRailApps()
    {
        try
        {
            var settings = UiSettingsStore.Load();
            UiSettingsStore.Save(settings with { QuickLaunchApps = GlobalRailApps.ToArray() });
        }
        catch (Exception ex)
        {
            GuiErrorLog.Write(ex, nameof(MainViewModel));
            Status = ex.Message;
        }
    }

    public async Task ReloadAsync(Guid? selectId)
    {
        try
        {
            IsBusy = true;
            var items = await _manager.ListAsync();
            Instances.Clear();
            foreach (var dto in items)
            {
                Instances.Add(new SandboxInstanceViewModel(_manager, this, dto, _l));
            }

            Selected = selectId is { } id
                ? Instances.FirstOrDefault(i => i.Id == id) ?? Instances.FirstOrDefault()
                : Instances.FirstOrDefault();
            UpdateSelectedInstances(Selected is { } selected
                ? new[] { selected }
                : Array.Empty<SandboxInstanceViewModel>());
        }
        catch (Exception ex)
        {
            GuiErrorLog.Write(ex, nameof(MainViewModel));
            Status = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void BuildEngines()
    {
        Engines.Clear();
        var ordered = _registry.Engines.OrderBy(engine => (int)engine.Kind).ToArray();
        var isolation = _isolation.Evaluate();

        foreach (var engine in ordered)
        {
            // Explain why process isolation is (not) offered. The command proxy
            // itself is always available; the container engine also needs an
            // accepted image, so the policy decides its UI availability.
            var reasonKey = engine.Kind == SandboxEngineKind.WindowsContainer ? isolation.ReasonKey : null;
            var available = engine.Kind == SandboxEngineKind.WindowsContainer
                ? isolation.IsSupported
                : engine.IsAvailable;
            var option = new EngineOptionViewModel(engine, _l, reasonKey, available);
            option.PropertyChanged += OnEnginePropertyChanged;
            Engines.Add(option);
        }

        // Default selection: the engine the selector would pick, i.e. the
        // available engine with the lowest SandboxEngineKind (HCS when elevated).
        var preferred = ordered.FirstOrDefault(engine => engine.IsAvailable);
        if (preferred is not null)
        {
            var option = Engines.First(o => o.Kind == preferred.Kind);
            option.IsSelected = true;
            SelectedEngine = option;
        }
        else
        {
            SelectedEngine = null;
        }
    }

    /// <summary>
    /// Rebuilds the creation dialog's engine list. The process-isolation engine
    /// (<c>WindowsContainer</c>) is only enabled when the isolation policy allows
    /// it; unavailable engines are still listed (disabled) for transparency.
    /// </summary>
    private void BuildEngineOptions()
    {
        NewEngineOptions.Clear();
        NewEngineOptions.Add(new EngineSelectOption(null, _l["EngineAutoOption.Text"], isEnabled: true));

        var isolation = _isolation.Evaluate();
        foreach (var engine in _registry.Engines.OrderBy(engine => (int)engine.Kind))
        {
            var available = engine.Kind == SandboxEngineKind.WindowsContainer
                ? isolation.IsSupported
                : engine.IsAvailable;
            var display = engine.Name;
            if (!available)
            {
                display = $"{engine.Name} — {_l["EngineUnavailable.Text"]}";
                // A bare "Unavailable" says nothing; name the reason for the
                // process-isolation engine (e.g. no compatible image found).
                if (engine.Kind == SandboxEngineKind.WindowsContainer)
                {
                    display += $" ({IsolationReason(isolation)})";
                }
            }

            NewEngineOptions.Add(new EngineSelectOption(engine.Kind, display, isEnabled: available));
        }

        NewEngineOption = NewEngineOptions.FirstOrDefault();
    }

    private void OnEnginePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(EngineOptionViewModel.IsSelected))
        {
            return;
        }

        if (sender is EngineOptionViewModel { IsSelected: true } option)
        {
            SelectedEngine = option;
            UpdateEnvironmentSummary();
        }
    }

    private void UpdateEnvironmentSummary()
    {
        var elevated = IsElevated ? _l["Common.Yes.Text"] : _l["Common.No.Text"];
        var multi = MultiInstanceAllowed ? _l["Common.Yes.Text"] : _l["Common.No.Text"];
        var engine = SelectedEngine?.Name ?? "—";
        EnvironmentSummary =
            $"{engine}   ·   {_l["Env.Elevated.Text"]}: {elevated}" +
            $"   ·   {_l["Env.MultiInstance.Text"]}: {multi}" +
            $"   ·   {_l["Env.Build.Text"]}: {BuildBranch}";
    }

    // --------------------- Process-isolation image ---------------------

    /// <summary>Windows Server images offered for process isolation (editable combo entries).</summary>
    public ObservableCollection<ContainerImageOption> ContainerImageOptions { get; }

    /// <summary>The image reference the download button imports; free text is allowed.</summary>
    [ObservableProperty] private string? _selectedContainerImageReference;

    /// <summary>Where the imported base layer is written.</summary>
    [ObservableProperty] private string _containerImageFolder;

    [ObservableProperty] private bool _isContainerImageDownloading;

    /// <summary>Download progress, 0..100.</summary>
    [ObservableProperty] private double _containerImageProgress;

    /// <summary>True outside the download stage, when no fraction is known.</summary>
    [ObservableProperty] private bool _containerImageProgressIndeterminate;

    /// <summary>The localized stage of the running download.</summary>
    [ObservableProperty] private string _containerImageProgressText = string.Empty;

    /// <summary>Bytes, speed and ETA of the running download.</summary>
    [ObservableProperty] private string _containerImageProgressDetailText = string.Empty;

    /// <summary>What the target folder currently holds.</summary>
    [ObservableProperty] private ContainerImageInstallState _containerImageInstallState;

    /// <summary>A localized summary of whether process isolation is available and why.</summary>
    [ObservableProperty] private string _containerIsolationStatus = string.Empty;

    /// <summary>Cancels the in-flight download; owned here so it survives the settings dialog.</summary>
    private CancellationTokenSource? _imageDownloadCts;

    /// <summary>True when the target folder already holds a downloaded image.</summary>
    public bool IsContainerImageInstalled => ContainerImageInstallState == ContainerImageInstallState.Installed;

    /// <summary>True when the target folder exists with content that is not a downloaded image.</summary>
    public bool IsContainerImageOccupied => ContainerImageInstallState == ContainerImageInstallState.Occupied;

    /// <summary>True when the current image can be used for process isolation.</summary>
    public bool IsProcessIsolationAvailable => _isolation.Evaluate().IsSupported;

    /// <summary>
    /// The download needs elevation (the layer APIs require it), no running
    /// download, and a target folder the importer will accept.
    /// </summary>
    public bool CanDownloadContainerImage =>
        IsElevated && !IsBusy && !IsContainerImageDownloading
        && ContainerImageInstallState == ContainerImageInstallState.Missing;

    /// <summary>Re-download and delete are available whenever no image operation runs.</summary>
    public bool CanManageContainerImage => !IsContainerImageDownloading && !IsBusy;

    /// <summary>An installed image can be selected directly or prepared for interactive desktop use.</summary>
    public bool CanUseContainerImage =>
        IsElevated && !IsBusy && !IsContainerImageDownloading && IsContainerImageInstalled;

    partial void OnIsContainerImageDownloadingChanged(bool value) => RefreshContainerImageActions();

    partial void OnIsElevatedChanged(bool value) => RefreshContainerImageActions();

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanDeleteSelected));
        RefreshContainerImageActions();
    }

    partial void OnContainerImageInstallStateChanged(ContainerImageInstallState value)
    {
        OnPropertyChanged(nameof(IsContainerImageInstalled));
        OnPropertyChanged(nameof(IsContainerImageOccupied));
        RefreshContainerImageActions();
    }

    private void RefreshContainerImageActions()
    {
        OnPropertyChanged(nameof(CanDownloadContainerImage));
        OnPropertyChanged(nameof(CanManageContainerImage));
        OnPropertyChanged(nameof(CanUseContainerImage));
    }

    partial void OnSelectedContainerImageReferenceChanged(string? value)
        => ContainerImageFolder = ContainerImagePaths.GetDefaultLayerPath(value);

    partial void OnContainerImageFolderChanged(string value)
        => RefreshContainerImageInstallState();

    /// <summary>Re-reads what the target folder holds (installed / occupied / free).</summary>
    private void RefreshContainerImageInstallState()
        => ContainerImageInstallState = ContainerImagePaths.GetInstallState(ContainerImageFolder);

    /// <summary>
    /// Downloads and prepares the selected Windows Server base image, then makes
    /// it the engine's image for this process and persists it for the next run.
    /// </summary>
    [RelayCommand]
    private async Task DownloadContainerImageAsync()
    {
        if (!CanDownloadContainerImage || string.IsNullOrWhiteSpace(SelectedContainerImageReference))
        {
            return;
        }

        await RunImageDownloadAsync(replaceExisting: false);
    }

    /// <summary>Stages a new download and replaces the installed image only after success.</summary>
    [RelayCommand]
    private async Task RedownloadContainerImageAsync()
    {
        if (!CanManageContainerImage || string.IsNullOrWhiteSpace(SelectedContainerImageReference))
        {
            return;
        }

        await RunImageDownloadAsync(replaceExisting: true);
    }

    /// <summary>Cancels the running download; the partial layer is removed.</summary>
    [RelayCommand]
    private void CancelContainerImageDownload() => _imageDownloadCts?.Cancel();

    /// <summary>Deletes the image in the target folder (best effort) and refreshes the state.</summary>
    [RelayCommand]
    private void DeleteContainerImage()
    {
        try
        {
            if (Directory.Exists(ContainerImageFolder))
            {
                Directory.Delete(ContainerImageFolder, recursive: true);
            }

            Status = _l["ContainerImageDeleted.Text"];
        }
        catch (Exception ex)
        {
            GuiErrorLog.Write(ex, nameof(MainViewModel));
            Status = _l.Get("ContainerImageDeleteFailed.Text", ex.Message);
        }
        finally
        {
            RefreshContainerImageInstallState();
        }
    }

    /// <summary>Selects an already-installed image without downloading it again.</summary>
    [RelayCommand]
    private void UseContainerImage()
    {
        if (!CanUseContainerImage)
        {
            return;
        }

        try
        {
            Status = SelectContainerImage(ContainerImageFolder)
                ? _l.Get("ContainerImageSelected.Text", ContainerImageFolder)
                : _l["ContainerImageError.Incompatible.Text"];
        }
        catch (Exception ex)
        {
            GuiErrorLog.Write(ex, nameof(MainViewModel));
            Status = _l.Get("ContainerImageUseFailed.Text", ex.Message);
        }
    }

    /// <summary>Installs interactive logon and the desktop agent into an installed image.</summary>
    [RelayCommand]
    private async Task PrepareContainerDesktopAsync()
    {
        if (!CanUseContainerImage)
        {
            return;
        }

        try
        {
            IsBusy = true;
            Status = _l["ContainerDesktopPreparing.Text"];
            await Task.Run(() =>
            {
                var layers = _services.GetRequiredService<IWcowLayerService>();
                var customizer = _services.GetRequiredService<IContainerImageCustomizer>();
                WcowLayerRelease.ReleaseImageLocks(
                    layers,
                    ContainerImageFolder,
                    UiSettingsStore.Load().ResolveConfigDataFolder());
                customizer.EnableDesktopSession(ContainerImageFolder);
            });

            Status = SelectContainerImage(ContainerImageFolder)
                ? _l["ContainerDesktopPrepared.Text"]
                : _l["ContainerImageError.Incompatible.Text"];
        }
        catch (Exception ex)
        {
            GuiErrorLog.Write(ex, nameof(MainViewModel));
            Status = _l.Get("ContainerDesktopPrepareFailed.Text", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool SelectContainerImage(string layerPath)
    {
        var path = Path.GetFullPath(layerPath);
        var previous = Environment.GetEnvironmentVariable(WindowsContainerEngineOptions.ImageOverrideVariable);
        Environment.SetEnvironmentVariable(WindowsContainerEngineOptions.ImageOverrideVariable, path);
        _isolation.Invalidate();
        var support = _isolation.Evaluate();
        if (!support.IsSupported || !string.Equals(support.ImagePath, path, StringComparison.OrdinalIgnoreCase))
        {
            Environment.SetEnvironmentVariable(WindowsContainerEngineOptions.ImageOverrideVariable, previous);
            _isolation.Invalidate();
            BuildEngines();
            BuildEngineOptions();
            UpdateContainerIsolationStatus();
            return false;
        }

        try
        {
            var current = UiSettingsStore.Load();
            UiSettingsStore.Save(current with { ContainerBaseImagePath = path });
        }
        catch
        {
            // The current process still uses the selected image when persistence fails.
        }

        BuildEngines();
        BuildEngineOptions();
        UpdateContainerIsolationStatus();
        return true;
    }

    private async Task RunImageDownloadAsync(bool replaceExisting)
    {
        _imageDownloadCts = new CancellationTokenSource();
        var ct = _imageDownloadCts.Token;
        string? staging = null;
        try
        {
            IsContainerImageDownloading = true;
            ContainerImageProgress = 0;
            ContainerImageProgressIndeterminate = true;
            ContainerImageProgressText = _l["ContainerImageStarting.Text"];
            ContainerImageProgressDetailText = string.Empty;
            Status = _l["Status.ImageImporting.Text"];

            var reference = SelectedContainerImageReference!;
            var destination = Path.GetFullPath(ContainerImageFolder);
            staging = replaceExisting
                ? destination.TrimEnd('\\', '/') + ".wsm-staging-" + Guid.NewGuid().ToString("N") + ".tmp"
                : null;
            var importPath = staging ?? destination;
            var progress = CreateImageImportProgress();
            var path = await Task.Run(
                () => _imageImporter.ImportBaseLayerAsync(reference, importPath, progress, ct), ct);

            if (staging is not null)
            {
                await Task.Run(() => ReplaceDownloadedImage(staging, destination, ct), ct);
                path = destination;
            }

            // Effective immediately (the engine reads the override at start) and
            // persisted so it survives a restart.
            Environment.SetEnvironmentVariable(WindowsContainerEngineOptions.ImageOverrideVariable, path);
            try
            {
                var current = UiSettingsStore.Load();
                UiSettingsStore.Save(current with { ContainerBaseImagePath = path });
            }
            catch
            {
                // Persisting is best effort; the running process still uses it.
            }

            _isolation.Invalidate();
            BuildEngines();
            BuildEngineOptions();
            UpdateContainerIsolationStatus();
            Status = _l.Get("Status.ImageImported.Text", path);
        }
        catch (OperationCanceledException) when (_imageDownloadCts is { IsCancellationRequested: true })
        {
            Status = _l["ContainerImageCancelled.Text"];
        }
        catch (OperationCanceledException)
        {
            // Not a user cancel: an HTTP timeout surfaces as TaskCanceledException.
            Status = _l.Get("ContainerImageError.Network.Text", SelectedContainerImageReference ?? string.Empty);
        }
        catch (HttpRequestException)
        {
            Status = _l.Get("ContainerImageError.Network.Text", SelectedContainerImageReference ?? string.Empty);
        }
        catch (SandboxValidationException)
        {
            Status = _l.Get("ContainerImageError.FolderNotEmpty.Text", ContainerImageFolder);
        }
        catch (Exception ex)
        {
            GuiErrorLog.Write(ex, nameof(MainViewModel));
            Status = _l.Get("ContainerImageError.Generic.Text", ex.Message);
        }
        finally
        {
            if (staging is not null)
            {
                await Task.Run(() => TryDeleteDirectory(staging));
            }

            _imageDownloadCts?.Dispose();
            _imageDownloadCts = null;
            IsContainerImageDownloading = false;
            ContainerImageProgressIndeterminate = false;
            ContainerImageProgressText = string.Empty;
            ContainerImageProgressDetailText = string.Empty;
            RefreshContainerImageInstallState();
        }
    }

    private static void ReplaceDownloadedImage(string staging, string destination, CancellationToken ct)
    {
        var mutexName = "Global\\Wsm.ContainerImage." + Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(destination).ToUpperInvariant())));
        using var mutex = new Mutex(false, mutexName);
        var acquired = false;
        try
        {
            acquired = mutex.WaitOne(TimeSpan.FromSeconds(30));
        }
        catch (AbandonedMutexException)
        {
            acquired = true;
        }
        if (!acquired)
        {
            throw new IOException($"Timed out waiting to replace the container image '{destination}'.");
        }

        var backup = destination.TrimEnd('\\', '/') + ".wsm-backup-" + Guid.NewGuid().ToString("N") + ".tmp";
        var movedExisting = false;
        try
        {
            ct.ThrowIfCancellationRequested();
            if (Directory.Exists(destination))
            {
                Directory.Move(destination, backup);
                movedExisting = true;
            }

            ct.ThrowIfCancellationRequested();
            CommitDownloadedImage(staging, destination);
        }
        catch
        {
            if (movedExisting && Directory.Exists(backup) && !Directory.Exists(destination))
            {
                Directory.Move(backup, destination);
            }

            throw;
        }
        finally
        {
            mutex.ReleaseMutex();
        }

        if (movedExisting)
        {
            TryDeleteDirectory(backup);
        }
    }

    private static void CommitDownloadedImage(string staging, string destination)
        => Directory.Move(staging, destination);

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Best effort; this is always a unique path owned by this operation.
        }
    }

    /// <summary>
    /// Reports importer progress into the dialog (stage, bar, bytes/speed/ETA)
    /// and mirrors it into the main window status area, so closing the settings
    /// dialog neither cancels nor hides the operation. Reopening the dialog
    /// re-binds to these same properties.
    /// </summary>
    private Progress<ContainerImageImportProgress> CreateImageImportProgress()
    {
        var stopwatch = Stopwatch.StartNew();
        var lastSample = stopwatch.Elapsed;
        long lastBytes = 0;
        double smoothedBytesPerSecond = 0;

        return new Progress<ContainerImageImportProgress>(report =>
        {
            ContainerImageProgressText = _l[$"ContainerImageStage.{report.StageKind}.Text"];
            ContainerImageProgressIndeterminate = report.Fraction is null;
            if (report.Fraction is { } fraction)
            {
                ContainerImageProgress = fraction * 100;
            }

            if (report is { StageKind: ContainerImageImportStage.Downloading, BytesReceived: { } received })
            {
                var now = stopwatch.Elapsed;
                var elapsed = now - lastSample;
                if (elapsed >= TimeSpan.FromMilliseconds(500))
                {
                    // Exponentially smoothed speed so the ETA does not jitter.
                    var instant = (received - lastBytes) / elapsed.TotalSeconds;
                    smoothedBytesPerSecond = smoothedBytesPerSecond <= 0
                        ? instant
                        : (smoothedBytesPerSecond * 0.7) + (instant * 0.3);
                    lastBytes = received;
                    lastSample = now;

                    ContainerImageProgressDetailText = report.TotalBytes is { } totalBytes
                        ? _l.Get(
                            "ContainerImageProgress.Detail.Text",
                            FormatBytes(received),
                            FormatBytes(totalBytes),
                            $"{FormatBytes((long)Math.Max(0, smoothedBytesPerSecond))}/s",
                            FormatEta(totalBytes - received, smoothedBytesPerSecond))
                        : _l.Get("ContainerImageProgress.BytesOnly.Text", FormatBytes(received));
                }
            }
            else
            {
                ContainerImageProgressDetailText = string.Empty;
            }

            Status = string.IsNullOrEmpty(ContainerImageProgressDetailText)
                ? ContainerImageProgressText
                : $"{ContainerImageProgressText} — {ContainerImageProgressDetailText}";
        });
    }

    private static string FormatBytes(long bytes)
        => bytes >= 1L << 30
            ? $"{bytes / 1073741824.0:0.#} GB"
            : $"{bytes / 1048576.0:0} MB";

    private string FormatEta(long remainingBytes, double bytesPerSecond)
    {
        if (bytesPerSecond <= 0 || remainingBytes <= 0)
        {
            return "—";
        }

        var seconds = remainingBytes / bytesPerSecond;
        return seconds >= 90
            ? _l.Get("ContainerImageProgress.EtaMinutes.Text", (int)Math.Ceiling(seconds / 60))
            : _l.Get("ContainerImageProgress.EtaSeconds.Text", Math.Max(1, (int)Math.Round(seconds)));
    }

    /// <summary>Re-evaluates and localizes the process-isolation status line.</summary>
    private void UpdateContainerIsolationStatus()
    {
        var support = _isolation.Evaluate();
        var state = support.IsSupported ? _l["Container.Available.Text"] : _l["Container.Unavailable.Text"];
        var image = support.ImageBuild?.ToString() ?? "—";
        ContainerIsolationStatus =
            $"{state} — {IsolationReason(support)}{Environment.NewLine}" +
            _l.Get("Container.Versions.Text", support.HostBuild, image);
        OnPropertyChanged(nameof(IsProcessIsolationAvailable));
    }

    /// <summary>The localized reason (<c>Container.Reason.*</c>) behind an isolation-policy verdict.</summary>
    private string IsolationReason(ContainerIsolationSupport support) => _l[support.ReasonKey];

    /// <summary>
    /// Routes a session-process exit (raised on a thread-pool thread) to the
    /// current view model for that sandbox, on the UI thread. View models are
    /// recreated on every refresh, so the single subscription lives here.
    /// </summary>
    private void OnSessionEnded(Guid id, int exitCode, string output)
    {
        _dispatcher.TryEnqueue(() =>
            Instances.FirstOrDefault(instance => instance.Id == id)
                ?.OnSessionProcessEnded(exitCode, output));
    }
}
