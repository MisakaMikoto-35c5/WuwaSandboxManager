using Grpc.Core;
using Microsoft.Extensions.Hosting;
using Wsm.Application;
using Wsm.Connection.ContainerDesktop;
using Wsm.Domain;
using Wsm.Domain.Exceptions;
using Wsm.Domain.ValueObjects;
using Wsm.Engines.Abstractions;
using Wsm.Service.Contracts.Grpc.Generated;
using Wsm.Service.Contracts.Internal;
using Wsm.Service.Host.Internal;
using Xunit;

namespace Wsm.Tests.Service;

/// <summary>
/// The service-mode connect path: the connection mode has to survive the trip
/// from the client over the wire into the agent, because the agent decides
/// whether the guest's still-connected session is reclaimed (a RemoteApp
/// connect) or left alone (a full-desktop connect). A prepare that loses the
/// mode leaves the session in place and the guest then refuses the RAIL logon
/// with "too many sessions".
/// </summary>
public sealed class PrepareConnectModeTests
{
    [Fact]
    public void The_prepare_connect_request_defaults_to_the_full_desktop_mode()
    {
        // Wire compatibility: a request that does not carry the field leaves it
        // at 0, which has to stay a full-desktop prepare.
        var request = new SandboxIdRequest { SandboxId = SandboxInstanceId.New().ToProto() };

        Assert.Equal(SandboxConnectionMode.FullDesktop, request.ConnectionMode.ToSandboxConnectionMode());
    }

    [Fact]
    public void The_prepare_connect_request_carries_the_remote_app_mode()
    {
        var request = new SandboxIdRequest
        {
            SandboxId = SandboxInstanceId.New().ToProto(),
            ConnectionMode = SandboxConnectionMode.RemoteApp.ToProto(),
        };

        Assert.Equal(SandboxConnectionMode.RemoteApp, request.ConnectionMode.ToSandboxConnectionMode());
    }

    [Fact]
    public async Task The_agent_forwards_the_remote_app_mode_to_the_manager()
    {
        var manager = new RecordingSandboxManager();
        var service = new WsmServiceGrpc(manager, new StubDesktopHost(), new StubLifetime());
        var id = SandboxInstanceId.New();

        await service.PrepareConnect(
            new SandboxIdRequest
            {
                SandboxId = id.ToProto(),
                ConnectionMode = SandboxConnectionMode.RemoteApp.ToProto(),
            },
            new StubServerCallContext());

        Assert.Equal(SandboxConnectionMode.RemoteApp, manager.PrepareConnectMode);
    }

    [Fact]
    public async Task The_agent_forwards_the_full_desktop_mode_to_the_manager()
    {
        var manager = new RecordingSandboxManager();
        var service = new WsmServiceGrpc(manager, new StubDesktopHost(), new StubLifetime());
        var id = SandboxInstanceId.New();

        await service.PrepareConnect(
            new SandboxIdRequest
            {
                SandboxId = id.ToProto(),
                ConnectionMode = SandboxConnectionMode.FullDesktop.ToProto(),
            },
            new StubServerCallContext());

        Assert.Equal(SandboxConnectionMode.FullDesktop, manager.PrepareConnectMode);
    }

    /// <summary>Records the mode the agent decoded off the wire.</summary>
    private sealed class RecordingSandboxManager : ISandboxManager
    {
        public SandboxConnectionMode? PrepareConnectMode { get; private set; }

        public SandboxInstanceId PreparedId { get; private set; }

        public Task<SandboxRuntimeInfo> PrepareConnectAsync(
            Guid id, SandboxConnectionMode mode, CancellationToken cancellationToken = default)
        {
            PrepareConnectMode = mode;
            PreparedId = SandboxInstanceId.From(id);
            return Task.FromResult(new SandboxRuntimeInfo
            {
                SandboxId = SandboxInstanceId.From(id),
                VmId = Guid.NewGuid(),
                Transport = RdpTransportKind.NamedPipe,
            });
        }

        public Task<SandboxInstanceDto> CreateAsync(string? name, SandboxRecipe recipe, SandboxEngineKind? engine = null, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<SandboxInstanceDto> UpdateAsync(Guid id, string? name, SandboxRecipe recipe, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<IReadOnlyList<SandboxInstanceDto>> ListAsync(CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<SandboxInstanceDto> ImportAsync(string manifestPath, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<SandboxInstanceDto> GetAsync(Guid id, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<SandboxInstanceDto> StartAsync(Guid id, SandboxConnectionMode mode, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task StopAsync(Guid id, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<IReadOnlyList<Guid>> ListRunningAsync(SandboxEngineKind? preferredEngine = null, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<SandboxCheckpoint> SaveCheckpointAsync(Guid id, string name, SandboxCheckpointType type, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<IReadOnlyList<SandboxCheckpoint>> ListCheckpointsAsync(Guid id, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<Guid> RestoreCheckpointAsync(Guid id, Guid checkpointId, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<SandboxRuntimeInfo?> GetRuntimeAsync(Guid id, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task ConnectAsync(Guid id, SandboxConnectionMode mode, string? remoteAppProgram = null, string? remoteAppArguments = null, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<IReadOnlyList<string>> GetIpAddressesAsync(Guid id, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task MapFolderAsync(Guid id, MappedFolder folder, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<int> ExecuteAsync(Guid id, string command, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<SandboxCapabilitiesDto> GetCapabilitiesAsync(CancellationToken cancellationToken = default)
            => throw new NotImplementedException();
    }

    /// <summary>The desktop channel is not part of the connect path.</summary>
    private sealed class StubDesktopHost : IContainerDesktopHost
    {
        public bool IsSupported => false;

        public IReadOnlyList<string> ProviderIds => Array.Empty<string>();

        public IReadOnlyList<ContainerDesktopSession> Sessions => Array.Empty<ContainerDesktopSession>();

        public IContainerDesktopProvider ResolveProvider(SandboxRecipe recipe) => throw new NotImplementedException();

        public ContainerDesktopSession? Get(SandboxInstanceId id) => null;

        public Task<ContainerDesktopSession> StartAsync(SandboxInstanceId id, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<ContainerDesktopSession> StartAsync(SandboxInstanceId id, SandboxRecipe recipe, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<ContainerDesktopSession> AttachAsync(string computeSystemId, string containerRoot, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<ContainerDesktopSession> AttachAsync(string computeSystemId, string containerRoot, SandboxRecipe recipe, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<ContainerDesktopSession> PresentAsync(SandboxInstanceId id, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task SendInputAsync(SandboxInstanceId id, string command, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task StopAsync(SandboxInstanceId id, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task StopAsync(string computeSystemId, string containerRoot, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();
    }

    /// <summary>The agent lifetime is not part of the connect path.</summary>
    private sealed class StubLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => CancellationToken.None;

        public CancellationToken ApplicationStopping => CancellationToken.None;

        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication()
        {
        }
    }

    /// <summary>
    /// The minimum a gRPC handler needs from its call context: the request
    /// itself arrives as a method argument, so only the cancellation token and
    /// the deadline matter here.
    /// </summary>
    private sealed class StubServerCallContext : ServerCallContext
    {
        protected override string MethodCore => "PrepareConnect";

        protected override string HostCore => "localhost";

        protected override string PeerCore => "ipv4:127.0.0.1:0";

        protected override DateTime DeadlineCore => DateTime.UtcNow.AddMinutes(1);

        protected override Metadata RequestHeadersCore { get; } = new();

        protected override CancellationToken CancellationTokenCore => CancellationToken.None;

        protected override Metadata ResponseTrailersCore { get; } = new();

        protected override Status StatusCore { get; set; } = Status.DefaultSuccess;

        protected override WriteOptions? WriteOptionsCore { get; set; }

        protected override AuthContext? AuthContextCore => null;

        protected override ContextPropagationToken CreatePropagationTokenCore(ContextPropagationOptions? options)
            => throw new NotSupportedException();

        protected override Task WriteResponseHeadersAsyncCore(Metadata responseHeaders) => Task.CompletedTask;
    }
}
