namespace Wsm.Connection.RdpBase;

/// <summary>
/// The live-display control an RDP session talks to after it has connected.
/// <para>
/// <c>IMsRdpClient.DesktopWidth</c>/<c>DesktopHeight</c> choose the desktop size
/// at connect time only: Microsoft documents them as values that "must be set
/// before calling the Connect method". Changing them on a connected session does
/// not renegotiate the guest display, so the client is left with a remote
/// desktop smaller than its window and <c>SmartSizing</c> scales the image up —
/// the soft, blurry picture. The supported live-resize call is
/// <c>IMsRdpClient9.UpdateSessionDisplaySettings</c>; this contract isolates it
/// the same way <see cref="IRdpRemoteAppSettings"/> isolates the RAIL writes, so
/// a test can observe exactly which size a resize hands to the control.
/// </para>
/// </summary>
public interface IRdpSessionDisplay
{
    /// <summary>
    /// Resizes the connected session to <paramref name="widthPixels"/> by
    /// <paramref name="heightPixels"/> device pixels at 1:1 (desktop scale
    /// factor = physical size = the hosted window size).
    /// </summary>
    void UpdateDisplay(int widthPixels, int heightPixels);
}
