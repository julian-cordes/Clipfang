using GifCreator.Core.Capture;

namespace GifCreator.Core.Tests;

public class RegionResolverTests
{
    // Die reale Anordnung dieses Rechners: Nebenmonitor rechts, um 62 Pixel nach oben versetzt.
    private static readonly DisplayOutput Main = new(0, 0, @"\\.\DISPLAY7", new PixelRect(0, 0, 1920, 1080));
    private static readonly DisplayOutput Side = new(0, 1, @"\\.\DISPLAY6", new PixelRect(1920, -62, 1680, 1050));
    private static readonly DisplayOutput[] Outputs = [Main, Side];

    [Fact]
    public void Region_inside_main_monitor_keeps_coordinates()
    {
        var target = RegionResolver.Resolve(new PixelRect(100, 200, 640, 360), Outputs);

        Assert.NotNull(target);
        Assert.Same(Main, target.Output);
        Assert.Equal(new PixelRect(100, 200, 640, 360), target.MonitorRelative);
        Assert.False(target.WasClipped);
    }

    [Fact]
    public void Region_on_offset_monitor_is_converted_to_monitor_relative()
    {
        var target = RegionResolver.Resolve(new PixelRect(2000, -40, 300, 200), Outputs);

        Assert.NotNull(target);
        Assert.Same(Side, target.Output);
        Assert.Equal(new PixelRect(80, 22, 300, 200), target.MonitorRelative);
        Assert.False(target.WasClipped);
    }

    [Fact]
    public void Region_across_two_monitors_goes_to_larger_overlap_and_is_clipped()
    {
        var target = RegionResolver.Resolve(new PixelRect(1800, 100, 400, 200), Outputs);

        Assert.NotNull(target);
        Assert.Same(Side, target.Output);
        Assert.Equal(new PixelRect(0, 162, 280, 200), target.MonitorRelative);
        Assert.True(target.WasClipped);
    }

    [Fact]
    public void Region_over_the_outer_edge_is_clipped()
    {
        var target = RegionResolver.Resolve(new PixelRect(-50, -50, 300, 200), Outputs);

        Assert.NotNull(target);
        Assert.Equal(new PixelRect(0, 0, 250, 150), target.MonitorRelative);
        Assert.True(target.WasClipped);
    }

    [Theory]
    [InlineData(5000, 5000, 100, 100)] // neben allen Monitoren
    [InlineData(1910, 5, 10, 10)]      // unter der Mindestgröße
    public void Unusable_region_returns_null(int x, int y, int w, int h)
    {
        Assert.Null(RegionResolver.Resolve(new PixelRect(x, y, w, h), Outputs));
    }
}
