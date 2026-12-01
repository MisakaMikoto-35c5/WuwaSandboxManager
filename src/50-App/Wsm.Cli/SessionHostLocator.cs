using System.Diagnostics;

namespace Wsm.Cli;

/// <summary>
/// Locates the <c>wsm-session.exe</c> companion that hosts the WPF/RAIL RDP
/// connectors and the WinForms container-desktop viewer. It is published next
/// to the AOT CLI; during development it is found under the companion's build
/// output.
/// </summary>
internal static class SessionHostLocator
{
    private const string ExeName = "wsm-session.exe";

    public static string Find()
    {
        var besideCli = Path.Combine(AppContext.BaseDirectory, ExeName);
        if (File.Exists(besideCli))
        {
            return besideCli;
        }

        // Development layout: <repo>\src\50-App\Wsm.Cli.Session\bin\<config>\net10.0-windows\wsm-session.exe
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (!File.Exists(Path.Combine(directory.FullName, "WindowsSandboxManager.slnx")))
            {
                continue;
            }

            foreach (var configuration in new[] { "Release", "Debug" })
            {
                var candidate = Path.Combine(
                    directory.FullName,
                    "src",
                    "50-App",
                    "Wsm.Cli.Session",
                    "bin",
                    configuration,
                    "net10.0-windows",
                    ExeName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        throw new FileNotFoundException(
            $"The session companion '{ExeName}' was not found next to '{Environment.ProcessPath}'. " +
            "Session presentation and the desktop viewer require it; publish/build the Wsm.Cli.Session project.");
    }

    public static ProcessStartInfo CreateStartInfo(string executable)
        => new(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
}
