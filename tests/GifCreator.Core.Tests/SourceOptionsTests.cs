using GifCreator.Core.Capture;

namespace GifCreator.Core.Tests;

public class SourceOptionsTests
{
    // Dieselbe Anordnung wie am Entwicklungsrechner: DXGI liefert den Nebenmonitor hier bewusst zuerst.
    private static readonly DisplayOutput Secondary = new(0, 1, @"\\.\DISPLAY6", new PixelRect(1920, -62, 1680, 1050));
    private static readonly DisplayOutput Primary = new(0, 0, @"\\.\DISPLAY7", new PixelRect(0, 0, 1920, 1080));
    private static readonly DisplayOutput[] Outputs = [Secondary, Primary];

    [Fact]
    public void Primary_monitor_comes_first_and_is_named_by_size_not_device()
    {
        var labels = SourceOptions.Build(Outputs).Select(o => o.Label).ToList();

        Assert.Equal("Freier Bereich", labels[0]);
        Assert.Equal("Monitor 1 (1920 × 1080, Hauptmonitor)", labels[1]);
        Assert.Equal("Monitor 2 (1680 × 1050)", labels[2]);
        Assert.DoesNotContain(labels, l => l.Contains("DISPLAY"));
    }

    [Fact]
    public void Monitor_option_gives_exact_monitor_bounds()
    {
        var option = SourceOptions.Build(Outputs).Single(o => o.Monitor == Secondary.Bounds);

        Assert.Equal(Secondary.Bounds, SourceOptions.Apply(option, new PixelRect(5, 5, 100, 100), Outputs));
    }

    [Fact]
    public void Free_option_changes_nothing()
    {
        var free = SourceOptions.Build(Outputs)[0];

        Assert.Null(SourceOptions.Apply(free, new PixelRect(5, 5, 100, 100), Outputs));
    }

    [Theory]
    [InlineData(1920, -62, 1680, 1050, "Monitor 2 (1680 × 1050)")]
    [InlineData(10, 10, 1280, 720, "1280 × 720")]
    [InlineData(10, 10, 333, 222, "Freier Bereich")]
    // Gleich groß wie der Hauptmonitor, liegt aber nicht darauf: ist die feste Größe, nicht der Monitor.
    [InlineData(10, 0, 1920, 1080, "1920 × 1080")]
    public void Selection_is_derived_from_the_region(int x, int y, int w, int h, string expected)
    {
        var options = SourceOptions.Build(Outputs);

        Assert.Equal(expected, SourceOptions.Match(options, new PixelRect(x, y, w, h)).Label);
    }

    [Fact]
    public void Fit_keeps_top_left_when_there_is_room()
    {
        Assert.Equal(new PixelRect(100, 50, 640, 360),
            SourceOptions.FitSize(new PixelRect(100, 50, 200, 200), 640, 360, Outputs));
    }

    [Fact]
    public void Fit_moves_back_onto_the_monitor()
    {
        Assert.Equal(new PixelRect(640, 360, 1280, 720),
            SourceOptions.FitSize(new PixelRect(1700, 900, 200, 100), 1280, 720, Outputs));
    }

    [Fact]
    public void Fit_stays_on_the_monitor_of_the_region_and_handles_negative_coordinates()
    {
        Assert.Equal(new PixelRect(1950, -62, 640, 360),
            SourceOptions.FitSize(new PixelRect(1950, -62, 40, 40), 640, 360, Outputs));
    }

    [Fact]
    public void Fit_limits_the_size_to_a_smaller_monitor()
    {
        Assert.Equal(new PixelRect(1920, -62, 1680, 1050),
            SourceOptions.FitSize(new PixelRect(2000, 0, 100, 100), 1920, 1080, Outputs));
    }
}

public class WindowHitTests
{
    private static readonly WindowCandidate Top = new("Chrome", new PixelRect(100, 100, 200, 200));
    private static readonly WindowCandidate Below = new("Notepad", new PixelRect(0, 0, 500, 500));
    private static readonly WindowCandidate Desktop = new("Progman", new PixelRect(0, 0, 4000, 2000));

    [Fact]
    public void Takes_the_topmost_window_under_the_point()
    {
        Assert.Equal(Top, WindowHit.TopmostAt(150, 150, [Top, Below, Desktop]));
    }

    [Fact]
    public void Falls_through_to_the_window_below_outside_the_top_one()
    {
        Assert.Equal(Below, WindowHit.TopmostAt(50, 50, [Top, Below, Desktop]));
    }

    [Theory]
    [InlineData("Progman")]
    [InlineData("WorkerW")]
    public void Desktop_is_not_a_window(string desktopClass)
    {
        Assert.Null(WindowHit.TopmostAt(1000, 1000, [Top, Below, new WindowCandidate(desktopClass, Desktop.Bounds)]));
    }

    [Fact]
    public void Window_above_the_desktop_still_wins()
    {
        Assert.Equal(Below, WindowHit.TopmostAt(50, 50, [Below, Desktop]));
    }

    [Theory]
    [InlineData(100, 100, true)]
    [InlineData(299, 299, true)]
    [InlineData(300, 100, false)]
    [InlineData(100, 300, false)]
    public void Right_and_bottom_edges_are_outside(int x, int y, bool hit)
    {
        Assert.Equal(hit, WindowHit.TopmostAt(x, y, [Top]) is not null);
    }

    [Fact]
    public void Nothing_under_the_point_gives_null()
    {
        Assert.Null(WindowHit.TopmostAt(5000, 5000, [Top, Below]));
    }
}
