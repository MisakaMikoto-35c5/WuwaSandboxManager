namespace Wsm.Connection.RdpBase;

/// <summary>
/// The display scale factors an RDP session is negotiated with.
/// <para>
/// The desktop factor converts a monitor's DIP scaling
/// (<c>XamlRoot.RasterizationScale</c>) into the percentage the guest renders at.
/// RDP accepts 100–500% (MS-RDPEDISP 2.2.2.2.1: values outside that range are
/// ignored). A monitor at 150% therefore asks the guest for a 150% desktop while
/// the session desktop stays the physical pixel size of the hosted surface: the
/// guest renders its UI at 144 DPI inside the same pixel grid, so the picture
/// remains one device pixel per surface pixel and the guest UI keeps the same
/// apparent size as the local UI instead of being drawn at 100% (too small) and
/// stretched by <c>SmartSizing</c> (soft).
/// </para>
/// </summary>
public static class RdpDisplayScale
{
    /// <summary>100%: 96 DPI, one guest pixel per surface pixel.</summary>
    public const int OneToOne = 100;

    /// <summary>The largest desktop scale factor the RDP display control accepts.</summary>
    public const int Maximum = 500;

    /// <summary>
    /// The device scale factor reported to the session. The protocol only accepts
    /// 100, 140 and 180 (MS-RDPEDISP 2.2.2.2.1), and an invalid value makes the
    /// server ignore the desktop scale factor too, so the standard 100 is sent and
    /// the monitor scaling is carried by the desktop factor instead.
    /// </summary>
    public const int StandardDeviceScaleFactor = 100;

    /// <summary>
    /// Snaps a rasterization scale to the protocol's integer percentage. Unknown
    /// scales (NaN, infinite, non-positive) fall back to <see cref="OneToOne"/>,
    /// and out-of-range values are clamped.
    /// </summary>
    public static int FromRasterizationScale(double rasterizationScale)
    {
        if (double.IsNaN(rasterizationScale) ||
            double.IsInfinity(rasterizationScale) ||
            rasterizationScale <= 0)
        {
            return OneToOne;
        }

        var percent = (int)Math.Round(rasterizationScale * 100, MidpointRounding.AwayFromZero);
        return Math.Clamp(percent, OneToOne, Maximum);
    }
}
