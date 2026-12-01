using System.Diagnostics;

namespace Wsm.Cli;

/// <summary>
/// Native AOT implementation of the desktop-viewer port: forwards the request
/// to <c>wsm-session desktop-view ...</c> (WinForms) and relays its console output.
/// </summary>
internal sealed class ProcessDesktopView : ICliDesktopView
{
    public int PrintTable(string framePath, int seconds)
        => Run(new[]
        {
            "desktop-view",
            "--frame", framePath,
            "--seconds", seconds.ToString(),
            "--print-table",
        });

    public int Run(
        string framePath,
        int seconds,
        string inputPrefix,
        string mode,
        int offsetX,
        int offsetY)
        => Run(new[]
        {
            "desktop-view",
            "--frame", framePath,
            "--seconds", seconds.ToString(),
            "--input-prefix", inputPrefix,
            "--mode", mode,
            "--offset-x", offsetX.ToString(),
            "--offset-y", offsetY.ToString(),
        });

    private static int Run(IReadOnlyList<string> arguments)
    {
        var executable = SessionHostLocator.Find();
        var startInfo = SessionHostLocator.CreateStartInfo(executable);
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Failed to start '{executable}'.");

        // Read both streams before waiting so a full pipe cannot deadlock the child.
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit();

        Console.Out.Write(stdout.GetAwaiter().GetResult());
        Console.Error.Write(stderr.GetAwaiter().GetResult());
        return process.ExitCode;
    }
}
