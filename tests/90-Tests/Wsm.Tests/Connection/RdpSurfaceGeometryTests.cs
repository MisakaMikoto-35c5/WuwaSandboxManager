using Wsm.Connection.RdpHost;
using Xunit;

namespace Wsm.Tests.Connection;

/// <summary>
/// The DIP-to-physical mapping the WinUI 3 connector uses to place the hosted
/// <c>mstscax</c> surface. A wrong (or degenerate) result here is what turns the
/// guest desktop into a <c>SmartSizing</c>-upscaled image, so the unmeasured
/// guard is covered as carefully as the arithmetic.
/// </summary>
public sealed class RdpSurfaceGeometryTests
{
    [Fact]
    public void Maps_a_measured_surface_at_one_to_one()
    {
        var mapped = RdpSurfaceGeometry.TryMapToPixels(
            leftDip: 0,
            topDip: 42,
            widthDip: 1264,
            heightDip: 727,
            scale: 1.0,
            clientOriginX: 100,
            clientOriginY: 50,
            out var rect);

        Assert.True(mapped);
        Assert.Equal(new RdpPixelRect(100, 92, 1264, 727), rect);
    }

    [Fact]
    public void Maps_a_measured_surface_at_150_percent()
    {
        var mapped = RdpSurfaceGeometry.TryMapToPixels(
            leftDip: 0,
            topDip: 42,
            widthDip: 1264,
            heightDip: 727,
            scale: 1.5,
            clientOriginX: 0,
            clientOriginY: 0,
            out var rect);

        Assert.True(mapped);
        // 727 * 1.5 = 1090.5 -> rounds away from zero.
        Assert.Equal(new RdpPixelRect(0, 63, 1896, 1091), rect);
    }

    [Fact]
    public void Rounds_fractional_offsets_and_sizes_away_from_zero()
    {
        var mapped = RdpSurfaceGeometry.TryMapToPixels(
            leftDip: 10.4,
            topDip: 20.5,
            widthDip: 721.2,
            heightDip: 480.4,
            scale: 1.25,
            clientOriginX: 0,
            clientOriginY: 0,
            out var rect);

        Assert.True(mapped);
        // 10.4*1.25 = 13 exactly; 20.5*1.25 = 25.625 -> 26; 721.2*1.25 = 901.5 -> 902.
        Assert.Equal(new RdpPixelRect(13, 26, 902, 601), rect);
    }

    [Fact]
    public void Applies_a_negative_client_origin()
    {
        var mapped = RdpSurfaceGeometry.TryMapToPixels(0, 0, 100, 100, 1.0, -1920, -40, out var rect);

        Assert.True(mapped);
        Assert.Equal(new RdpPixelRect(-1920, -40, 100, 100), rect);
    }

    [Theory]
    [InlineData(0, 727)]   // first layout pass: ActualWidth is still 0
    [InlineData(1264, 0)]  // zero height
    [InlineData(1, 1)]     // the old "clamp to 1 x 1" behaviour
    [InlineData(40, 40)]   // below the minimum surface size
    public void Rejects_an_unmeasured_or_degenerate_surface(double widthDip, double heightDip)
    {
        Assert.False(RdpSurfaceGeometry.TryMapToPixels(0, 42, widthDip, heightDip, 1.0, 0, 0, out _));
    }

    [Fact]
    public void Rejects_non_finite_inputs()
    {
        Assert.False(RdpSurfaceGeometry.TryMapToPixels(double.NaN, 0, 1264, 727, 1.0, 0, 0, out _));
        Assert.False(RdpSurfaceGeometry.TryMapToPixels(0, double.PositiveInfinity, 1264, 727, 1.0, 0, 0, out _));
        Assert.False(RdpSurfaceGeometry.TryMapToPixels(0, 0, double.NaN, 727, 1.0, 0, 0, out _));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    public void Rejects_a_non_positive_scale(double scale)
    {
        Assert.False(RdpSurfaceGeometry.TryMapToPixels(0, 42, 1264, 727, scale, 0, 0, out _));
    }

    [Fact]
    public void Rejects_a_surface_that_would_overflow_pixel_coordinates()
    {
        Assert.False(RdpSurfaceGeometry.TryMapToPixels(double.MaxValue, 0, 1264, 727, 1.0, 0, 0, out _));
    }
}
