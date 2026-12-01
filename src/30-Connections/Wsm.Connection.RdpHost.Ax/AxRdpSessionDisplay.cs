using AxMSTSCLib;
using MSTSCLib;
using Wsm.Connection.RdpBase;

namespace Wsm.Connection.RdpHost.Ax;

/// <summary>
/// Applies a live display change to the connected <c>mstscax</c> session through
/// <c>IMsRdpClient9.UpdateSessionDisplaySettings</c>.
/// <para>
/// This is the supported way to resize a session that is already connected;
/// <c>DesktopWidth</c>/<c>DesktopHeight</c> only choose the size at connect time.
/// The desktop and the physical size are both the hosted surface's device
/// pixels, so the guest desktop is 1:1 with the surface, and the desktop scale
/// factor follows the monitor the window is on: dragging the window to a
/// high-DPI display renegotiates the guest at that percentage, and a Windows
/// guest re-renders its UI at the new scale (it does not get upscaled locally).
/// </para>
/// <para>
/// The device scale factor is kept at 100: the protocol only accepts 100, 140
/// and 180, and an invalid value would make the server ignore the desktop scale
/// factor too (MS-RDPEDISP 2.2.2.2.1).
/// </para>
/// <para>
/// The control refuses this call on sessions that do not support dynamic
/// resizing (for example a container/framebuffer session); the exception is
/// logged and propagated so the host can fall back to the connect-time
/// properties.
/// </para>
/// </summary>
internal sealed class AxRdpSessionDisplay : IRdpSessionDisplay
{
    /// <summary>No rotation.</summary>
    private const uint NoOrientation = 0u;

    private readonly AxMsRdpClient10NotSafeForScripting _client;

    public AxRdpSessionDisplay(AxMsRdpClient10NotSafeForScripting client)
    {
        _client = client;
    }

    /// <inheritdoc />
    public void UpdateDisplay(RdpSessionDisplaySettings settings)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(settings.WidthPixels, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(settings.HeightPixels, 1);

        var desktopScaleFactor = Math.Clamp(
            settings.DesktopScaleFactor,
            RdpDisplayScale.OneToOne,
            RdpDisplayScale.Maximum);

        // Only the three documented device scale factors are legal. Anything else
        // would make the server drop the desktop scale factor as well.
        var deviceScaleFactor = settings.DeviceScaleFactor is 100 or 140 or 180
            ? settings.DeviceScaleFactor
            : RdpDisplayScale.StandardDeviceScaleFactor;

        try
        {
            var client9 = (IMsRdpClient9)_client.GetOcx()!;
            client9.UpdateSessionDisplaySettings(
                (uint)settings.WidthPixels,
                (uint)settings.HeightPixels,
                (uint)settings.WidthPixels,
                (uint)settings.HeightPixels,
                NoOrientation,
                (uint)desktopScaleFactor,
                (uint)deviceScaleFactor);
        }
        catch (Exception ex)
        {
            ConnectionEventLog.Write(
                "SessionDisplayUpdateFailed",
                $"{settings.WidthPixels}x{settings.HeightPixels}@{desktopScaleFactor}%: " +
                $"{ex.GetType().Name}: {ex.Message}");
            throw;
        }
    }
}
