using Google.Protobuf;
using Grpc.Core;
using Wsm.Domain.ValueObjects;
using Wsm.Service.Client;
using Wsm.Service.Client.Internal;
using Wsm.Service.Contracts.Grpc.Generated;
using Xunit;
using ProtoService = Wsm.Service.Contracts.Grpc.Generated.WsmService;

namespace Wsm.Tests.Service;

/// <summary>
/// The service client's own request assembly: the connection mode has to be on
/// the wire, not only in the domain. The client is driven over a fake gRPC
/// transport that captures the serialized request, so the test sees exactly the
/// bytes the agent would receive — a lost mode leaves the guest's session in
/// place and the RAIL logon is refused with "too many sessions".
/// </summary>
public sealed class WsmServiceClientPrepareConnectTests
{
    [Fact]
    public async Task Prepare_connect_sends_the_remote_app_mode_on_the_wire()
    {
        var id = Guid.NewGuid();
        var invoker = new CapturingCallInvoker(() => RuntimeReplyFor(id));
        var client = Client(invoker);

        await client.PrepareConnectAsync(id, SandboxConnectionMode.RemoteApp);

        var request = CapturedPrepareConnectRequest(invoker);
        Assert.Equal((int)SandboxConnectionMode.RemoteApp, request.ConnectionMode);
        Assert.Equal(id.ToString("D"), request.SandboxId);
    }

    [Fact]
    public async Task Prepare_connect_sends_the_full_desktop_mode_on_the_wire()
    {
        var id = Guid.NewGuid();
        var invoker = new CapturingCallInvoker(() => RuntimeReplyFor(id));
        var client = Client(invoker);

        await client.PrepareConnectAsync(id, SandboxConnectionMode.FullDesktop);

        var request = CapturedPrepareConnectRequest(invoker);
        Assert.Equal((int)SandboxConnectionMode.FullDesktop, request.ConnectionMode);
        Assert.Equal(id.ToString("D"), request.SandboxId);
    }

    /// <summary>Builds a client whose calls go to the capturing transport.</summary>
    private static WsmServiceClient Client(CallInvoker invoker)
        => new(new NamedPipeWsmServiceChannelFactory(), new StubAgentStarter())
        {
            ClientFactory = () => new ProtoService.WsmServiceClient(invoker),
        };

    /// <summary>Parses the captured request back into its wire message.</summary>
    private static SandboxIdRequest CapturedPrepareConnectRequest(CapturingCallInvoker invoker)
    {
        Assert.NotNull(invoker.CapturedRequest);
        Assert.Equal("/wsm.service.WsmService/PrepareConnect", invoker.CapturedPath);
        return SandboxIdRequest.Parser.ParseFrom(invoker.CapturedRequest!);
    }

    /// <summary>The reply the fake agent answers a prepare with.</summary>
    private static RuntimeReply RuntimeReplyFor(Guid id)
        => new()
        {
            SandboxId = id.ToString("D"),
            VmId = Guid.NewGuid().ToString("D"),
            Transport = 0,
        };

    /// <summary>
    /// A gRPC transport that captures the serialized request of every unary call
    /// and answers with a canned reply.
    /// </summary>
    private sealed class CapturingCallInvoker : CallInvoker
    {
        private readonly Func<object> _replyFactory;

        public CapturingCallInvoker(Func<object> replyFactory) => _replyFactory = replyFactory;

        /// <summary>The serialized request of the last call.</summary>
        public byte[]? CapturedRequest { get; private set; }

        /// <summary>The path of the last call.</summary>
        public string? CapturedPath { get; private set; }

        public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method,
            string? host,
            CallOptions options,
            TRequest request)
        {
            CapturedPath = method.FullName;

            // The same bytes the agent would receive: the generated marshaller
            // serializes a protobuf message with ToByteArray().
            CapturedRequest = request is IMessage message
                ? message.ToByteArray()
                : throw new NotSupportedException("Only protobuf requests are captured.");

            return new AsyncUnaryCall<TResponse>(
                Task.FromResult((TResponse)_replyFactory()),
                Task.FromResult(new Metadata()),
                () => Status.DefaultSuccess,
                () => new Metadata(),
                () => { });
        }

        public override TResponse BlockingUnaryCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method,
            string? host,
            CallOptions options,
            TRequest request)
            => throw new NotSupportedException("The service client only issues async calls.");

        public override AsyncServerStreamingCall<TResponse> AsyncServerStreamingCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method,
            string? host,
            CallOptions options,
            TRequest request)
            => throw new NotSupportedException("The service client only issues unary calls.");

        public override AsyncClientStreamingCall<TRequest, TResponse> AsyncClientStreamingCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method,
            string? host,
            CallOptions options)
            => throw new NotSupportedException("The service client only issues unary calls.");

        public override AsyncDuplexStreamingCall<TRequest, TResponse> AsyncDuplexStreamingCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method,
            string? host,
            CallOptions options)
            => throw new NotSupportedException("The service client only issues unary calls.");
    }

    /// <summary>The agent starter is not part of the connect path.</summary>
    private sealed class StubAgentStarter : IStandaloneAgentStarter
    {
        public Task<bool> EnsureRunningAsync(
            Func<CancellationToken, Task<bool>> probe,
            string? dataFolder,
            CancellationToken ct = default)
            => Task.FromResult(false);
    }
}
