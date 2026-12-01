namespace Wsm.Connection.RdpHost;

/// <summary>A rectangle in physical pixels relative to the hosting window's client origin.</summary>
public readonly record struct RdpPixelRect(int X, int Y, int Width, int Height);

/// <summary>
/// Maps the device-independent-pixel (DIP) rectangle of a XAML surface to the
/// physical-pixel rectangle an HWND-hosted RDP surface must occupy.
/// <para>
/// The hosted <c>mstscax</c> control negotiates its guest desktop against the
/// control's own size, so the mapping has to be exact: a surface that has not
/// been measured yet (a zero/NaN extent, or anything smaller than
/// <see cref="MinimumSurfacePixels"/>) must <b>not</b> produce a rectangle. A
/// connector that clamps an unmeasured surface to "1 x 1" and connects hands the
/// session a 1 x 1 desktop, and <c>SmartSizing</c> then stretches that image
/// over the real window — a permanently soft picture. Callers therefore map,
/// and skip positioning (and starting the session) while the result is false.
/// </para>
/// </summary>
public static class RdpSurfaceGeometry
{
    /// <summary>
    /// The smallest surface, in physical pixels, that is worth starting an RDP
    /// surface for. Anything smaller is treated as "not measured yet".
    /// </summary>
    public const int MinimumSurfacePixels = 64;

    /// <summary>
    /// Converts a surface rectangle expressed in DIPs (relative to the XAML
    /// root/visual its offset was taken against) into physical pixels, adding
    /// the hosting window's client-area origin.
    /// </summary>
    /// <param name="leftDip">The surface's left edge in DIPs.</param>
    /// <param name="topDip">The surface's top edge in DIPs.</param>
    /// <param name="widthDip">The surface's width in DIPs.</param>
    /// <param name="heightDip">The surface's height in DIPs.</param>
    /// <param name="scale">DIP-to-physical ratio, i.e. <c>XamlRoot.RasterizationScale</c>.</param>
    /// <param name="clientOriginX">Screen X of the hosting window's client origin.</param>
    /// <param name="clientOriginY">Screen Y of the hosting window's client origin.</param>
    /// <param name="rect">The physical-pixel rectangle, when the surface is measurable.</param>
    /// <returns>
    /// False when the surface has not been measured (non-finite or non-positive
    /// extent, a non-positive scale, or a result below
    /// <see cref="MinimumSurfacePixels"/>).
    /// </returns>
    public static bool TryMapToPixels(
        double leftDip,
        double topDip,
        double widthDip,
        double heightDip,
        double scale,
        int clientOriginX,
        int clientOriginY,
        out RdpPixelRect rect)
    {
        rect = default;

        if (!IsFinite(leftDip) || !IsFinite(topDip) || !IsFinite(widthDip) || !IsFinite(heightDip))
        {
            return false;
        }

        if (!IsFinite(scale) || scale <= 0)
        {
            return false;
        }

        if (widthDip <= 0 || heightDip <= 0)
        {
            return false;
        }

        if (!TryRound(widthDip * scale, out var width) ||
            !TryRound(heightDip * scale, out var height) ||
            !TryRound(leftDip * scale, out var left) ||
            !TryRound(topDip * scale, out var top))
        {
            return false;
        }

        if (width < MinimumSurfacePixels || height < MinimumSurfacePixels)
        {
            return false;
        }

        if (!TryAdd(left, clientOriginX, out var x) || !TryAdd(top, clientOriginY, out var y))
        {
            return false;
        }

        rect = new RdpPixelRect(x, y, width, height);
        return true;
    }

    private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

    private static bool TryRound(double value, out int result)
    {
        var rounded = Math.Round(value, MidpointRounding.AwayFromZero);
        if (!IsFinite(rounded) || rounded < int.MinValue || rounded > int.MaxValue)
        {
            result = 0;
            return false;
        }

        result = (int)rounded;
        return true;
    }

    private static bool TryAdd(int value, int delta, out int result)
    {
        var sum = (long)value + delta;
        if (sum < int.MinValue || sum > int.MaxValue)
        {
            result = 0;
            return false;
        }

        result = (int)sum;
        return true;
    }
}
