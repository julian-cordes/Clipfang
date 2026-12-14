using Clipfang.Core.Export;

namespace Clipfang.Core.Tests;

public class ExportChoiceTests
{
    private static string After(List<string> args, string key) => args[args.IndexOf(key) + 1];

    private static ExportChoice Gif(ExportQuality quality = ExportQuality.High) => new(ExportFormat.Gif, 12, 640, quality, Loop: false);

    [Fact]
    public void Gif_choice_carries_fps_width_and_loop()
    {
        var o = Assert.IsType<GifOptions>(Gif().ToOptions("m", "o.gif", 0, 10, 10));

        Assert.Equal(12, o.Fps);
        Assert.Equal(640, o.MaxWidth);
        Assert.False(o.Loop);
    }

    [Theory]
    [InlineData(ExportQuality.High, 256, "sierra2_4a")]
    [InlineData(ExportQuality.Medium, 128, "sierra2_4a")]
    [InlineData(ExportQuality.Low, 64, "bayer")]
    public void Gif_quality_sets_colors_and_dither(ExportQuality quality, int colors, string dither)
    {
        var o = Assert.IsType<GifOptions>(Gif(quality).ToOptions("m", "o.gif", 0, 10, 10));

        Assert.Equal(colors, o.MaxColors);
        Assert.Equal(dither, o.Dither);
    }

    [Fact]
    public void Mp4_always_uses_master_fps()
    {
        var o = Assert.IsType<Mp4Options>(new ExportChoice(ExportFormat.Mp4, 12, null, ExportQuality.High).ToOptions("m", "o.mp4", 0, 10, 10));

        Assert.Equal(TrimRange.MasterFps, o.Fps);
    }

    [Theory]
    [InlineData(ExportQuality.High, 20)]
    [InlineData(ExportQuality.Medium, 24)]
    [InlineData(ExportQuality.Low, 28)]
    public void Mp4_quality_sets_crf(ExportQuality quality, int crf)
    {
        var o = Assert.IsType<Mp4Options>(new ExportChoice(ExportFormat.Mp4, 30, null, quality).ToOptions("m", "o.mp4", 0, 10, 10));

        Assert.Equal(crf, o.Crf);
    }

    [Fact]
    public void Full_range_adds_no_trim()
    {
        var o = Gif().ToOptions("m", "o.gif", 0.001, 9.999, 10);

        Assert.Null(o.TrimStart);
        Assert.Null(o.TrimEnd);
    }

    [Fact]
    public void Inner_range_is_passed_as_trim()
    {
        var o = Gif().ToOptions("m", "o.gif", 2, 7, 10);

        Assert.Equal(2, o.TrimStart);
        Assert.Equal(7, o.TrimEnd);
    }

    [Fact]
    public void Output_duration_counts_only_the_trimmed_part()
    {
        Assert.Equal(5, Gif().ToOptions("m", "o.gif", 2, 7, 10).OutputDuration(10));
        Assert.Equal(10, Gif().ToOptions("m", "o.gif", 0, 10, 10).OutputDuration(10));
        Assert.Equal(8, Gif().ToOptions("m", "o.gif", 2, 10, 10).OutputDuration(10));
    }

    [Fact]
    public void Trim_bounds_stay_one_frame_apart_and_inside_the_clip()
    {
        Assert.Equal(5 - TrimRange.Frame, TrimRange.ClampStart(6, 5), 6);
        Assert.Equal(0, TrimRange.ClampStart(-1, 5));
        Assert.Equal(5 + TrimRange.Frame, TrimRange.ClampEnd(4, 5, 10), 6);
        Assert.Equal(10, TrimRange.ClampEnd(12, 5, 10));
    }

    [Theory]
    [InlineData(1920, 1080, 1280, 720)]
    [InlineData(321, 241, 320, 240)]
    [InlineData(40, 30, 64, 48)]
    public void Proxy_size_is_even_capped_and_decodable(int w, int h, int expectedW, int expectedH)
    {
        Assert.Equal((expectedW, expectedH), ExportCommand.ProxySize(w, h));
    }

    [Fact]
    public void Proxy_keeps_the_master_timeline_and_seeks_fast()
    {
        var args = ExportCommand.Build(new ProxyOptions("m.mkv", "p.mp4", 320, 240));

        Assert.DoesNotContain("-ss", args);
        Assert.DoesNotContain("-t", args);
        Assert.Contains("scale=320:240", After(args, "-vf"));
        Assert.Contains("format=yuv420p", After(args, "-vf"));
        Assert.Equal("15", After(args, "-g"));
        Assert.Contains("-an", args);
    }

    [Fact]
    public void Short_clip_is_sampled_completely()
    {
        Assert.Equal([(1.0, 3.0)], SizeEstimator.SampleWindows(1, 3));
    }

    [Fact]
    public void Long_clip_gets_evenly_spread_samples_inside_the_range()
    {
        var windows = SizeEstimator.SampleWindows(10, 40);

        Assert.Equal(3, windows.Count);
        Assert.Equal((14.5, 15.5), windows[0]);
        Assert.Equal((24.5, 25.5), windows[1]);
        Assert.Equal((34.5, 35.5), windows[2]);
    }

    [Fact]
    public void Extrapolation_scales_by_duration()
    {
        Assert.Equal(1000, SizeEstimator.Extrapolate([100, 200], 3, 10));
        Assert.Equal(0, SizeEstimator.Extrapolate([], 0, 10));
    }

    [Fact]
    public void Probe_output_is_parsed_in_any_order()
    {
        var info = MediaProbe.Parse("width=321\r\nheight=241\r\nduration=3.033000\r\n");

        Assert.Equal(new MediaInfo(3.033, 321, 241), info);
    }

    [Theory]
    [InlineData("width=321\nheight=241\nduration=N/A\n")]
    [InlineData("duration=3.0\n")]
    [InlineData("")]
    public void Unusable_probe_output_is_an_error(string output)
    {
        Assert.Throws<InvalidOperationException>(() => MediaProbe.Parse(output));
    }

    [Fact]
    public void Redirected_data_dir_moves_the_export_folder()
    {
        Assert.Equal(Path.Combine("D:\\t", "exports"), AppPaths.ResolveExportFolder("D:\\t", "V"));
        Assert.Equal("V", AppPaths.ResolveExportFolder(null, "V"));
        Assert.Equal("V", AppPaths.ResolveExportFolder("", "V"));
    }
}
