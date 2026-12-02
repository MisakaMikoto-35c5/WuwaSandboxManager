using System.Text;

namespace Wsm.Service.Host.UserMode;

/// <summary>
/// Minimal file log for the tray/service startup paths. A Windows service has no
/// console and the tray is launched hidden, so otherwise an early failure would
/// be invisible.
/// </summary>
internal static class AgentLog
{
    private static readonly object Gate = new();

    public static string LogPath => Environment.UserInteractive
        ? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WindowsSandboxManager",
            "agent.log")
        : Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "WindowsSandboxManager",
            "logs",
            "agent-service.log");

    public static void Write(string message, Exception? exception = null)
    {
        try
        {
            var directory = Path.GetDirectoryName(LogPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var builder = new StringBuilder()
                .Append(DateTimeOffset.Now.ToString("O"))
                .Append(" [")
                .Append(Environment.ProcessId)
                .Append("] ")
                .AppendLine(message);
            if (exception is not null)
            {
                builder.AppendLine(exception.ToString());
            }

            lock (Gate)
            {
                File.AppendAllText(LogPath, builder.ToString());
            }
        }
        catch
        {
            // Logging must never take the agent down.
        }
    }
}
