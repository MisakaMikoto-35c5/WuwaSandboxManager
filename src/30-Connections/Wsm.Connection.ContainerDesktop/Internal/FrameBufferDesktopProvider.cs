using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Volo.Abp.DependencyInjection;
using Wsm.Domain.Exceptions;
using Wsm.Domain.ValueObjects;
using Wsm.Engines.Abstractions;

namespace Wsm.Connection.ContainerDesktop.Internal;

/// <summary>
/// <b>Frame buffer</b> container desktop provider (<c>frame-buffer</c>): it
/// materialises an agent into the container through its host-visible root, starts it
/// detached inside the container, waits for its first frame and can present it as a
/// window in the interactive session. One frame = the whole desktop, so it copies
/// whole frames; it needs no image change. See doc sections 13-14.
/// </summary>
internal sealed class FrameBufferDesktopProvider : IContainerDesktopProvider, IContainerDesktopRootStop, ISingletonDependency
{
    private const string AgentResourceName =
        "Wsm.Connection.ContainerDesktop.Agent.container-desktop-agent.ps1";
    private const string SessionRunnerResourceName =
        "Wsm.Connection.ContainerDesktop.Agent.session-run.ps1";

    private readonly ConcurrentDictionary<Guid, ContainerDesktopSession> _sessions = new();
    private readonly ISandboxEngineRegistry _registry;
    private readonly ISessionProcessLauncher _launcher;
    private readonly IOptions<ContainerDesktopOptions> _options;
    private readonly ILogger<FrameBufferDesktopProvider> _logger;

    public FrameBufferDesktopProvider(
        ISandboxEngineRegistry registry,
        ISessionProcessLauncher launcher,
        IOptions<ContainerDesktopOptions> options,
        ILogger<FrameBufferDesktopProvider> logger)
    {
        _registry = registry;
        _launcher = launcher;
        _options = options;
        _logger = logger;
    }

    private ContainerDesktopOptions Options => _options.Value;

    /// <inheritdoc />
    public string Id => ContainerDesktopProviderIds.FrameBuffer;

    /// <inheritdoc />
    public ContainerDesktopKind Kind => ContainerDesktopKind.FrameBuffer;

    /// <inheritdoc />
    public bool IsSupported => Options.ShouldEnable;

    /// <inheritdoc />
    public Task<ContainerDesktopSession> StartAsync(
        ContainerDesktopRequest request, CancellationToken cancellationToken = default)
        => string.IsNullOrWhiteSpace(request.ContainerRoot)
            ? StartAsync(request.SandboxId, cancellationToken)
            : AttachAsync(request.ComputeSystemId, request.ContainerRoot, cancellationToken);

    /// <inheritdoc />
    public async Task<ContainerDesktopSession?> AttachAsync(
        ContainerDesktopRequest request, CancellationToken cancellationToken = default)
    {
        EnsureSupported();
        if (string.IsNullOrWhiteSpace(request.ContainerRoot))
        {
            return null;
        }

        var directory = AgentDirectoryFor(request.ContainerRoot);
        var framePath = Path.Combine(directory, Options.FrameFileName);
        if (ContainerDesktopFrame.TryReadHeader(framePath) is not { } header
            || !await IsAdvancingAsync(framePath, header, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var session = new ContainerDesktopSession(
            request.SandboxId, request.ContainerRoot, directory, framePath, header.Geometry,
            DateTimeOffset.UtcNow, null, ContainerDesktopProviderIds.FrameBuffer);
        _sessions[request.SandboxId.Value] = session;
        _logger.LogInformation(
            "Adopted the running frame buffer desktop for {SandboxId} ({Mode} mode, writer pid {WriterPid}).",
            request.SandboxId, header.Mode, header.WriterPid);
        return session;
    }

    /// <inheritdoc />
    public IReadOnlyList<ContainerDesktopSession> Sessions => _sessions.Values.ToArray();

    /// <inheritdoc />
    public ContainerDesktopSession? Get(SandboxInstanceId id)
        => _sessions.TryGetValue(id.Value, out var session) ? session : null;

    /// <inheritdoc />
    public async Task<ContainerDesktopSession> StartAsync(
        SandboxInstanceId id, CancellationToken cancellationToken = default)
    {
        EnsureSupported();
        if (_sessions.TryGetValue(id.Value, out var live))
        {
            if (ContainerDesktopFrame.TryReadHeader(live.FramePath) is { } current
                && await IsAdvancingAsync(live.FramePath, current, cancellationToken).ConfigureAwait(false))
            {
                return live;
            }

            _sessions.TryRemove(id.Value, out _);
        }

        var engine = RequireEngine();
        if (engine is not IContainerFileSystemAccess fileSystem)
        {
            throw new SandboxBackendException(
                "The active container engine cannot expose the container filesystem, so the desktop " +
                "channel cannot materialise its agent.", 0);
        }

        var root = fileSystem.GetContainerRoot(id);
        if (string.IsNullOrWhiteSpace(root))
        {
            throw new SandboxBackendException($"Container {id} is not running.", 0);
        }

        return await AttachAsync(id.ToString(), root!, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ContainerDesktopSession> AttachAsync(
        string computeSystemId, string containerRoot, CancellationToken cancellationToken = default)
    {
        EnsureSupported();
        if (!Guid.TryParse(computeSystemId, out var value))
        {
            throw new SandboxBackendException($"'{computeSystemId}' is not a compute-system/sandbox id.", 0);
        }

        var id = SandboxInstanceId.From(value);
        var directory = AgentDirectoryFor(containerRoot);
        var framePath = Path.Combine(directory, Options.FrameFileName);
        if (_sessions.TryGetValue(value, out var live))
        {
            if (ContainerDesktopFrame.TryReadHeader(live.FramePath) is { } current
                && await IsAdvancingAsync(live.FramePath, current, cancellationToken).ConfigureAwait(false))
            {
                return live;
            }

            _sessions.TryRemove(value, out _);
        }

        // A header is only a candidate: adoption requires its heartbeat to advance,
        // otherwise the stale file is replaced through the normal agent start path.
        if (ContainerDesktopFrame.TryReadHeader(framePath) is { } adopted
            && await IsAdvancingAsync(framePath, adopted, cancellationToken).ConfigureAwait(false))
        {
            var existing = new ContainerDesktopSession(
                id, containerRoot, directory, framePath, adopted.Geometry, DateTimeOffset.UtcNow);
            _sessions[value] = existing;
            _logger.LogInformation(
                "Adopted the running container desktop agent for {SandboxId} ({Mode} mode, writer pid {WriterPid}).",
                id, adopted.Mode, adopted.WriterPid);
            return existing;
        }

        Directory.CreateDirectory(directory);
        ResetAgentDirectory(directory);

        // Mode negotiation lands before the agent starts. The agent also watches
        // shm-mode.txt so a viewer can request file mode after passthrough fails.
        var mode = ShmModeNegotiation.Negotiate(
            ShmModeNegotiation.IsCurrentProcessElevated(), _launcher.CanLaunchIntoInteractiveSession);
        ShmModeNegotiation.WriteModeFile(directory, mode);
        _logger.LogInformation("Container desktop mode for {SandboxId}: {Mode}.", id, mode);

        var engine = RequireEngine();
        var launcherPath = Path.Combine(Options.AgentDirectory, Options.LauncherFileName); // inside the container
        var exitCode = await engine
            .ExecuteAsync(id, new LogonCommand($"cmd.exe /c {launcherPath}"), cancellationToken)
            .ConfigureAwait(false);
        _logger.LogInformation(
            "Container desktop agent launch for {SandboxId} was dispatched (exit={ExitCode}).", id, exitCode);

        var geometry = await WaitForFirstFrameAsync(framePath, directory, cancellationToken).ConfigureAwait(false);

        var session = new ContainerDesktopSession(
            id, containerRoot, directory, framePath, geometry, DateTimeOffset.UtcNow);
        _sessions[value] = session;
        _logger.LogInformation(
            "Container desktop for {SandboxId} is live: {Width}x{Height} @ {Fps}fps, frames in {FramePath}.",
            id, geometry.Width, geometry.Height, geometry.Fps, framePath);
        return session;
    }

    /// <inheritdoc />
    public Task<ContainerDesktopSession> PresentAsync(
        SandboxInstanceId id, CancellationToken cancellationToken = default)
    {
        var session = RequireSession(id);
        var viewer = ResolveViewerCommand();
        var arguments = string.Format(CultureInfo.InvariantCulture, Options.ViewerArguments, session.FramePath);
        if (Options.ViewerLifetimeSeconds > 0)
        {
            arguments += string.Create(
                CultureInfo.InvariantCulture, $" --seconds {Options.ViewerLifetimeSeconds}");
        }

        var result = _launcher.Launch($"\"{viewer}\" {arguments}", session.AgentDirectory);
        if (!result.Launched)
        {
            throw new SandboxBackendException($"Could not start the container desktop viewer: {result.Detail}", 0);
        }

        _logger.LogInformation(
            "Presented container desktop {SandboxId} as pid {Pid} in session {SessionId} ({Detail}).",
            id, result.ProcessId, result.SessionId, result.Detail);

        var updated = session with { ViewerProcessId = result.ProcessId };
        _sessions[id.Value] = updated;
        return Task.FromResult(updated);
    }

    /// <inheritdoc />
    public Task SendInputAsync(SandboxInstanceId id, string command, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            throw new SandboxBackendException("An input command must not be empty.", 0);
        }

        var session = RequireSession(id);

        // One fresh file per command: the container's filesystem keeps a handle on
        // a layer file once it has read it, so rewriting a single queue file fails
        // with "used by another process" (measured).
        var name = Options.InputFilePrefix
            + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture)
            + ".txt";
        File.WriteAllText(Path.Combine(session.InputDirectory, name), command, new UTF8Encoding(false));
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(SandboxInstanceId id, CancellationToken cancellationToken = default)
    {
        if (!_sessions.TryRemove(id.Value, out var session))
        {
            return Task.CompletedTask;
        }

        try
        {
            // The agent polls this marker and exits; tearing the frame file down
            // ourselves would race its mapping.
            File.WriteAllText(Path.Combine(session.AgentDirectory, Options.StopFileName), "stop");
            _logger.LogInformation("Asked the container desktop agent for {SandboxId} to exit.", id);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Signalling the container desktop agent for {SandboxId} failed.", id);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(string computeSystemId, string containerRoot, CancellationToken cancellationToken = default)
    {
        var directory = AgentDirectoryFor(containerRoot);
        try
        {
            Directory.CreateDirectory(directory);
            WriteAllText(Path.Combine(directory, Options.StopFileName), "stop");
            if (Guid.TryParse(computeSystemId, out var value))
            {
                _sessions.TryRemove(value, out _);
            }

            _logger.LogInformation("Asked the container desktop agent under {Root} to exit.", containerRoot);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Signalling the container desktop agent under {Root} failed.", containerRoot);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Turns a container-side directory (<c>C:\wsm</c>) into the relative path to
    /// combine with the container root. It must not stay rooted: Path.Combine
    /// *replaces* the first segment when the second is rooted, which would point
    /// the host at its own <c>C:\wsm</c> instead of the container's.
    /// </summary>
    internal static string ToRelativeContainerPath(string containerDirectory)
        => ContainerDesktopPaths.ToRelative(containerDirectory);

    private string AgentDirectoryFor(string containerRoot)
        => Path.Combine(containerRoot.TrimEnd('\\'), ToRelativeContainerPath(Options.AgentDirectory));

    private void ResetAgentDirectory(string directory)    {
        WriteAllText(Path.Combine(directory, Options.AgentFileName), ReadEmbeddedAgent());
        WriteAllText(Path.Combine(directory, "session-run.ps1"), ReadEmbeddedResource(SessionRunnerResourceName));
        WriteAllText(Path.Combine(directory, "start-explorer.ps1"), ReadEmbeddedResource(
            "Wsm.Connection.ContainerDesktop.Agent.start-explorer.ps1"));

        var containerDirectory = Options.AgentDirectory.TrimEnd('\\');
        var scriptPath = $"{containerDirectory}\\{Options.AgentFileName}";
        var runPath = $"{containerDirectory}\\agent-run.cmd";
        var outputPath = $"{containerDirectory}\\agent.out";

        // agent-run.cmd performs the actual run (quotes are fine in a plain .cmd) ...
        var run = string.Join(
            "\r\n",
            "@echo off",
            "powershell.exe -NoProfile -ExecutionPolicy Bypass -File "
                + $"\"{scriptPath}\" -AgentDirectory \"{containerDirectory}\" "
                + $"-FrameFile \"{Options.FrameFileName}\" -InputPrefix \"{Options.InputFilePrefix}\" "
                + $"-StopFile \"{Options.StopFileName}\" -Width {Options.Width} -Height {Options.Height} "
                + $"-Fps {Options.Fps} -Seconds {Options.AgentLifetimeSeconds} -StartExplorer "
                + $"> \"{outputPath}\" 2>&1",
            string.Empty);
        WriteAllText(Path.Combine(directory, "agent-run.cmd"), run);

        var start = string.Join(
            "\r\n",
            "@echo off",
            $"powershell.exe -NoProfile -ExecutionPolicy Bypass -File \"{containerDirectory}\\session-run.ps1\" "
                + $"-AutoSession -Desktop \"winsta0\\Default\" -Visible -CommandLine \"cmd.exe /c {runPath}\"",
            string.Empty);
        WriteAllText(Path.Combine(directory, Options.LauncherFileName), start);

        // Stale state from a previous agent must not be mistaken for the new one.
        foreach (var stale in new[]
        {
            Options.FrameFileName, Options.StopFileName, ContainerDesktopPaths.ModeFileName,
            ViewRequest.FileName, ViewRequest.AckFileName,
            "agent.out", "agent.log",
        })
        {
            TryDelete(Path.Combine(directory, stale));
        }

        foreach (var input in Directory.EnumerateFiles(directory, Options.InputFilePrefix + "*.txt"))
        {
            TryDelete(input);
        }

        // Locks a crashed viewer left behind would keep the new agent alive forever.
        var locks = Path.Combine(directory, ViewerLiveness.LockDirectoryName);
        if (Directory.Exists(locks))
        {
            foreach (var abandoned in Directory.EnumerateFiles(locks, "*" + ViewerLiveness.LockFileExtension))
            {
                TryDelete(abandoned);
            }
        }
    }

    private async Task<ContainerDesktopGeometry> WaitForFirstFrameAsync(
        string framePath, string directory, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.AddSeconds(Options.FrameTimeoutSeconds);
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ThrowIfInputDesktopUnavailable(directory);
            if (ContainerDesktopFrame.TryReadHeader(framePath) is { } header
                && await IsAdvancingAsync(framePath, header, cancellationToken).ConfigureAwait(false))
            {
                _logger.LogInformation(
                    "The container desktop agent is publishing ({Mode} mode, writer pid {WriterPid}).",
                    header.Mode, header.WriterPid);
                return header.Geometry;
            }

            await Task.Delay(500, cancellationToken).ConfigureAwait(false);
        }

        throw new SandboxBackendException(
            $"The container desktop agent did not produce advancing frames within {Options.FrameTimeoutSeconds}s "
            + $"({Path.Combine(directory, "agent.out")}).", 0);
    }

    private static void ThrowIfInputDesktopUnavailable(string directory)
    {
        var logPath = Path.Combine(directory, "agent.log");
        try
        {
            if (File.Exists(logPath)
                && File.ReadAllText(logPath).Contains("OpenInputDesktop failed", StringComparison.OrdinalIgnoreCase))
            {
                throw new SandboxBackendException(
                    "The container desktop agent cannot open the session's input desktop. HCS exec uses a service " +
                    $"session without a capturable desktop; see '{logPath}'.", 0);
            }
        }
        catch (IOException)
        {
        }
    }

    private static async Task<bool> IsAdvancingAsync(
        string framePath, ContainerDesktopFrameHeader initial, CancellationToken cancellationToken)
    {
        var delay = Math.Clamp(2000.0 / Math.Max(1, initial.Geometry.Fps), 125, 2000);
        await Task.Delay(TimeSpan.FromMilliseconds(delay), cancellationToken).ConfigureAwait(false);
        if (ContainerDesktopFrame.TryReadHeader(framePath) is not { } current)
        {
            return false;
        }

        if (current.WriterPid != initial.WriterPid
            || current.Mode != initial.Mode
            || current.Geometry.Width != initial.Geometry.Width
            || current.Geometry.Height != initial.Geometry.Height
            || current.Sequence <= initial.Sequence)
        {
            return false;
        }

        try
        {
            var capacity = ContainerDesktopFrame.Capacity(current.Geometry);
            using var source = SharedSectionSource.Open(
                framePath, ContainerDesktopFrame.Magic, _ => capacity);
            if (source.Length < capacity)
            {
                return false;
            }

            for (var offset = ContainerDesktopFrame.PixelOffset; offset < capacity; offset++)
            {
                if (System.Runtime.InteropServices.Marshal.ReadByte(source.BaseAddress, offset) != 0)
                {
                    return true;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        return false;
    }

    private string ResolveViewerCommand()
    {
        if (!string.IsNullOrWhiteSpace(Options.ViewerCommand))
        {
            return Options.ViewerCommand!;
        }

        var beside = Path.Combine(AppContext.BaseDirectory, "wsm.exe");
        return File.Exists(beside) ? beside : Environment.ProcessPath ?? "wsm.exe";
    }

    private static string ReadEmbeddedAgent() => ReadEmbeddedResource(AgentResourceName);

    private static string ReadEmbeddedResource(string resourceName)
    {
        using var stream = typeof(ContainerDesktopHost).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new SandboxBackendException($"The embedded container desktop payload ('{resourceName}') is missing.", 0);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private ISandboxEngine RequireEngine()
        => _registry.Find(SandboxEngineKind.WindowsContainer)
           ?? throw new SandboxBackendException("The Windows container engine is not registered.", 0);

    private ContainerDesktopSession RequireSession(SandboxInstanceId id)
        => Get(id) ?? throw new SandboxBackendException(
            $"No container desktop is running for {id}; start it first.", 0);

    private void EnsureSupported()
    {
        if (!Options.ShouldEnable)
        {
            throw new SandboxBackendException(
                "The container desktop channel is disabled (" + ContainerDesktopOptions.EnableVariable + "=0).", 0);
        }
    }

    private static void WriteAllText(string path, string content)
        => File.WriteAllText(path, content, new UTF8Encoding(false));

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
    }
}
