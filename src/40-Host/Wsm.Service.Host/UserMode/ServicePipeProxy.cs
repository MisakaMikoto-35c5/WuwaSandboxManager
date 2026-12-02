using System.IO.Pipes;
using Wsm.Service.Contracts;

namespace Wsm.Service.Host.UserMode;

/// <summary>
/// Per-session transparent proxy: the control plane connects to
/// <c>wsm-agent-user-&lt;session&gt;</c>, which forwards bytes to the engine pipe
/// <c>wsm-agent</c> (the service, or this tray's owner host). No gRPC knowledge is
/// required and the control plane never dials the engine pipe directly.
/// </summary>
internal sealed class ServicePipeProxy : IAsyncDisposable
{
    private readonly string _pipeName;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _gate = new();
    private readonly List<Task> _connections = [];
    private NamedPipeServerStream? _server;
    private Task? _acceptLoop;

    public ServicePipeProxy()
    {
        _pipeName = WsmAgentPipes.User(System.Diagnostics.Process.GetCurrentProcess().SessionId);
    }

    public string PipeName => _pipeName;

    public void Start()
    {
        _acceptLoop ??= Task.Run(AcceptLoopAsync);
    }

    private async Task AcceptLoopAsync()
    {
        var ct = _cts.Token;
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream server;
            try
            {
                server = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.InOut,
                    maxNumberOfServerInstances: 10,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AgentLog.Write($"Tray proxy could not create pipe '{_pipeName}'; retrying.", ex);
                await Task.Delay(1000, ct).ConfigureAwait(false);
                continue;
            }

            lock (_gate)
            {
                _server = server;
            }

            try
            {
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                server.Dispose();
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex)
            {
                AgentLog.Write("Tray proxy accept failed.", ex);
                server.Dispose();
                continue;
            }

            var connection = ForwardAsync(server, ct);
            lock (_gate)
            {
                _connections.Add(connection);
            }

            _ = connection.ContinueWith(
                completed =>
                {
                    lock (_gate)
                    {
                        _connections.Remove(completed);
                    }
                },
                TaskScheduler.Default);
        }
    }

    private static async Task ForwardAsync(NamedPipeServerStream client, CancellationToken ct)
    {
        await using (client)
        {
            await using var upstream = new NamedPipeClientStream(
                ".",
                WsmAgentPipes.Service,
                PipeDirection.InOut,
                PipeOptions.WriteThrough | PipeOptions.Asynchronous,
                System.Security.Principal.TokenImpersonationLevel.Anonymous);

            try
            {
                await upstream.ConnectAsync(2000, ct).ConfigureAwait(false);
                var clientToServer = client.CopyToAsync(upstream, ct);
                var serverToClient = upstream.CopyToAsync(client, ct);
                await Task.WhenAny(clientToServer, serverToClient).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Normal shutdown.
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or ObjectDisposedException)
            {
                // The engine side is unavailable or the client went away; closing the
                // pair is the correct outcome.
            }
            catch (Exception ex)
            {
                AgentLog.Write("Tray proxy connection failed.", ex);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);

        lock (_gate)
        {
            _server?.Dispose();
            _server = null;
        }

        if (_acceptLoop is not null)
        {
            try
            {
                await _acceptLoop.ConfigureAwait(false);
            }
            catch
            {
                // Shutdown is best effort.
            }
        }

        Task[] connections;
        lock (_gate)
        {
            connections = _connections.ToArray();
        }

        try
        {
            await Task.WhenAll(connections).ConfigureAwait(false);
        }
        catch
        {
            // Shutdown is best effort.
        }

        _cts.Dispose();
    }
}
