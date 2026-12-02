using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using Grpc.Net.Client;
using Wsm.Service.Contracts;

namespace Wsm.Service.Client.Internal;

/// <summary>
/// Builds - and caches for the process lifetime - the single gRPC channel that
/// speaks HTTP/2 to the WSM agent. The control plane never dials the service
/// pipe directly: it connects to its per-session tray proxy
/// (<c>\\.\pipe\wsm-agent-user-&lt;sessionId&gt;</c>), which forwards to the
/// Windows service (or to the owner tray host when no service is installed).
/// </summary>
internal sealed class NamedPipeWsmServiceChannelFactory
{
    /// <summary>The engine pipe owned by the Service/owner host; not dialled by control plane.</summary>
    public const string PipeName = WsmAgentPipes.Service;

    /// <summary>Fallback deadline for a service call that does not specify its own.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Short deadline used by the <c>IsAvailable</c> probe.</summary>
    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);

    private readonly Lazy<GrpcChannel> _channel;

    public NamedPipeWsmServiceChannelFactory()
        => _channel = new Lazy<GrpcChannel>(CreateChannel, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>The cached, process-wide channel used by every call.</summary>
    public GrpcChannel Channel => _channel.Value;

    /// <summary>The tray proxy pipe this process connects to.</summary>
    public static string UserPipeName => WsmAgentPipes.User(Process.GetCurrentProcess().SessionId);

    private static GrpcChannel CreateChannel()
    {
        var handler = new SocketsHttpHandler
        {
            ConnectCallback = (context, cancellationToken) => ConnectAsync(cancellationToken),
            ConnectTimeout = ConnectTimeout,
            EnableMultipleHttp2Connections = true,
            PooledConnectionIdleTimeout = Timeout.InfiniteTimeSpan,
            KeepAlivePingDelay = TimeSpan.FromSeconds(60),
            KeepAlivePingTimeout = TimeSpan.FromSeconds(30),
        };

        // The scheme is a lie (the ConnectCallback dials the pipe, not a TCP
        // socket), but it is load-bearing: "https" would wrap the plaintext pipe
        // in TLS. "http" keeps the stream plaintext.
        return GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = handler,
            DisposeHttpClient = true,
        });
    }

    private static async ValueTask<Stream> ConnectAsync(CancellationToken cancellationToken)
    {
        var stream = new NamedPipeClientStream(
            ".",
            UserPipeName,
            PipeDirection.InOut,
            PipeOptions.WriteThrough | PipeOptions.Asynchronous,
            TokenImpersonationLevel.Anonymous);

        try
        {
            await stream.ConnectAsync(ConnectTimeout, cancellationToken).ConfigureAwait(false);
            return stream;
        }
        catch
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
