using System.Runtime.InteropServices;

namespace Wsm.Rdp.WinUI;

/// <summary>
/// Win32 interop used to place the owned WinForms RDP popup over the WinUI
/// surface and to keep its pixels per-monitor aware.
/// </summary>
internal static class NativeMethods
{
    public const uint SwpNoZOrder = 0x0004;
    public const uint SwpNoActivate = 0x0010;
    public const int SwShow = 5;
    public const int SwHide = 0;

    /// <summary><c>DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2</c>.</summary>
    private static readonly nint PerMonitorAwareV2 = new(-4);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool ClientToScreen(IntPtr hWnd, ref Point point);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint GetDpiForWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);

    /// <summary>
    /// Runs the caller's WinForms/ActiveX window creation while the thread is
    /// per-monitor-DPI-aware (V2), restoring the previous context afterwards.
    /// The WinUI 3 process already declares <c>PerMonitorV2</c>; this scope keeps
    /// the hosted popup on the same contract no matter what WinForms' own high
    /// DPI default is, so the RDP surface is always laid out in physical pixels.
    /// A failure to change the context is ignored: the manifest's awareness then
    /// simply stays in effect.
    /// </summary>
    public static IDisposable UsePerMonitorAwareDpi()
        => new DpiAwarenessScope(SetThreadDpiAwarenessContext(PerMonitorAwareV2));

    [StructLayout(LayoutKind.Sequential)]
    public struct Point
    {
        public int X;
        public int Y;
    }

    private sealed class DpiAwarenessScope : IDisposable
    {
        private readonly nint _previous;

        public DpiAwarenessScope(nint previous) => _previous = previous;

        public void Dispose()
        {
            if (_previous != nint.Zero)
            {
                _ = SetThreadDpiAwarenessContext(_previous);
            }
        }
    }
}
