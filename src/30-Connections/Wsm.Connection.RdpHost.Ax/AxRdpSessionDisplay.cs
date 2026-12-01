using AxMSTSCLib;
using MSTSCLib;
using Wsm.Connection.RdpBase;

namespace Wsm.Connection.RdpHost.Ax;

/// <summary>
/// Applies a live size change to the connected <c>mstscax</c> session through
/// <c>IMsRdpClient9.UpdateSessionDisplaySettings</c>.
/// <para>
/// This is the supported way to resize a session that is already connected;
/// <c>DesktopWidth</c>/<c>DesktopHeight</c> only choose the size at connect time
/// (setting them afterwards leaves the guest desktop at the old resolution and
/// <c>SmartSizing</c> upscales the picture). Both scale factors are percentages
/// and are pinned to 100% so the guest desktop is exactly one pixel per device
/// pixel — the surface is already expressed in physical pixels, so any additional
/// remote scaling would soften the picture again.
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
    /// <summary>Percentage scale factors: 100% makes the remote desktop 1:1 with the surface.</summary>
    private const uint OneToOneScaleFactor = 100u;

    /// <summary>No rotation.</summary>
    private const uint NoOrientation = 0u;

    private readonly AxMsRdpClient10NotSafeForScripting _client;

    public AxRdpSessionDisplay(AxMsRdpClient10NotSafeForScripting client)
    {
        _client = client;
    }

    /// <inheritdoc />
    public void UpdateDisplay(int widthPixels, int heightPixels)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(widthPixels, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(heightPixels, 1);

        try
        {
            var client9 = (IMsRdpClient9)_client.GetOcx()!;
            client9.UpdateSessionDisplaySettings(
                (uint)widthPixels,
                (uint)heightPixels,
                (uint)widthPixels,
                (uint)heightPixels,
                NoOrientation,
                OneToOneScaleFactor,
                OneToOneScaleFactor);
        }
        catch (Exception ex)
        {
            ConnectionEventLog.Write(
                "SessionDisplayUpdateFailed",
                $"{widthPixels}x{heightPixels}: {ex.GetType().Name}: {ex.Message}");
            throw;
        }
    }
}
