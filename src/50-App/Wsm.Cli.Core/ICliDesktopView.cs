namespace Wsm.Cli;

/// <summary>
/// Presents a published container-desktop buffer. The viewer needs WinForms,
/// which cannot be used from a Native AOT process, so the CLI core depends on
/// this port and each host composes an implementation: the GUI companion hosts
/// the real windows, while the AOT CLI forwards to it.
/// </summary>
public interface ICliDesktopView
{
    int PrintTable(string framePath, int seconds);

    int Run(
        string framePath,
        int seconds,
        string inputPrefix,
        string mode,
        int offsetX,
        int offsetY);
}
