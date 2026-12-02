using Wsm.Domain.Exceptions;
using Wsm.Domain.ValueObjects;
using Wsm.Engines.Abstractions;
using Wsm.Service.Contracts.Internal;

namespace Wsm.Service.Client;

/// <summary>
/// Control-plane command proxy for one sandbox engine. It contains no engine
/// implementation and never hosts a VM: every operation is an RPC to the WSM
/// agent (the service, or the owner tray when no service is installed).
/// <para>
/// The agent exposes all real engines; this type only gives the control plane a
/// descriptive <see cref="ISandboxEngine"/> entry so engine selection, listing
/// and capabilities keep working without referencing HCS/UDK/container code.
/// </para>
/// </summary>
public sealed class AgentSandboxEngine : ISandboxEngine
{
    private readonly IWsmServiceClient _service;
    private readonly string? _dataFolder;

    public AgentSandboxEngine(IWsmServiceClient service, SandboxEngineKind kind, string? dataFolder = null)
    {
        _service = service;
        Kind = kind;
        _dataFolder = dataFolder;
    }

    public string Name => Kind switch
    {
        SandboxEngineKind.HcsSandbox => "HCS (WsmAgent)",
        SandboxEngineKind.WindowsSandbox => "Windows Sandbox (WsmAgent)",
        SandboxEngineKind.WindowsContainer => "Windows Container (WsmAgent)",
        _ => $"WsmAgent ({Kind})",
    };

    public SandboxEngineKind Kind { get; }

    /// <summary>
    /// The engine runs in the agent, which is always expected to be the owner.
    /// Returning true keeps the selector on the agent proxy instead of falling
    /// back to a local engine (there is none in the control plane). When the
    /// agent is unavailable the actual operation fails with an actionable error.
    /// </summary>
    public bool IsAvailable => true;

    public SandboxEngineCapabilities Capabilities => Kind switch
    {
        SandboxEngineKind.HcsSandbox => new()
        {
            SupportsMultipleInstances = true,
            SupportsCpuConfiguration = false,
            SupportsCustomStorageLocation = false,
            SupportsCustomBaseImage = false,
            SupportsCheckpoints = false,
            SupportsRuntimeFolderMapping = false,
            SupportsProcessExecution = true,
            SupportsEnumeration = true,
            RequiresElevation = true,
        },
        SandboxEngineKind.WindowsSandbox => new()
        {
            SupportsMultipleInstances = true,
            SupportsCpuConfiguration = true,
            SupportsCustomStorageLocation = false,
            SupportsCustomBaseImage = false,
            SupportsCheckpoints = false,
            SupportsRuntimeFolderMapping = true,
            SupportsProcessExecution = true,
            SupportsEnumeration = false,
            RequiresElevation = true,
        },
        SandboxEngineKind.WindowsContainer => new()
        {
            SupportsMultipleInstances = true,
            SupportsCpuConfiguration = true,
            SupportsCustomStorageLocation = true,
            SupportsCustomBaseImage = false,
            SupportsCheckpoints = false,
            SupportsRuntimeFolderMapping = false,
            SupportsProcessExecution = true,
            SupportsEnumeration = true,
            RequiresElevation = true,
        },
        _ => SandboxEngineCapabilities.None,
    };

    public async Task<IReadOnlyList<SandboxInstanceId>> EnumerateAsync(CancellationToken cancellationToken = default)
    {
        await EnsureAgentAsync(cancellationToken).ConfigureAwait(false);
        var ids = await _service.EnumerateByEngineAsync(Kind, cancellationToken).ConfigureAwait(false);
        return ids.Select(SandboxInstanceId.From).ToArray();
    }

    public async Task<SandboxRuntimeInfo> StartAsync(
        SandboxStartRequest request, CancellationToken cancellationToken = default)
    {
        await EnsureAgentAsync(cancellationToken).ConfigureAwait(false);
        return await _service.StartAsync(request.Id.Value, request.ConnectionMode, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task StopAsync(SandboxInstanceId id, CancellationToken cancellationToken = default)
    {
        await EnsureAgentAsync(cancellationToken).ConfigureAwait(false);
        await _service.StopAsync(id.Value, cancellationToken).ConfigureAwait(false);
    }

    public async Task<SandboxRuntimeInfo?> GetRuntimeAsync(
        SandboxInstanceId id, CancellationToken cancellationToken = default)
    {
        await EnsureAgentAsync(cancellationToken).ConfigureAwait(false);
        return await _service.GetRuntimeAsync(id.Value, cancellationToken).ConfigureAwait(false);
    }

    public async Task MapFolderAsync(
        SandboxInstanceId id, MappedFolder folder, CancellationToken cancellationToken = default)
    {
        await EnsureAgentAsync(cancellationToken).ConfigureAwait(false);
        await _service.MapFolderAsync(id.Value, folder, cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> ExecuteAsync(
        SandboxInstanceId id, LogonCommand command, CancellationToken cancellationToken = default)
    {
        var result = await CaptureAsync(id, command, cancellationToken).ConfigureAwait(false);
        return result.ExitCode;
    }

    public async Task<GuestCommandResult> CaptureAsync(
        SandboxInstanceId id, LogonCommand command, CancellationToken cancellationToken = default)
    {
        await EnsureAgentAsync(cancellationToken).ConfigureAwait(false);
        return await _service.ExecuteAsync(id.Value, command.Command, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<string>> GetIpAddressesAsync(
        SandboxInstanceId id, CancellationToken cancellationToken = default)
    {
        await EnsureAgentAsync(cancellationToken).ConfigureAwait(false);
        return await _service.GetIpAddressesAsync(id.Value, cancellationToken).ConfigureAwait(false);
    }

    public async Task<SandboxCheckpoint> SaveCheckpointAsync(
        SandboxInstanceId id, string name, SandboxCheckpointType type, CancellationToken cancellationToken = default)
    {
        await EnsureAgentAsync(cancellationToken).ConfigureAwait(false);
        return await _service.SaveCheckpointAsync(id.Value, name, type, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<SandboxCheckpoint>> ListCheckpointsAsync(
        SandboxInstanceId id, CancellationToken cancellationToken = default)
    {
        await EnsureAgentAsync(cancellationToken).ConfigureAwait(false);
        return await _service.ListCheckpointsAsync(id.Value, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Guid> RestoreCheckpointAsync(
        SandboxInstanceId id, SandboxCheckpoint checkpoint, CancellationToken cancellationToken = default)
    {
        await EnsureAgentAsync(cancellationToken).ConfigureAwait(false);
        return await _service.RestoreCheckpointAsync(id.Value, checkpoint.Id, cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteDataAsync(SandboxInstanceId id, CancellationToken cancellationToken = default)
    {
        await EnsureAgentAsync(cancellationToken).ConfigureAwait(false);
        await _service.DeleteDataAsync(id.Value, cancellationToken).ConfigureAwait(false);
    }

    private async Task EnsureAgentAsync(CancellationToken cancellationToken)
    {
        if (await _service.EnsureAvailableAsync(_dataFolder, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        throw new SandboxBackendException(
            "The WSM agent (tray/Service) is not available. VM hosting lives in the agent; " +
            "start the WsmAgent service or run Wsm.Service.Host.exe --user as Administrator.",
            WsmServiceStatus.ServerUnavailable);
    }
}
