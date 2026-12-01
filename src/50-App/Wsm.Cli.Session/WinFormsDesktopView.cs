using System.Threading;

namespace Wsm.Cli;

/// <summary>
/// In-process container-desktop viewer. WinForms requires an STA thread, so the
/// viewer gets a dedicated one instead of running on the CLI's main thread.
/// </summary>
internal sealed class WinFormsDesktopView : ICliDesktopView
{
    public int PrintTable(string framePath, int seconds)
        => DesktopMirrorViewCommand.PrintTable(framePath, seconds);

    public int Run(
        string framePath,
        int seconds,
        string inputPrefix,
        string mode,
        int offsetX,
        int offsetY)
        => RunSta(() => string.Equals(mode, "windows", StringComparison.OrdinalIgnoreCase)
            ? DesktopMirrorViewCommand.Run(framePath, seconds, inputPrefix, offsetX, offsetY)
            : DesktopViewCommand.Run(framePath, seconds, inputPrefix));

    private static int RunSta(Func<int> action)
    {
        var result = 1;
        Exception? failure = null;

        var thread = new Thread(() =>
        {
            try
            {
                result = action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        })
        {
            IsBackground = false,
            Name = "wsm-session.desktop-view",
        };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (failure is not null)
        {
            throw new InvalidOperationException("The desktop viewer failed.", failure);
        }

        return result;
    }
}
