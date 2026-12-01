namespace Wsm.Connection.RdpBase;

/// <summary>
/// The display a connected RDP session is asked to present: the surface size in
/// device pixels plus the hosting monitor's display scaling.
/// </summary>
/// <param name="WidthPixels">Guest desktop width in device pixels (the hosted surface width).</param>
/// <param name="HeightPixels">Guest desktop height in device pixels (the hosted surface height).</param>
/// <param name="DesktopScaleFactor">
/// The hosting monitor's display scaling in percent (100 = 96 DPI, 150 = 144 DPI),
/// as computed by <see cref="RdpDisplayScale"/>. The server renders the guest UI at
/// this scale instead of rendering at 100% for a high-DPI surface, which would make
/// the guest UI too small.
/// </param>
/// <param name="DeviceScaleFactor">
/// The device scale factor reported to the session; see
/// <see cref="RdpDisplayScale.StandardDeviceScaleFactor"/>.
/// </param>
public readonly record struct RdpSessionDisplaySettings(
    int WidthPixels,
    int HeightPixels,
    int DesktopScaleFactor,
    int DeviceScaleFactor = RdpDisplayScale.StandardDeviceScaleFactor);
