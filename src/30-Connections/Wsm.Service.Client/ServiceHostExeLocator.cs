namespace Wsm.Service.Client;

/// <summary>
/// Locates <c>Wsm.Service.Host.exe</c>: the installed layout first
/// (<c>bin\agent\</c>), then next to the running client executable, then a
/// <c>40-Host/Wsm.Service.Host</c> development tree found while walking up
/// towards the repository root.
/// </summary>
public static class ServiceHostExeLocator
{
    private const string ExeName = "Wsm.Service.Host.exe";

    /// <summary>Returns the full path to the service/tray executable, or <c>null</c>.</summary>
    public static string? Find()
    {
        foreach (var candidate in EnumerateCandidates(AppContext.BaseDirectory))
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        for (var current = new DirectoryInfo(AppContext.BaseDirectory); current is not null; current = current.Parent)
        {
            foreach (var projectDirectory in new[]
                     {
                         Path.Combine(current.FullName, "src", "40-Host", "Wsm.Service.Host"),
                         Path.Combine(current.FullName, "40-Host", "Wsm.Service.Host"),
                     })
            {
                var binDirectory = Path.Combine(projectDirectory, "bin");
                if (!Directory.Exists(binDirectory))
                {
                    continue;
                }

                var match = Directory
                    .EnumerateFiles(binDirectory, ExeName, SearchOption.AllDirectories)
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .FirstOrDefault();

                if (match is not null)
                {
                    return match;
                }
            }
        }

        return null;
    }

    /// <summary>The installed/relative candidates for a base directory (testable).</summary>
    internal static IEnumerable<string> EnumerateCandidates(string baseDirectory)
    {
        yield return Path.Combine(baseDirectory, "agent", ExeName);
        yield return Path.Combine(baseDirectory, ExeName);
        yield return Path.GetFullPath(Path.Combine(baseDirectory, "..", "agent", ExeName));
        yield return Path.GetFullPath(Path.Combine(baseDirectory, "..", ExeName));
    }
}
