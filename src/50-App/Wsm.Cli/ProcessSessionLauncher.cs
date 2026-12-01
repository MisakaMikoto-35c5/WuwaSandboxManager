using System.Collections.Concurrent;
using System.Diagnostics;
using Wsm.Application;
using Wsm.Domain.ValueObjects;

namespace Wsm.Cli;

/// <summary>
/// Native AOT implementation of the session port: it launches the GUI companion
/// as <c>wsm-session connect &lt;id&gt; ...</c> and holds the child for the lifetime
/// of the session. The child owns the real WPF/RAIL presentation.
/// </summary>
internal sealed class ProcessSessionLauncher : ISessionLauncher
{
    private readonly ConcurrentDictionary<Guid, Process> _processes = new();

    public async Task LaunchAsync(
        SandboxInstanceId id,
        SandboxRuntimeInfo runtime,
        SandboxConnectionMode mode,
        SandboxEngineKind engineKind,
        string? remoteAppProgram = null,
        string? remoteAppArguments = null,
        CancellationToken cancellationToken = default)
    {
        var executable = SessionHostLocator.Find();
        var startInfo = SessionHostLocator.CreateStartInfo(executable);
        startInfo.ArgumentList.Add("connect");
        startInfo.ArgumentList.Add(id.Value.ToString());

        if (runtime.RailMode || mode == SandboxConnectionMode.RemoteApp)
        {
            startInfo.ArgumentList.Add("--remoteapp");
        }

        if (!string.IsNullOrWhiteSpace(remoteAppProgram))
        {
            startInfo.ArgumentList.Add("--program");
            startInfo.ArgumentList.Add(remoteAppProgram);
        }

        if (!string.IsNullOrWhiteSpace(remoteAppArguments))
        {
            startInfo.ArgumentList.Add("--program-args");
            startInfo.ArgumentList.Add(remoteAppArguments);
        }

        var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Failed to start '{executable}'.");

        _processes[id.Value] = process;
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _processes.TryRemove(id.Value, out _);
            process.Dispose();
        }
    }

    public void CloseAll()
    {
        foreach (var pair in _processes.ToArray())
        {
            if (!_processes.TryRemove(pair.Key, out var process))
            {
                continue;
            }

            try
            {
                if (!process.HasExited)
                {
                    if (!process.CloseMainWindow())
                    {
                        process.Kill();
                    }
                    else
                    {
                        process.WaitForExit(TimeSpan.FromSeconds(5));
                    }
                }
            }
            catch
            {
                // Best effort: the child may have exited between the checks.
            }
            finally
            {
                process.Dispose();
            }
        }
    }
}
