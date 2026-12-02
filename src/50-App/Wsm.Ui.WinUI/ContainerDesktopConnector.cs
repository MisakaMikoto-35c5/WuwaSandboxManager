using Wsm.Connection.ContainerDesktop;
using Wsm.Domain.Exceptions;
using Wsm.Domain.ValueObjects;
using Wsm.Service.Client;
using Wsm.Service.Contracts;

namespace Wsm.Ui.WinUI;

/// <summary>
/// Starts container desktop channels through the WSM agent proxy. The channel
/// lives in the agent process (which owns the running container); this control
/// plane never hosts it. Presenting stays client-side: the connector always asks
/// for <c>present = false</c> and the caller launches a <c>wsm desktop-view</c>
/// viewer on the returned frame path.
/// </summary>
internal sealed class ContainerDesktopConnector
{
    private readonly IWsmServiceClient _service;
    private readonly string? _dataFolder;
    private Task<bool>? _agentAvailability;

    public ContainerDesktopConnector(IWsmServiceClient service, string? dataFolder)
    {
        _service = service;
        _dataFolder = dataFolder;
    }

    /// <summary>
    /// Starts (or adopts) the sandbox's desktop channel with
    /// <paramref name="providerId"/> and returns its status, including the frame
    /// path a viewer attaches to.
    /// </summary>
    public async Task<ContainerDesktopStatus> StartDesktopAsync(
        Guid id, SandboxRecipe recipe, string providerId, CancellationToken cancellationToken = default)
    {
        if (!await AgentAvailableAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new SandboxBackendException(
                "The WSM agent (tray/Service) is not available; container desktop channels " +
                "run in the agent process.",
                0);
        }

        _ = recipe;
        return await _service
            .StartDesktopAsync(id, provider: providerId, present: false, ct: cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Probes (and on first use starts) the tray; the result is cached for the process.</summary>
    private Task<bool> AgentAvailableAsync(CancellationToken ct)
        => _agentAvailability ??= _service.EnsureAvailableAsync(_dataFolder, ct);
}
