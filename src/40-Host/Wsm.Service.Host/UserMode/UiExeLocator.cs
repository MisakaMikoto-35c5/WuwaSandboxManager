namespace Wsm.Service.Host.UserMode;

/// <summary>Finds the WinUI management executable from the installed or dev layout.</summary>
internal static class UiExeLocator
{
    private const string ExeName = "Wsm.Ui.WinUI.exe";

    public static string? Find()
    {
        var baseDirectory = AppContext.BaseDirectory;
        foreach (var candidate in new[]
                 {
                     Path.GetFullPath(Path.Combine(baseDirectory, "..", "ui", ExeName)),
                     Path.Combine(baseDirectory, ExeName),
                     Path.GetFullPath(Path.Combine(baseDirectory, "..", ExeName)),
                 })
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        for (var current = new DirectoryInfo(baseDirectory); current is not null; current = current.Parent)
        {
            var project = Path.Combine(current.FullName, "src", "50-App", "Wsm.Ui.WinUI");
            if (!Directory.Exists(project))
            {
                continue;
            }

            var match = Directory
                .EnumerateFiles(project, ExeName, SearchOption.AllDirectories)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
            if (match is not null)
            {
                return match;
            }
        }

        return null;
    }
}
