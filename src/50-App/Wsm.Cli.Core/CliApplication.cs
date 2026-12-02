using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Wsm.Domain;
using Wsm.Domain.Exceptions;
using Wsm.Domain.ValueObjects;
using Wsm.Application;
using Wsm.Connection.ContainerDesktop;
using Wsm.Container.Images;
using Wsm.Engines.Abstractions;
using Wsm.Host.Elevation;
using Wsm.Hcs.Storage;
using Wsm.Hcs.Layout;
using Wsm.Host.Policy;
using Wsm.Localization;
using Wsm.Persistence;
using Wsm.Service.Client;
using Wsm.Service.Contracts;
using Wsm.Service.Contracts.Internal;

namespace Wsm.Cli;

/// <summary>
/// The command line front end over the application layer. It resolves the
/// application, engine registry, policy and elevation ports from the host's
/// <see cref="IServiceProvider"/> and exposes the same command surface as the
/// legacy CLI (minus the HCS/layer diagnostics, which belonged to the old
/// infrastructure).
/// </summary>
public sealed class CliApplication
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        TypeInfoResolver = CliJsonContext.Default,
    };

    private readonly ISandboxManager _manager;
    private readonly ISandboxEngineRegistry _registry;
    private readonly IMultiInstancePolicy _multiInstancePolicy;
    private readonly IElevationService _elevation;
    private readonly IStringLocalizer<WindowsSandboxManagerResource> _localizer;
    private readonly IWsmServiceClient? _serviceClient;
    private readonly IContainerImageImporter? _imageImporter;
    private readonly IContainerImageCustomizer? _imageCustomizer;
    private readonly IWcowLayerService? _wcowLayers;
    private readonly IHcsHostLayout? _hcsLayout;

    /// <summary>
    /// The client-side RDP entry point. <c>connect</c> presents the session in
    /// this process, even when the live VM is owned by the agent service: only
    /// the connection parameters are sourced from the service (see
    /// <c>connect</c>), the session itself is never proxied. Hosts that cannot
    /// present a GUI session (Native AOT) register a process-forwarding
    /// implementation instead.
    /// </summary>
    private readonly ISessionLauncher? _sessionLauncher;

    /// <summary>
    /// Container-desktop viewer. The WinForms implementation lives in the GUI
    /// companion host; the Native AOT CLI forwards to that process.
    /// </summary>
    private readonly ICliDesktopView? _desktopView;

    private IWsmServiceClient? _service;
    private bool _serviceResolved;

    public CliApplication(IServiceProvider provider)
    {
        _manager = provider.GetRequiredService<ISandboxManager>();
        _registry = provider.GetRequiredService<ISandboxEngineRegistry>();
        _multiInstancePolicy = provider.GetRequiredService<IMultiInstancePolicy>();
        _elevation = provider.GetRequiredService<IElevationService>();
        _localizer = provider.GetRequiredService<IStringLocalizer<WindowsSandboxManagerResource>>();
        _sessionLauncher = provider.GetService<ISessionLauncher>();

        // VM hosting lives in the agent. Definitions still resolve locally; every
        // engine operation is an agent proxy RPC.
        _serviceClient = provider.GetService<IWsmServiceClient>();
        _imageImporter = provider.GetService<IContainerImageImporter>();
        _imageCustomizer = provider.GetService<IContainerImageCustomizer>();
        _wcowLayers = provider.GetService<IWcowLayerService>();
        _hcsLayout = provider.GetService<IHcsHostLayout>();
        _desktopView = provider.GetService<ICliDesktopView>();
    }

    public async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintHelp();
            return 0;
        }

        var command = args[0].ToLowerInvariant();
        var rest = args.Skip(1).ToArray();
        var options = ParseOptions(rest);
        var positional = Positional(rest);
        var quiet = options.ContainsKey("quiet");

        try
        {
            switch (command)
            {
                case "env":
                    return Env();

                case "list":
                    return WriteJson(await _manager.ListAsync());

                case "running":
                    return await RunningAsync(options);

                case "create":
                    return await CreateAsync(options);

                case "show":
                    return WriteJson(await _manager.GetAsync(RequireGuid(positional, 0)));

                case "start":
                    return await StartAsync(positional, options);

                case "host":
                    return await HostAsync(positional, options);

                case "multiconnect":
                    return await MultiConnectAsync(positional, options);

                case "stop":
                    return await StopAsync(positional, options);

                case "connect":
                    return await ConnectAsync(positional, options);

                case "ip":
                    return await IpAsync(positional, options);

                case "exec":
                    return await ExecAsync(positional, options);

                case "share":
                    return await ShareAsync(positional, options);

                case "checkpoint":
                    return await CheckpointAsync(positional, options);

                case "service":
                    return await ServiceAsync(positional, options);

                case "image":
                    return await ImageAsync(positional, options);

                case "desktop":
                    return await DesktopAsync(positional, options);

                case "desktop-view":
                    return DesktopViewAsync(options);

                case "multi":
                    return Multi(options);

                case "elevate":
                    return Elevate();

                default:
                    Console.Error.WriteLine($"Unknown command '{command}'.");
                    PrintHelp();
                    return 2;
            }
        }
        catch (SandboxNotFoundException)
        {
            return ReportError(_localizer["SandboxNotFound"], quiet);
        }
        catch (SandboxBackendException ex) when (IsForced(options) && ex.HResult == WsmServiceStatus.ServerUnavailable)
        {
            // --service was forced and the agent pipe did not answer: keep the
            // original error, then add the actionable follow-up the raw message
            // lacks (the auto-detect path degrades to in-process instead).
            Console.Error.WriteLine($"Error: {ex.Message}");
            return ReportError(
                "WsmAgent/tray is not available; check 'wsm service status', start the service " +
                "('wsm service start') or run the owner tray as Administrator " +
                "('Wsm.Service.Host.exe --user').",
                quiet);
        }
        catch (Exception ex)
        {
            return ReportError($"Error: {ex.Message}", quiet);
        }
    }

    /// <summary>
    /// Reports a failure. In quiet mode (a desktop shortcut launching the CLI
    /// with a hidden console) the message is also surfaced in a message box, so
    /// the user sees why the connection did not open instead of nothing.
    /// </summary>
    private static int ReportError(string message, bool quiet)
    {
        Console.Error.WriteLine(message);
        if (quiet)
        {
            ConsoleWindow.ShowError(message);
        }

        return 1;
    }

    private int Env()
    {
        var engine = ActiveEngine();
        if (engine is null)
        {
            Console.WriteLine(_localizer["EngineUnavailable"]);
        }
        else
        {
            Console.WriteLine($"Engine      : {engine.Name}");
            Console.WriteLine($"Kind        : {engine.Kind}");
            Console.WriteLine($"Available   : {engine.IsAvailable}");
            Console.WriteLine($"Capabilities: {ToJson(engine.Capabilities)}");
        }

        Console.WriteLine($"Elevated    : {_elevation.IsElevated}");
        Console.WriteLine($"BuildBranch : {_multiInstancePolicy.CurrentBuildBranch ?? "<unknown>"}");
        Console.WriteLine($"Multi-instance allowed : {_multiInstancePolicy.AllowsMultipleInstances}");

        Console.WriteLine("Engines     :");
        foreach (var candidate in _registry.Engines.OrderBy(candidate => (int)candidate.Kind))
        {
            Console.WriteLine(
                $"  {candidate.Kind,-18} {candidate.Name}  [{(candidate.IsAvailable ? "available" : "unavailable")}]");
        }

        return 0;
    }

    private ISandboxEngine? ActiveEngine()
        => _registry.Engines
            .Where(engine => engine.IsAvailable)
            .OrderBy(engine => (int)engine.Kind)
            .FirstOrDefault();

    private async Task<int> CreateAsync(Dictionary<string, string?> options)
    {
        var recipe = BuildRecipe(options);
        var engine = ParseEngine(options.GetValueOrDefault("engine"));
        var dto = await _manager.CreateAsync(options.GetValueOrDefault("name"), recipe, engine);
        Console.WriteLine($"Created sandbox {dto.Id} (engine={dto.Engine?.ToString() ?? "auto"})");
        return 0;
    }

    /// <summary>
    /// Resolves the optional <c>--engine</c> selector. Absent/unknown means
    /// "let the selector pick" (the lowest available <see cref="SandboxEngineKind"/>).
    /// </summary>
    private static SandboxEngineKind? ParseEngine(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        null or "" or "default" or "auto" => null,
        "hcs" or "hcs-sandbox" => SandboxEngineKind.HcsSandbox,
        "wsb" or "udk" or "windows-sandbox" or "windowssandbox" => SandboxEngineKind.WindowsSandbox,
        "container" or "windows-container" or "windowscontainer" => SandboxEngineKind.WindowsContainer,
        _ => null,
    };

    private async Task<int> StartAsync(List<string> positional, Dictionary<string, string?> options)
    {
        var mode = options.ContainsKey("remoteapp") ? SandboxConnectionMode.RemoteApp : SandboxConnectionMode.FullDesktop;
        var id = RequireGuid(positional, 0);

        return await WithServiceAsync(
            options,
            async service =>
            {
                SandboxRuntimeInfo runtime;
                try
                {
                    runtime = await service.StartAsync(id, mode);
                }
                catch (MultipleInstancesNotAllowedException)
                {
                    Console.Error.WriteLine(_localizer["MultipleInstances"]);
                    return 1;
                }

                Console.WriteLine($"Started sandbox {id} (state={SandboxState.Running})");
                Console.WriteLine($"  vm={runtime.VmId} transport={runtime.Transport} rail={runtime.RailMode}");
                Console.WriteLine($"  pipe={runtime.NamedPipeEndpoint} user={runtime.UserName}");
                return 0;
            },
            async () =>
            {
                SandboxInstanceDto dto;
                try
                {
                    dto = await _manager.StartAsync(id, mode);
                }
                catch (MultipleInstancesNotAllowedException)
                {
                    Console.Error.WriteLine(_localizer["MultipleInstances"]);
                    return 1;
                }

                Console.WriteLine($"Started sandbox {dto.Id} (state={dto.State})");
                if (dto.Runtime is not null)
                {
                    Console.WriteLine($"  vm={dto.Runtime.VmId} transport={dto.Runtime.Transport} rail={dto.Runtime.RailMode}");
                    Console.WriteLine($"  pipe={dto.Runtime.NamedPipeEndpoint} user={dto.Runtime.UserName}");
                }

                return 0;
            });
    }

    /// <summary>
    /// Routes the read of the running instance ids: through the agent service when
    /// it is available (or <c>--service</c> was passed), otherwise in-process.
    /// </summary>
    private async Task<int> RunningAsync(Dictionary<string, string?> options)
        => await WithServiceAsync(
            options,
            async service => WriteJson(await service.EnumerateAsync()),
            async () => WriteJson(await _manager.ListRunningAsync()));

    private async Task<int> StopAsync(List<string> positional, Dictionary<string, string?> options)
    {
        var id = RequireGuid(positional, 0);

        return await WithServiceAsync(
            options,
            async service =>
            {
                await service.StopAsync(id);
                Console.WriteLine("Stopped.");
                return 0;
            },
            async () =>
            {
                await _manager.StopAsync(id);
                Console.WriteLine("Stopped.");
                return 0;
            });
    }

    private async Task<int> IpAsync(List<string> positional, Dictionary<string, string?> options)
    {
        var id = RequireGuid(positional, 0);

        return await WithServiceAsync(
            options,
            async service => WriteJson(await service.GetIpAddressesAsync(id)),
            async () => WriteJson(await _manager.GetIpAddressesAsync(id)));
    }

    /// <summary>
    /// Starts a sandbox and keeps this process alive (holding the engine's
    /// compute-system handle) until Ctrl+C. Because the HCS configuration sets
    /// <c>ShouldTerminateOnLastHandleClosed</c>, a plain <c>start</c> tears the
    /// sandbox down the moment the CLI exits; this command keeps it running
    /// outside the GUI.
    /// </summary>
    private async Task<int> HostAsync(List<string> positional, Dictionary<string, string?> options)
    {
        var mode = options.ContainsKey("remoteapp") ? SandboxConnectionMode.RemoteApp : SandboxConnectionMode.FullDesktop;

        SandboxInstanceDto dto;
        try
        {
            dto = await _manager.StartAsync(RequireGuid(positional, 0), mode);
        }
        catch (MultipleInstancesNotAllowedException)
        {
            Console.Error.WriteLine(_localizer["MultipleInstances"]);
            return 1;
        }

        Console.WriteLine($"Started sandbox {dto.Id} (state={dto.State}); holding until Ctrl+C.");
        if (dto.Runtime is not null)
        {
            Console.WriteLine($"  user={dto.Runtime.UserName} password={(string.IsNullOrEmpty(dto.Runtime.Password) ? "<none>" : "<set>")}");
        }

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            completion.TrySetResult();
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => completion.TrySetResult();

        await completion.Task;

        await _manager.StopAsync(dto.Id);
        Console.WriteLine("Stopped.");
        return 0;
    }

    /// <summary>
    /// Diagnostic verb (not part of the supported command surface): starts and
    /// connects several sandboxes from this single process, mirroring how the
    /// GUI hosts every session in its own process. Each chain is
    /// start-then-auto-connect, exactly like the GUI's primary action. The
    /// process holds for a while so session events (connect/disconnect) can be
    /// observed in <c>rdp-events.log</c> and via <c>qwinsta</c>.
    /// </summary>
    private async Task<int> MultiConnectAsync(List<string> positional, Dictionary<string, string?> options)
    {
        if (positional.Count < 2)
        {
            Console.Error.WriteLine("Usage: wsm multiconnect <id> <id> [<id>...] [--stagger] [--hold <seconds>]");
            return 2;
        }

        var stagger = options.ContainsKey("stagger");
        var holdSeconds = int.TryParse(options.GetValueOrDefault("hold"), out var h) ? h : 120;

        var ids = positional.Select(Guid.Parse).ToArray();
        if (stagger)
        {
            // Sequential chains: start and connect one sandbox at a time, letting
            // each logon settle before the next begins.
            foreach (var id in ids)
            {
                try
                {
                    Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] starting {id}");
                    var dto = await _manager.StartAsync(id, SandboxConnectionMode.FullDesktop);
                    Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] started {dto.Name} (state={dto.State}); auto-connecting");
                    var connect = _manager.ConnectAsync(id, SandboxConnectionMode.FullDesktop);
                    _ = connect.ContinueWith(
                        t => Console.Error.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] session for {dto.Name} ended: {(t.IsFaulted ? t.Exception!.GetBaseException().Message : "window closed")}"),
                        TaskContinuationOptions.ExecuteSynchronously);
                    Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] letting the logon settle for 45s");
                    await Task.Delay(TimeSpan.FromSeconds(45));
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] chain for {id} failed: {ex.GetBaseException().Message}");
                }
            }

            Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] holding {holdSeconds}s");
            await Task.Delay(TimeSpan.FromSeconds(holdSeconds));
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] closing all sessions");
            _sessionLauncher?.CloseAll();
            return 0;
        }

        var chains = ids
            .Select(id => Task.Run(async () =>
            {
                try
                {
                    Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] starting {id}");
                    var dto = await _manager.StartAsync(id, SandboxConnectionMode.FullDesktop);
                    Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] started {dto.Name} (state={dto.State}); auto-connecting");
                    await _manager.ConnectAsync(id, SandboxConnectionMode.FullDesktop);
                    Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] session window for {dto.Name} closed");
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] chain for {id} failed: {ex.GetBaseException().Message}");
                }
            }))
            .ToArray();

        // Hold while the session windows live, like the GUI does.
        await Task.Delay(TimeSpan.FromSeconds(holdSeconds));
        Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] closing all sessions");
        _sessionLauncher?.CloseAll();
        await Task.WhenAll(chains);
        return 0;
    }

    private async Task<int> ExecAsync(List<string> positional, Dictionary<string, string?> options)
    {
        if (positional.Count < 2)
        {
            Console.Error.WriteLine("Usage: wsm exec <id> <command>");
            return 2;
        }

        var id = Guid.Parse(positional[0]);
        // The guest receives the joined text as a raw command line, so tokens
        // containing spaces (e.g. "HKLM\...\Terminal Server") must be re-quoted:
        // argv parsing consumed the original quotes before they reached us.
        var command = string.Join(' ', positional.Skip(1).Select(QuoteIfNeeded));

        return await WithServiceAsync(
            options,
            async service =>
            {
                var result = await service.ExecuteAsync(id, command);
                Console.WriteLine($"Exit code: {result.ExitCode}");
                return result.ExitCode;
            },
            async () =>
            {
                var exitCode = await _manager.ExecuteAsync(id, command);
                Console.WriteLine($"Exit code: {exitCode}");
                return exitCode;
            });
    }

    private static string QuoteIfNeeded(string arg) => arg.Contains(' ') ? $"\"{arg}\"" : arg;

    private async Task<int> ShareAsync(List<string> positional, Dictionary<string, string?> options)
    {
        if (positional.Count < 2)
        {
            Console.Error.WriteLine("Usage: wsm share <id> <hostPath> [sandboxPath] [--rw]");
            return 2;
        }

        var id = Guid.Parse(positional[0]);
        var host = positional[1];
        var sandbox = positional.Count > 2 ? positional[2] : string.Empty;
        var readOnly = !options.ContainsKey("rw");
        var folder = new MappedFolder(host, sandbox, readOnly);

        return await WithServiceAsync(
            options,
            async service =>
            {
                await service.MapFolderAsync(id, folder);
                Console.WriteLine("Folder mapped.");
                return 0;
            },
            async () =>
            {
                await _manager.MapFolderAsync(id, folder);
                Console.WriteLine("Folder mapped.");
                return 0;
            });
    }

    private async Task<int> CheckpointAsync(List<string> positional, Dictionary<string, string?> options)
    {
        if (positional.Count == 0)
        {
            Console.Error.WriteLine("Usage: wsm checkpoint save <id> <name> [--template] | list <id> | restore <id> <checkpointId>");
            return 2;
        }

        try
        {
            switch (positional[0].ToLowerInvariant())
            {
                case "save":
                {
                    var id = Guid.Parse(positional[1]);
                    var name = positional.Count > 2 ? positional[2] : $"checkpoint-{DateTime.Now:yyyyMMdd-HHmmss}";
                    var type = options.ContainsKey("template") ? SandboxCheckpointType.Template : SandboxCheckpointType.FullState;
                    var checkpoint = await _manager.SaveCheckpointAsync(id, name, type);
                    return WriteJson(checkpoint);
                }

                case "list":
                    return WriteJson(await _manager.ListCheckpointsAsync(Guid.Parse(positional[1])));

                case "restore":
                {
                    var id = Guid.Parse(positional[1]);
                    var checkpointId = Guid.Parse(positional[2]);
                    var newId = await _manager.RestoreCheckpointAsync(id, checkpointId);
                    Console.WriteLine($"Restored as {newId}");
                    return 0;
                }

                default:
                    Console.Error.WriteLine("Unknown checkpoint subcommand.");
                    return 2;
            }
        }
        catch (SandboxNotSupportedException)
        {
            Console.Error.WriteLine(_localizer["CheckpointNotSupported"]);
            return 1;
        }
    }

    private int Multi(Dictionary<string, string?> options)
    {
        Console.WriteLine($"BuildBranch   : {_multiInstancePolicy.CurrentBuildBranch ?? "<unknown>"}");
        Console.WriteLine($"Allowed       : {_multiInstancePolicy.AllowsMultipleInstances}");

        if (options.ContainsKey("enable"))
        {
            Console.WriteLine("WARNING: This changes a machine-wide Windows registry value (BuildBranch).");
            if (!_multiInstancePolicy.TryEnable(out var enableMessage))
            {
                Console.Error.WriteLine(enableMessage);
                return 1;
            }

            Console.WriteLine(enableMessage);
        }
        else if (options.ContainsKey("disable"))
        {
            if (!_multiInstancePolicy.TryRestore("ge_release", out var restoreMessage))
            {
                Console.Error.WriteLine(restoreMessage);
                return 1;
            }

            Console.WriteLine(restoreMessage);
        }

        return 0;
    }

    private int Elevate()
    {
        if (_elevation.IsElevated)
        {
            Console.WriteLine("Already elevated.");
            return 0;
        }

        if (_elevation.TryRelaunchElevated())
        {
            Console.WriteLine("Relaunched elevated; continue in the new window.");
            return 0;
        }

        Console.Error.WriteLine(_localizer["ElevationRequired"]);
        return 1;
    }

    /// <summary>
    /// Decides whether a routable command should send its instructions through
    /// the tray proxy. <c>--service</c> forces the proxy; <c>--local</c> is a
    /// compatibility no-op because the control plane has no local engine. By
    /// default the tray proxy is probed once per invocation and started on
    /// demand. Returns <c>null</c> only when the proxy cannot be started, leaving
    /// the caller to use the definition/application layer's agent proxies.
    /// </summary>
    private async Task<IWsmServiceClient?> TryGetServiceAsync(Dictionary<string, string?> options)
    {
        if (_serviceClient is null)
        {
            return null;
        }

        if (IsForcedLocal(options))
        {
            return null;
        }

        if (IsForced(options))
        {
            return _serviceClient;
        }

        if (!_serviceResolved)
        {
            _service = await _serviceClient.EnsureAvailableAsync() ? _serviceClient : null;
            _serviceResolved = true;
        }

        return _service;
    }

    private static bool IsForced(Dictionary<string, string?> options) => options.ContainsKey("service");

    private static bool IsForcedLocal(Dictionary<string, string?> options) => options.ContainsKey("local");

    /// <summary>
    /// Runs <paramref name="viaService"/> when the tray proxy serves the call,
    /// otherwise <paramref name="inProcess"/>. The latter still uses the agent
    /// command proxies; it never hosts a VM. A proxy that turns out to be
    /// unreachable degrades to that proxy path, while domain exceptions surface
    /// unchanged.
    /// </summary>
    private async Task<int> WithServiceAsync(
        Dictionary<string, string?> options,
        Func<IWsmServiceClient, Task<int>> viaService,
        Func<Task<int>> inProcess)
    {
        var service = await TryGetServiceAsync(options);
        if (service is null)
        {
            return await inProcess();
        }

        try
        {
            return await viaService(service);
        }
        catch (SandboxBackendException ex) when (!IsForced(options) && ex.HResult == WsmServiceStatus.ServerUnavailable)
        {
            // The agent went away between the probe and the call: fall back.
            return await inProcess();
        }
    }

    /// <summary>
    /// Opens the user-visible RDP session for a running sandbox.
    /// <para>
    /// In service mode the live VM (and, for the UDK/Windows Sandbox engine, its
    /// process-local running reference) belongs to the agent process, so the
    /// in-process path cannot attach to it. The connection parameters are read
    /// from the agent instead (<see cref="IWsmServiceClient.PrepareConnectAsync"/>),
    /// then the session is presented <b>here</b> through
    /// <see cref="ISessionLauncher"/>: only the parameters are sourced from the
    /// service, the RDP/ActiveX session is never proxied (plan §8.5). When the
    /// service is absent the in-process <see cref="ISandboxManager.ConnectAsync"/>
    /// path is used unchanged.
    /// </para>
    /// </summary>
    /// <summary>
    /// <c>wsm desktop [&lt;id&gt;] [--attach] [--stop] [--input "&lt;command&gt;"]
    /// [--compute-system &lt;id&gt; --container-root &lt;path&gt;]</c> - the container
    /// desktop channel.
    /// <para>
    /// <c>--attach</c> presents the desktop as a window in the <b>interactive
    /// session</b>; without it the command only verifies that frames flow.
    /// <c>--compute-system/--container-root</c> attach to a container this process
    /// does not manage (tooling, or a container owned by the agent service).
    /// </para>
    /// </summary>
    private async Task<int> DesktopAsync(List<string> positional, Dictionary<string, string?> options)
    {
        if (_serviceClient is null)
        {
            Console.Error.WriteLine("The WSM agent client is not composed into this host.");
            return 1;
        }

        var dataFolder = UiSettingsStore.Load().ResolveConfigDataFolder();
        if (!await _serviceClient.EnsureAvailableAsync(dataFolder))
        {
            Console.Error.WriteLine("The WSM agent (tray/Service) is not available; the container desktop runs there.");
            return 1;
        }

        if (options.ContainsKey("list-providers"))
        {
            var providers = await _serviceClient.ListDesktopProvidersAsync();
            Console.WriteLine($"Providers : {string.Join(", ", providers)}");
            Console.WriteLine("A sandbox's recipe picks one: Desktop.Provider (explicit id) wins over Desktop.Kind,");
            Console.WriteLine("and Desktop.Kind = None means the sandbox has no desktop at all.");
            return 0;
        }

        var computeSystem = options.GetValueOrDefault("compute-system");
        var containerRoot = options.GetValueOrDefault("container-root");
        var byComputeSystem = !string.IsNullOrWhiteSpace(computeSystem) && !string.IsNullOrWhiteSpace(containerRoot);

        var id = byComputeSystem ? Guid.Parse(computeSystem!) : RequireGuid(positional, 0);
        var sandboxId = SandboxInstanceId.From(id);
        var recipe = await DesktopRecipeAsync(id, byComputeSystem, options);

        if (options.ContainsKey("stop"))
        {
            if (byComputeSystem)
            {
                await _serviceClient.StopAttachedDesktopAsync(computeSystem!, containerRoot!);
            }
            else
            {
                await _serviceClient.StopDesktopAsync(id);
            }

            Console.WriteLine($"Container desktop {sandboxId} stopped.");
            return 0;
        }

        var plan = recipe.Desktop;
        var status = byComputeSystem
            ? await _serviceClient.AttachDesktopAsync(computeSystem!, containerRoot!)
            : await _serviceClient.StartDesktopAsync(
                id,
                provider: string.IsNullOrWhiteSpace(plan.Provider) ? null : plan.Provider,
                kind: plan.Kind == ContainerDesktopKind.None ? null : plan.Kind,
                present: plan.PresentToInteractiveSession);

        Console.WriteLine($"Desktop  : {sandboxId}");
        Console.WriteLine($"Provider : {status.ProviderId}");
        if (byComputeSystem)
        {
            Console.WriteLine($"Compute  : {computeSystem}");
            Console.WriteLine($"Root     : {containerRoot}");
        }
        Console.WriteLine($"Frames   : {status.FramePath}");
        Console.WriteLine($"Geometry : {status.Width}x{status.Height} @ {status.Fps}fps");
        if (status.WindowCount is { } windows)
        {
            Console.WriteLine($"Windows  : {windows}");
        }

        var input = options.GetValueOrDefault("input");
        if (!string.IsNullOrWhiteSpace(input))
        {
            if (byComputeSystem)
            {
                Console.Error.WriteLine("Input is only supported for a sandbox id, not a raw compute system.");
            }
            else
            {
                await _serviceClient.SendDesktopInputAsync(id, input!);
                Console.WriteLine($"Input    : sent '{input}'");
            }
        }

        if (status.ViewerProcessId is { } viewer)
        {
            Console.WriteLine($"Viewer   : pid {viewer}");
        }

        return 0;
    }

    /// <summary>
    /// The recipe a <c>desktop</c> invocation should use: the sandbox's own manifest,
    /// with the command line able to override the parts that are per-invocation
    /// (<c>--provider</c>, <c>--mode</c>, <c>--present</c>/<c>--no-present</c>).
    /// <para>
    /// This is the whole point of the manifest seam: which mechanism produces the
    /// desktop is data (the recipe), not something callers hard-code.
    /// </para>
    /// </summary>
    private async Task<SandboxRecipe> DesktopRecipeAsync(
        Guid id, bool hasContainerTarget, Dictionary<string, string?> options)
    {
        var recipe = SandboxRecipe.Default;
        if (!hasContainerTarget)
        {
            try
            {
                recipe = (await _manager.GetAsync(id)).Recipe;
            }
            catch (Exception)
            {
                // An id that this host does not manage (a container owned by someone
                // else, or a raw compute system): fall back to the default plan and
                // let the command line name what it wants.
            }
        }

        var plan = recipe.Desktop;
        if (options.GetValueOrDefault("provider") is { Length: > 0 } provider)
        {
            plan = plan with { Provider = provider };
        }

        if (options.GetValueOrDefault("mode") is { Length: > 0 } mode
            && Enum.TryParse<ContainerDesktopKind>(mode, ignoreCase: true, out var kind))
        {
            plan = plan with { Kind = kind };
        }

        if (options.ContainsKey("no-present"))
        {
            plan = plan with { PresentToInteractiveSession = false };
        }

        if (options.ContainsKey("present") || options.ContainsKey("attach"))
        {
            plan = plan with { PresentToInteractiveSession = true };
        }

        return recipe with { Desktop = plan };
    }

    private int DesktopViewAsync(Dictionary<string, string?> options)
    {
        var frame = options.GetValueOrDefault("frame");
        if (string.IsNullOrWhiteSpace(frame))
        {
            Console.Error.WriteLine("desktop-view requires --frame <path>.");
            return 2;
        }

        if (_desktopView is null)
        {
            Console.Error.WriteLine("The desktop viewer is not composed into this host.");
            return 1;
        }

        var seconds = int.TryParse(options.GetValueOrDefault("seconds"), out var parsed) ? parsed : 0;
        var prefix = options.GetValueOrDefault("input-prefix") ?? "input-";
        var mode = options.GetValueOrDefault("mode") ?? "frame";
        var offsetX = int.TryParse(options.GetValueOrDefault("offset-x"), out var ox) ? ox : 0;
        var offsetY = int.TryParse(options.GetValueOrDefault("offset-y"), out var oy) ? oy : 0;

        if (options.ContainsKey("print-table"))
        {
            // Reading the published buffer needs no elevation, so this is the cheap way to
            // check a container's desktop channel from outside it.
            return _desktopView.PrintTable(frame, seconds);
        }

        // "windows" mirrors one host window per container window (doc section 18/19);
        // anything else shows the whole desktop in a single window.
        return _desktopView.Run(frame, seconds, prefix, mode, offsetX, offsetY);
    }

    private async Task<int> ConnectAsync(List<string> positional, Dictionary<string, string?> options)
    {
        var id = RequireGuid(positional, 0);
        var mode = options.ContainsKey("remoteapp") ? SandboxConnectionMode.RemoteApp : SandboxConnectionMode.FullDesktop;
        var program = options.GetValueOrDefault("program");
        var programArguments = options.GetValueOrDefault("program-args");

        var service = await TryGetServiceAsync(options);
        if (service is null)
        {
            await _manager.ConnectAsync(id, mode, program, programArguments);
            Console.WriteLine("Session launched.");
            return 0;
        }

        SandboxRuntimeInfo runtime;
        try
        {
            // Server-side pre-connect: the agent reclaims orphaned guest
            // sessions and returns the engine-backed live runtime. The mode
            // travels with it: the agent owns the guest and has to know whether
            // the still-connected session must be replaced (a RemoteApp connect)
            // or left alone (a full-desktop connect). A not-running instance
            // surfaces as the same SandboxDomainException the in-process path
            // throws. The catch is narrowed to this call only, so a failure in
            // the session launch below can never be misrouted into the
            // in-process connect.
            runtime = await service.PrepareConnectAsync(id, mode);
        }
        catch (SandboxBackendException ex) when (!IsForced(options) && ex.HResult == WsmServiceStatus.ServerUnavailable)
        {
            // The agent went away between the probe and the runtime fetch: fall back.
            await _manager.ConnectAsync(id, mode, program, programArguments);
            Console.WriteLine("Session launched.");
            return 0;
        }

        var engineKind = await ResolveEngineKindAsync(id);

        // The agent's prepare opens the guest's RemoteApp surface itself (it
        // knows the mode now), but the client keeps applying the policy
        // commands: they are idempotent, and an agent that does not know the
        // mode yet (or a prepare that ran elsewhere) leaves the guest's
        // surface closed.
        if (mode == SandboxConnectionMode.RemoteApp)
        {
            await EnsureGuestRemoteAppAllowedAsync(service, id);
        }

        if (_sessionLauncher is null)
        {
            Console.Error.WriteLine("No session launcher is composed into this host.");
            return 1;
        }

        await _sessionLauncher.LaunchAsync(SandboxInstanceId.From(id), runtime, mode, engineKind, program, programArguments);
        Console.WriteLine("Session launched.");
        return 0;
    }

    /// <summary>
    /// Best-effort guest RemoteApp enablement through the agent service; a
    /// failure only warns (the connect proceeds and the client reports whatever
    /// the guest decides).
    /// </summary>
    private static async Task EnsureGuestRemoteAppAllowedAsync(IWsmServiceClient service, Guid id)
    {
        try
        {
            foreach (var command in Wsm.Application.RemoteAppGuestPolicy.EnablementCommands)
            {
                await service.ExecuteAsync(id, command);
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Warning: preparing the guest RemoteApp surface failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Resolves the engine kind of <paramref name="id"/> from its persisted
    /// definition so the session launcher logs/errors with the right engine.
    /// The launcher presents every engine through the same RDP connector, so the
    /// kind is purely informative and an unreadable definition must not block a
    /// connect to a service-owned VM.
    /// </summary>
    private async Task<SandboxEngineKind> ResolveEngineKindAsync(Guid id)
    {
        try
        {
            var dto = await _manager.GetAsync(id);
            return dto.Engine ?? SandboxEngineKind.HcsSandbox;
        }
        catch (Exception)
        {
            return SandboxEngineKind.HcsSandbox;
        }
    }

    /// <summary>
    /// <c>wsm image -?/c>: imports the base OS layer of a container image so the
    /// process isolation engine can build containers from it, and optionally
    /// patches an imported image so its containers boot a console session. A
    /// Windows Server image is exempt from HCS's host/image build-match rule on
    /// Windows 11, which the Windows Sandbox client image is not.
    /// </summary>
    private async Task<int> ImageAsync(List<string> positional, Dictionary<string, string?> options)
    {
        var subcommand = positional.Count > 0 ? positional[0].ToLowerInvariant() : string.Empty;
        return subcommand switch
        {
            "import" => await ImageImportAsync(positional, options),
            "desktop" => ImageDesktop(positional),
            "mirror" => ImageMirror(positional, options),
            "session" => ImageSession(positional, options),
            "release" => ImageRelease(positional),
            _ => UnknownImageSubcommand(subcommand),
        };
    }

    private static int UnknownImageSubcommand(string subcommand)
    {
        Console.Error.WriteLine($"Unknown 'wsm image' subcommand '{subcommand}'.");
        Console.Error.WriteLine("Usage: wsm image import <reference> [layerPath] [--desktop]");
        Console.Error.WriteLine("       wsm image desktop <layerPath>");
        Console.Error.WriteLine("       wsm image mirror <layerPath>");
        Console.Error.WriteLine("       wsm image session <layerPath> [--user <u>] [--password <p>] [--no-mirror]");
        Console.Error.WriteLine("       wsm image release <layerPath>");
        return 2;
    }

    private async Task<int> ImageImportAsync(List<string> positional, Dictionary<string, string?> options)
    {
        if (positional.Count < 2)
        {
            Console.Error.WriteLine("Usage: wsm image import <reference> [layerPath] [--desktop]");
            Console.Error.WriteLine(
                "  e.g. wsm image import mcr.microsoft.com/windows/servercore:ltsc2022 " +
                @"C:\wsm-images\servercore-ltsc2022 --desktop");
            Console.Error.WriteLine(
                "  layerPath defaults to " +
                @"%LOCALAPPDATA%\WindowsSandboxManager\images\<reference-slug>.");
            Console.Error.WriteLine("  Suggested images:");
            if (_imageImporter is not null)
            {
                foreach (var image in _imageImporter.ImageCatalog)
                {
                    Console.Error.WriteLine($"    {image.Reference,-48} {image.DisplayName} (~{image.ApproxSizeGB:0.#} GB)");
                }
            }

            return 2;
        }

        if (_imageImporter is null)
        {
            Console.Error.WriteLine("The image importer is not available in this build.");
            return 1;
        }

        var reference = positional[1];
        var layerPath = positional.Count >= 3
            ? positional[2]
            : ContainerImagePaths.GetDefaultLayerPath(reference);
        Console.WriteLine($"Importing the base layer of {reference} into {layerPath} ...");

        var lastStage = ContainerImageImportStage.Done;
        var progress = new Progress<ContainerImageImportProgress>(report =>
        {
            if (report.StageKind == ContainerImageImportStage.Downloading && report.Fraction is { } fraction)
            {
                Console.Write($"\r{report.Message} ... {fraction * 100:F0}%   ");
            }
            else if (report.StageKind != lastStage)
            {
                Console.WriteLine(report.StageKind == ContainerImageImportStage.Downloading
                    ? report.Message
                    : $"{Environment.NewLine}{report.Message}");
            }

            lastStage = report.StageKind;
        });

        string result;
        try
        {
            result = await _imageImporter.ImportBaseLayerAsync(reference, layerPath, progress);
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine();
            Console.Error.WriteLine("Import cancelled; the partial download was removed.");
            return 1;
        }

        Console.WriteLine($"Imported base layer: {result}");

        // The flag must be trailing: ParseOptions/Positional let a '--flag' swallow
        // the next non-'--' argument as its value.
        if (IsEnabled(options, "desktop") && PrepareDesktopSession(result) != 0)
        {
            return 1;
        }

        Console.WriteLine("Point the engine at it with the WSM_CONTAINER_BASE_IMAGE environment variable");
        Console.WriteLine("(or WindowsContainer:BaseImageLayerPath), then create a 'container' sandbox.");
        return 0;
    }

    /// <summary>
    /// <c>wsm image desktop &lt;layerPath&gt;</c>: patches an already-imported image
    /// layer so containers built from it boot an interactive console session
    /// (<c>smss</c> then creates the console session, so <c>winlogon</c> and
    /// <c>LogonUI</c> start). This is <b>not</b> sufficient for a remote desktop:
    /// RDP stays unavailable inside a process-isolated container.
    /// </summary>
    private int ImageDesktop(List<string> positional)
    {
        if (positional.Count < 2)
        {
            Console.Error.WriteLine("Usage: wsm image desktop <layerPath>");
            return 2;
        }

        return PrepareDesktopSession(positional[1]);
    }

    /// <summary>Patches one image layer for a console session; 0 on success.</summary>
    private int PrepareDesktopSession(string layerPath)
    {
        if (_imageCustomizer is null)
        {
            Console.Error.WriteLine("The image customizer is not available in this build.");
            return 1;
        }

        ReleaseImageLocks(layerPath);
        var prep = _imageCustomizer.EnableInteractiveSession(layerPath);
        Console.WriteLine($"Patched hive : {prep.HiveFile}");
        Console.WriteLine($"Control sets : {string.Join(", ", prep.ControlSets)}");
        Console.WriteLine("Containers from this image now boot an interactive console session");
        Console.WriteLine("(winlogon and LogonUI start; the image may still have no shell binary).");
        Console.WriteLine("This does NOT enable RDP: termsrv refuses a listener inside a container.");
        return 0;
    }

    /// <summary>
    /// <c>wsm image mirror &lt;layerPath&gt;</c>: installs the <b>window-mirror</b>
    /// payload into an image layer - the logon hook (<c>Winlogon\Userinit</c>) and the
    /// read side that runs inside the container's own session. Containers built from
    /// the image then publish per-window frames that the host mirrors as real windows
    /// (sandbox recipe: <c>Desktop.Provider = window-mirror</c>).
    /// </summary>
    private int ImageMirror(List<string> positional, Dictionary<string, string?> options)
    {
        if (positional.Count < 2)
        {
            Console.Error.WriteLine(
                "Usage: wsm image mirror <layerPath> [--shell <program>] [--logon-user <user>] " +
                "[--logon-password <password>]");
            return 2;
        }

        if (_imageCustomizer is null)
        {
            Console.Error.WriteLine("The image customizer is not available in this build.");
            return 1;
        }

        ReleaseImageLocks(positional[1]);
        var prep = _imageCustomizer.EnableWindowMirror(
            positional[1],
            new ContainerImageDesktopOptions(
                Shell: options.GetValueOrDefault("shell"),
                AutoLogonUser: options.GetValueOrDefault("logon-user"),
                AutoLogonPassword: options.GetValueOrDefault("logon-password")));
        Console.WriteLine($"Patched hive : {prep.HiveFile}");
        Console.WriteLine($"Userinit     : {prep.UserinitBefore}  ->  {prep.UserinitAfter}");
        Console.WriteLine($"Payload      : {string.Join(", ", prep.PayloadFiles)}");
        if (prep.Shell is { Length: > 0 } shell)
        {
            Console.WriteLine($"Shell        : {shell}");
        }

        if (prep.AutoLogonUser is { Length: > 0 } user)
        {
            Console.WriteLine($"Auto logon   : {user}");
        }
        Console.WriteLine("Containers from this image now start the window-mirror read side inside their");
        Console.WriteLine("own session at logon. Restart any container that is already running, then use");
        Console.WriteLine("Desktop.Provider = 'window-mirror' in the sandbox recipe.");
        return 0;
    }

    /// <summary>
    /// <c>wsm image session &lt;layerPath&gt;</c>: the one-command desktop unlock - the
    /// console-session patch, auto-logon with a known password, and the persistent
    /// <c>wsm-shell.cmd</c> as <c>Winlogon\Shell</c> (which runs the read side in a
    /// restart loop). The engine sets the same password at container start, so the two
    /// sides of the auto-logon agree.
    /// </summary>
    private int ImageSession(List<string> positional, Dictionary<string, string?> options)
    {
        if (positional.Count < 2)
        {
            Console.Error.WriteLine("Usage: wsm image session <layerPath> [--user <u>] [--password <p>] [--no-mirror]");
            return 2;
        }

        if (_imageCustomizer is null)
        {
            Console.Error.WriteLine("The image customizer is not available in this build.");
            return 1;
        }

        ReleaseImageLocks(positional[1]);
        var prep = _imageCustomizer.EnableDesktopSession(
            positional[1],
            new DesktopSessionOptions(
                UserName: options.GetValueOrDefault("user") ?? ContainerDesktopSessionDefaults.DefaultUserName,
                Password: options.GetValueOrDefault("password") ?? ContainerDesktopSessionDefaults.DefaultPassword,
                InstallWindowMirrorReadSide: !options.ContainsKey("no-mirror")));
        Console.WriteLine($"Patched hive : {prep.HiveFile}");
        Console.WriteLine($"Control sets : {string.Join(", ", prep.Session.ControlSets)}");
        Console.WriteLine($"Shell        : {prep.Shell}");
        Console.WriteLine($"Auto logon   : {prep.UserName} (password {(string.IsNullOrEmpty(options.GetValueOrDefault("password")) ? "<default>" : "<given>")})");
        Console.WriteLine($"Payload      : {string.Join(", ", prep.PayloadFiles)}");
        Console.WriteLine("Containers from this image now boot a console session, log on automatically and");
        Console.WriteLine("run the read side as their shell. The engine sets the same password at start;");
        Console.WriteLine("restart any container that is already running.");
        return 0;
    }

    /// <summary>
    /// <c>wsm image release &lt;layerPath&gt;</c>: unmounts the image layer and every stale
    /// sandbox scratch layer, which is what keeps the image's hive files locked
    /// (<c>ERROR_SHARING_VIOLATION</c> on <c>RegLoadKey</c>) after containers that used the
    /// image were stopped. Layers in use by a running container refuse and stay untouched.
    /// </summary>
    private int ImageRelease(List<string> positional)
    {
        if (positional.Count < 2)
        {
            Console.Error.WriteLine("Usage: wsm image release <layerPath>");
            return 2;
        }

        if (_wcowLayers is null)
        {
            Console.Error.WriteLine("The WCOW layer service is not available in this build.");
            return 1;
        }

        foreach (var line in WcowLayerRelease.ReleaseImageLocks(
                     _wcowLayers, positional[1], _hcsLayout?.SandboxDataFolder))
        {
            Console.WriteLine(line);
        }

        return 0;
    }

    /// <summary>
    /// Best-effort release of the stale layer mounts that lock an image's hives before the
    /// patch commands touch them; silent when the layer service is not composed in.
    /// </summary>
    private void ReleaseImageLocks(string layerPath)
    {
        if (_wcowLayers is null)
        {
            return;
        }

        var lines = WcowLayerRelease.ReleaseImageLocks(_wcowLayers, layerPath, _hcsLayout?.SandboxDataFolder);
        var released = lines.Count(line => line.EndsWith(": ok", StringComparison.Ordinal));
        if (released > 0)
        {
            Console.WriteLine($"Released {released} stale layer mount(s) that held the image's hives open.");
        }
    }

    /// <summary>True for a bare flag (<c>--name</c>) or an explicit truthy value.</summary>
    private static bool IsEnabled(Dictionary<string, string?> options, string name)
        => options.TryGetValue(name, out var value)
           && (value is null
               || value.Equals("1", StringComparison.OrdinalIgnoreCase)
               || value.Equals("true", StringComparison.OrdinalIgnoreCase)
               || value.Equals("yes", StringComparison.OrdinalIgnoreCase));

    private async Task<int> ServiceAsync(List<string> positional, Dictionary<string, string?> options)
    {
        var subcommand = positional.Count > 0 ? positional[0].ToLowerInvariant() : "status";
        return subcommand switch
        {
            "status" => await ServiceStatusAsync(),
            "install" => await ServiceInstallAsync(options),
            "uninstall" => await ServiceUninstallAsync(),
            "run" => await ServiceRunAsync(),
            "start" => await ServiceStartAsync(),
            "stop" => await ServiceStopAsync(),
            "restart" => await ServiceRestartAsync(),
            _ => UnknownServiceSubcommand(subcommand),
        };
    }

    private static int UnknownServiceSubcommand(string subcommand)
    {
        Console.Error.WriteLine($"Unknown service subcommand '{subcommand}'.");
        Console.Error.WriteLine("Usage: wsm service status|install|uninstall|run|start|stop|restart");
        return 2;
    }

    /// <summary>
    /// Runs the agent in the foreground (standalone console mode) for machines
    /// where the WsmAgent Windows service is not installed. The agent holds its
    /// sandbox VMs for as long as this process lives; Ctrl+C stops it.
    /// </summary>
    private async Task<int> ServiceRunAsync()
    {
        var exe = ServiceHostExeLocator.Find();
        if (exe is null)
        {
            Console.Error.WriteLine("Could not locate Wsm.Service.Host.exe.");
            Console.Error.WriteLine("Build the host first, e.g. dotnet build src/40-Host/Wsm.Service.Host/Wsm.Service.Host.csproj");
            return 1;
        }

        // Attached to this console (no redirection) so the agent's log output is
        // visible and Ctrl+C reaches it.
        var startInfo = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add("--console");
        startInfo.ArgumentList.Add("--data");
        startInfo.ArgumentList.Add(UiSettingsStore.Load().ResolveConfigDataFolder());

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start Wsm.Service.Host.exe.");

        Console.WriteLine($"Running the WSM agent in the foreground ({exe}); Ctrl+C to stop.");
        await process.WaitForExitAsync();
        return process.ExitCode;
    }

    /// <summary>Starts the SCM-installed WsmAgent service and waits for RUNNING.</summary>
    private async Task<int> ServiceStartAsync()
    {
        var result = await RunScAsync("start", WsmAgentService.Name);
        ReportSc(result);
        if (result.ExitCode is not (0 or ServiceAlreadyRunning))
        {
            ReportScFailure(result);
            return 1;
        }

        if (!await WaitForServiceStateAsync(running: true, TimeSpan.FromSeconds(30)))
        {
            Console.Error.WriteLine("Service 'WsmAgent' did not report RUNNING in time.");
            return 1;
        }

        Console.WriteLine("Service 'WsmAgent' started.");
        return 0;
    }

    /// <summary>
    /// Stops the agent: through the Service Control Manager when the WsmAgent
    /// service is installed and running, otherwise through the Shutdown RPC when
    /// a standalone console agent is answering on the pipe.
    /// </summary>
    private async Task<int> ServiceStopAsync()
    {
        var query = await RunScAsync("query", WsmAgentService.Name);
        var serviceRunning = query.ExitCode == 0
            && ParseServiceState(query.StandardOutput) == 4;

        if (serviceRunning)
        {
            var stop = await RunScAsync("stop", WsmAgentService.Name);
            ReportSc(stop);
            if (stop.ExitCode != 0)
            {
                ReportScFailure(stop);
                return 1;
            }

            if (!await WaitForServiceStateAsync(running: false, TimeSpan.FromSeconds(30)))
            {
                Console.Error.WriteLine("Service 'WsmAgent' did not stop in time.");
                return 1;
            }

            await TaskkillAgentProcessesAsync();
            Console.WriteLine("Service 'WsmAgent' stopped.");
            return 0;
        }

        if (_serviceClient is not null && await _serviceClient.IsAvailableAsync())
        {
            await _serviceClient.ShutdownAsync();
            await TaskkillAgentProcessesAsync();
            Console.WriteLine("Standalone agent stopped.");
            return 0;
        }

        Console.Error.WriteLine("The WSM agent is not running (no WsmAgent service, no agent on the pipe).");
        return 1;
    }

    /// <summary>
    /// Restarts the SCM-installed WsmAgent service. A standalone console agent
    /// has no SCM entry and must be stopped (<c>service stop</c>) and re-run
    /// (<c>service run</c>) instead.
    /// </summary>
    private async Task<int> ServiceRestartAsync()
    {
        var query = await RunScAsync("query", WsmAgentService.Name);
        if (query.ExitCode != 0)
        {
            ReportScFailure(query);
            Console.Error.WriteLine("A standalone console agent cannot be restarted; use 'wsm service stop' and 'wsm service run'.");
            return 1;
        }

        if (ParseServiceState(query.StandardOutput) == 4)
        {
            var stop = await RunScAsync("stop", WsmAgentService.Name);
            ReportSc(stop);
            if (stop.ExitCode != 0)
            {
                ReportScFailure(stop);
                return 1;
            }

            if (!await WaitForServiceStateAsync(running: false, TimeSpan.FromSeconds(30)))
            {
                Console.Error.WriteLine("Service 'WsmAgent' did not stop in time.");
                return 1;
            }
        }

        return await ServiceStartAsync();
    }

    /// <summary>
    /// Reports whether the agent pipe answers and the SCM service state. Exits 0
    /// only when the agent is available (the pipe probe succeeds); exits 1 when
    /// it is not (service missing or pipe not reachable) so scripts can gate on
    /// the result.
    /// </summary>
    private async Task<int> ServiceStatusAsync()
    {
        var dataFolder = UiSettingsStore.Load().ResolveConfigDataFolder();
        var available = _serviceClient is not null
            && await _serviceClient.EnsureAvailableAsync(dataFolder);
        Console.WriteLine($"User proxy  : {(available ? "available" : "not available")}");

        var result = await RunScAsync("query", WsmAgentService.Name);
        ReportSc(result);
        ReportScFailure(result);

        return available ? 0 : 1;
    }

    private async Task<int> ServiceInstallAsync(Dictionary<string, string?> options)
    {
        if (!_elevation.IsElevated)
        {
            Console.Error.WriteLine("Installing the WsmAgent service requires an elevated (administrator) prompt.");
            return 1;
        }

        var exe = ServiceHostExeLocator.Find();
        if (exe is null)
        {
            Console.Error.WriteLine("Could not locate Wsm.Service.Host.exe.");
            Console.Error.WriteLine("Build the host first, e.g. dotnet build src/40-Host/Wsm.Service.Host/Wsm.Service.Host.csproj");
            return 1;
        }

        var dataFolder = options.GetValueOrDefault("data")
            ?? UiSettingsStore.Load().ResolveConfigDataFolder();
        if (!Path.IsPathFullyQualified(dataFolder))
        {
            Console.Error.WriteLine($"The service data folder must be absolute: '{dataFolder}'.");
            return 1;
        }

        var serviceExists = (await RunScAsync("query", WsmAgentService.Name)).ExitCode == 0;
        if (serviceExists && !options.ContainsKey("force"))
        {
            Console.Error.WriteLine("WsmAgent is already installed. Re-run with --force to replace it.");
            return 1;
        }

        if (serviceExists)
        {
            var stop = await RunScAsync("stop", WsmAgentService.Name);
            ReportSc(stop);
            _ = await WaitForServiceStateAsync(running: false, TimeSpan.FromSeconds(30));
            var delete = await RunScAsync("delete", WsmAgentService.Name);
            ReportSc(delete);
            _ = await WaitForServiceDeletedAsync(TimeSpan.FromSeconds(15));
        }

        // A user-mode owner tray may still hold \\.\pipe\wsm-agent. It must be
        // stopped before a service with the same engine pipe can start.
        await TaskkillAgentProcessesAsync();
        await Task.Delay(300);

        Console.WriteLine($"Installing service 'WsmAgent' -> {exe}");
        var binPath = $"\"{exe}\" --data \"{dataFolder}\"";
        var result = await RunScAsync(
            "create", WsmAgentService.Name,
            "binPath=", binPath,
            "start=", "auto",
            "DisplayName=", "Windows Sandbox Manager Agent");

        ReportSc(result);
        if (result.ExitCode != 0)
        {
            ReportScFailure(result);
            return 1;
        }

        // Best effort: description and recovery are nice but never fatal.
        ReportSc(await RunScAsync(
            "description", WsmAgentService.Name,
            "Windows Sandbox Manager agent: owns the sandbox VM engines and the per-session tray proxy."));
        ReportSc(await RunScAsync(
            "failure", WsmAgentService.Name,
            "reset=", "86400",
            "actions=", "restart/5000/restart/10000/restart/30000"));

        Console.WriteLine("Service 'WsmAgent' installed.");
        return 0;
    }

    private async Task<int> ServiceUninstallAsync()
    {
        if (!_elevation.IsElevated)
        {
            Console.Error.WriteLine("Removing the WsmAgent service requires an elevated (administrator) prompt.");
            return 1;
        }

        var query = await RunScAsync("query", WsmAgentService.Name);
        if (query.ExitCode == 0)
        {
            _ = await RunScAsync("stop", WsmAgentService.Name);
            _ = await WaitForServiceStateAsync(running: false, TimeSpan.FromSeconds(30));
            var result = await RunScAsync("delete", WsmAgentService.Name);
            ReportSc(result);
            if (result.ExitCode != 0)
            {
                ReportScFailure(result);
                return 1;
            }

            _ = await WaitForServiceDeletedAsync(TimeSpan.FromSeconds(15));
        }

        await TaskkillAgentProcessesAsync();
        Console.WriteLine("Service 'WsmAgent' uninstalled.");
        return 0;
    }

    private const int ServiceAlreadyRunning = 1056;

    private async Task<bool> WaitForServiceStateAsync(bool running, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var query = await RunScAsync("query", WsmAgentService.Name);
            if (query.ExitCode != 0)
            {
                return false;
            }

            var state = ParseServiceState(query.StandardOutput);
            if (state == (running ? 4 : 1))
            {
                return true;
            }

            await Task.Delay(500);
        }

        return false;
    }

    private static int ParseServiceState(string output)
    {
        var match = Regex.Match(output, @"STATE\s*:\s*(\d+)", RegexOptions.IgnoreCase);
        return match.Success && int.TryParse(match.Groups[1].Value, out var state) ? state : -1;
    }

    private async Task<bool> WaitForServiceDeletedAsync(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var query = await RunScAsync("query", WsmAgentService.Name);
            if (query.ExitCode == 1060)
            {
                return true;
            }

            await Task.Delay(500);
        }

        return false;
    }

    /// <summary>Stops a leftover user-mode owner/proxy tray (never the SCM service).</summary>
    private static async Task TaskkillAgentProcessesAsync()
    {
        try
        {
            var startInfo = new ProcessStartInfo("taskkill.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            startInfo.ArgumentList.Add("/F");
            startInfo.ArgumentList.Add("/IM");
            startInfo.ArgumentList.Add("Wsm.Service.Host.exe");
            using var process = Process.Start(startInfo);
            if (process is not null)
            {
                await process.WaitForExitAsync();
            }
        }
        catch
        {
            // Best effort; the service may already be gone.
        }
    }

    /// <summary>
    /// Maps an sc.exe failure to the actionable follow-up. Only exit code 5
    /// (ACCESS_DENIED) is an elevation problem; 1060 (service not installed) and
    /// 1073 (service already installed) get their own remediation, and every
    /// other code is left to the verbatim sc.exe output. Never fires for a
    /// successful (zero) exit.
    /// </summary>
    private void ReportScFailure(ScResult result)
    {
        switch (result.ExitCode)
        {
            case 5:
                if (!_elevation.IsElevated)
                {
                    Console.Error.WriteLine("Re-run this command from an elevated (administrator) prompt.");
                }

                break;

            case 1060:
                Console.Error.WriteLine("WsmAgent is not installed (run 'wsm service install', or start a standalone agent with 'wsm service run').");
                break;

            case 1073:
                Console.Error.WriteLine("WsmAgent is already installed (run 'wsm service uninstall' first).");
                break;
        }
    }

    private readonly record struct ScResult(int ExitCode, string StandardOutput, string StandardError);

    /// <summary>Runs <c>sc.exe</c> and captures its output; never throws on failure.</summary>
    private static async Task<ScResult> RunScAsync(params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("sc.exe")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start sc.exe.");

        var stdout = await process.StandardOutput.ReadToEndAsync();
        var stderr = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();

        return new ScResult(process.ExitCode, stdout, stderr);
    }

    private static void ReportSc(ScResult result)
    {
        if (!string.IsNullOrWhiteSpace(result.StandardOutput))
        {
            Console.Write(result.StandardOutput);
        }

        if (!string.IsNullOrWhiteSpace(result.StandardError))
        {
            Console.Error.Write(result.StandardError);
        }

        if (result.ExitCode != 0)
        {
            Console.Error.WriteLine($"(sc.exe exited with code {result.ExitCode})");
        }
    }

    private static SandboxRecipe BuildRecipe(Dictionary<string, string?> options)
    {
        var storage = SandboxStorageOptions.Default;
        if (options.TryGetValue("storage-path", out var storagePath) && !string.IsNullOrWhiteSpace(storagePath))
        {
            storage = storage.WithPath(storagePath);
        }

        if (options.TryGetValue("disk-size", out var diskSize) && uint.TryParse(diskSize, out var size))
        {
            storage = storage with { DiskSizeMb = size };
        }

        var recipe = SandboxRecipe.Default with
        {
            Memory = new SandboxMemoryConfiguration(GetInt(options, "memory", SandboxMemoryConfiguration.DefaultMemoryMb)),
            Cpu = new SandboxCpuConfiguration(GetInt(options, "cpu", SandboxCpuConfiguration.Default().CoreCount)),
            Networking = ParseNetworking(options.GetValueOrDefault("networking")),
            VirtualGpu = ParseVgpu(options.GetValueOrDefault("vgpu")),
            Transport = ParseTransport(options.GetValueOrDefault("transport")),
            RailMode = options.ContainsKey("rail"),
            RailProgram = options.GetValueOrDefault("rail-program"),
            FullScreen = options.ContainsKey("fullscreen"),
            ProtectedClient = options.ContainsKey("protected"),
            Storage = storage,
        };

        if (options.TryGetValue("map", out var map) && !string.IsNullOrEmpty(map))
        {
            recipe = recipe.WithMappedFolder(ParseMappedFolder(map));
        }

        if (options.TryGetValue("logon", out var logon) && !string.IsNullOrEmpty(logon))
        {
            recipe = recipe.WithLogonCommand(new LogonCommand(logon));
        }

        return recipe;
    }

    private static MappedFolder ParseMappedFolder(string value)
    {
        var parts = value.Split(';');
        var host = parts[0];
        var sandbox = parts.Length > 1 ? parts[1] : string.Empty;
        var readOnly = parts.Length <= 2 || !parts[2].Equals("rw", StringComparison.OrdinalIgnoreCase);
        return new MappedFolder(host, sandbox, readOnly);
    }

    private static NetworkingMode ParseNetworking(string? value) => value?.ToLowerInvariant() switch
    {
        "enable" or "enabled" or "on" => NetworkingMode.Enabled,
        "disable" or "disabled" or "off" => NetworkingMode.Disabled,
        _ => NetworkingMode.Default,
    };

    private static VirtualGpuMode ParseVgpu(string? value) => value?.ToLowerInvariant() switch
    {
        "enable" or "enabled" or "on" => VirtualGpuMode.Enabled,
        "disable" or "disabled" or "off" => VirtualGpuMode.Disabled,
        _ => VirtualGpuMode.Default,
    };

    /// <summary>
    /// <c>pipe</c> (default, fastest) or <c>tcp</c> -?the latter makes the guest
    /// listen on 3389 so an ordinary <c>mstsc</c> can connect (needs networking).
    /// </summary>
    private static RdpTransportKind ParseTransport(string? value) => value?.ToLowerInvariant() switch
    {
        "tcp" or "3389" => RdpTransportKind.Tcp,
        _ => RdpTransportKind.NamedPipe,
    };

    private static int GetInt(Dictionary<string, string?> options, string key, int fallback)
        => options.TryGetValue(key, out var value) && int.TryParse(value, out var parsed) ? parsed : fallback;

    private static Guid RequireGuid(List<string> positional, int index)
    {
        if (positional.Count <= index || !Guid.TryParse(positional[index], out var id))
        {
            throw new ArgumentException("A valid sandbox id (GUID) is required.");
        }

        return id;
    }

    private static int WriteJson<T>(T? value)
    {
        Console.WriteLine(value is null ? "null" : ToJson(value));
        return 0;
    }

    /// <summary>Serializes through source-generated metadata (Native AOT safe).</summary>
    private static string ToJson<T>(T value)
        => JsonSerializer.Serialize(value, Json.GetTypeInfo(typeof(T)));

    private static List<string> Positional(string[] args)
    {
        var result = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    i++;
                }

                continue;
            }

            result.Add(arg);
        }

        return result;
    }

    private static Dictionary<string, string?> ParseOptions(string[] args)
    {
        var options = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                continue;
            }

            var key = arg[2..];
            string? value = null;
            if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                value = args[i + 1];
                i++;
            }

            options[key] = value;
        }

        return options;
    }

    private static void PrintHelp()
    {
        Console.WriteLine("""
            wsm - Windows Sandbox Manager CLI (Native AOT, multi-engine)

            Usage: wsm <command> [options]

            Commands:
              env                       Show the active engine, capabilities, elevation and policy
              list                      List defined sandbox instances
              running                   List running sandbox ids (selected engine)
              create [options]          Create a sandbox definition
              show <id>                 Show a sandbox definition
              start <id> [--remoteapp]  Start a sandbox
              host <id> [--remoteapp]   Start a sandbox and hold it running until Ctrl+C
              stop <id>                 Stop a sandbox
              connect <id> [--remoteapp] [--program <path>] [--program-args <args>]
                                                                  Connect a session (RAIL runs through
                                                                  mstsc + a generated .rdp file)
              ip <id>                   Get the sandbox IP addresses
              exec <id> <command>       Execute a command inside the sandbox
              share <id> <host> [sbx] [--rw]  Map a folder
              checkpoint save <id> <name> [--template]  Save a checkpoint
              checkpoint list <id>                      List checkpoints
              checkpoint restore <id> <checkpointId>    Restore a checkpoint
              service status                  Show the per-session tray proxy and WsmAgent service state
                                              (exits 1 when the tray/proxy is unavailable)
              service install [--force] [--data <folder>]
                                              Register and configure the WsmAgent Windows service
                                              (needs admin). The data folder defaults to the GUI's
                                              ui-settings.json folder; --force replaces an old service
              service uninstall               Stop the tray/service and remove WsmAgent (needs admin)
              service run                     Run the owner host in the foreground (no service
                                              install needed); Ctrl+C to stop
              service start                   Start the installed WsmAgent service
              service stop                    Stop the agent (SCM service, owner tray or standalone agent)
              service restart                 Restart the installed WsmAgent service
              image import <ref> <path>       Import the base OS layer of a Windows
                                              container image for the process-isolation
                                              engine (e.g. mcr.microsoft.com/windows/
                                              servercore:ltsc2022). Add a trailing
                                              --desktop to also patch it for a console
                                              session
              image desktop <path>            Patch an imported image so its containers
                                              boot an interactive console session
                                              (winlogon / LogonUI). Does NOT enable
                                              RDP: termsrv refuses a listener inside a
                                              process-isolated container
              image mirror <path>             Install the window-mirror payload into an
                                              image: the logon hook plus the read side
                                              that runs inside the container's session
                                              (--shell / --logon-user / --logon-password)
              image session <path>            The one-command desktop unlock: console
                                              session + auto-logon (known password) +
                                              the persistent wsm shell that runs the
                                              read side (--user / --password / --no-mirror)
              image release <path>            Unmount the image layer and stale sandbox
                                              scratch layers so the image's registry
                                              hives can be patched again
              desktop <id>                    Start the container desktop channel the
                                              sandbox recipe asks for (Desktop.Kind or
                                              Desktop.Provider) and present it.
                                              Options: --provider, --mode, --present /
                                              --no-present, --input, --list-providers
              desktop-view                    Show a published buffer: --frame <path>
                                              --mode frame|windows [--seconds N]
                                              [--offset-x N --offset-y N]
              multi [--enable|--disable]      Inspect/change the multi-instance policy
              elevate                         Relaunch elevated (needed for HCS)

            options:
              --service                 Force commands through the per-session tray proxy.
              --local                   Compatibility switch; it is ignored because VM hosting
                                        lives exclusively in the tray/Service (there is no
                                        in-process engine in the control plane).
              --quiet                   Hide the console window and surface failures in a message
                                        box. Intended for desktop shortcuts that run 'connect'.

            create options:
              --name <name>
              --engine <kind>           auto | hcs | udk (Windows Sandbox) | container
              --memory <MB>             (default 4096)
              --cpu <cores>             (HCS engine)
              --networking enable|disable|default
              --vgpu enable|disable|default
              --transport pipe|tcp        RDP transport (tcp lets mstsc connect on 3389;
                                          requires networking)
              --rail                    Start in RemoteApp (RAIL) mode
              --rail-program <path>     Program a RAIL session launches
                                        (default C:\Windows\explorer.exe)
              --fullscreen
              --protected
              --storage-path <dir>      Custom user-data location (HCS engine)
              --disk-size <MB>          User-data disk size
              --map "C:\host;C:\guest;rw"
              --logon "cmd.exe /c echo hi"
            """);
    }
}
