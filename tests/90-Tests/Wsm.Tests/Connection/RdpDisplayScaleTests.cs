using Wsm.Connection.RdpBase;
using Xunit;

namespace Wsm.Tests.Connection;

/// <summary>
/// The monitor's DPI scale (1.5 = 150%) is what the guest is told to render its
/// UI at; the session desktop itself stays the surface's device pixels, so the
/// picture is one device pixel per surface pixel and the guest UI matches the
/// local display scaling.
/// </summary>
public sealed class RdpDisplayScaleTests
{
    [Theory]
    [InlineData(1.0, 100)]
    [InlineData(1.25, 125)]
    [InlineData(1.5, 150)]
    [InlineData(1.75, 175)]
    [InlineData(2.0, 200)]
    [InlineData(2.25, 225)]
    [InlineData(2.5, 250)]
    [InlineData(3.0, 300)]
    [InlineData(5.0, 500)]
    [InlineData(6.0, 500)]
    public void Rasterization_scale_maps_to_the_protocol_percentage(double scale, int expected)
        => Assert.Equal(expected, RdpDisplayScale.FromRasterizationScale(scale));

    [Theory]
    [InlineData(0)]
    [InlineData(-1.5)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Unknown_scale_falls_back_to_one_to_one(double scale)
        => Assert.Equal(RdpDisplayScale.OneToOne, RdpDisplayScale.FromRasterizationScale(scale));

    [Fact]
    public void Fractional_percentages_round_to_the_nearest_percentage()
        => Assert.Equal(138, RdpDisplayScale.FromRasterizationScale(1.375));
}
