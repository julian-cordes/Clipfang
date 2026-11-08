using GifCreator.Core.Capture;
using GifCreator.Core.Export;

namespace GifCreator.Core.Tests;

public class CommandTests
{
    private static CaptureTarget Target(int adapter = 0, int output = 1) => new(
        new DisplayOutput(adapter, output, "x", new PixelRect(1920, -62, 1680, 1050)),
        new PixelRect(80, 22, 301, 201),
        false);

    private static string After(List<string> args, string key) => args[args.IndexOf(key) + 1];

    [Fact]
    public void Capture_uses_ddagrab_with_monitor_relative_region()
    {
        var args = CaptureCommand.Build(new CaptureRequest(Target(), MasterEncoder.Nvenc, "m.mkv", Fps: 30, DrawMouse: false));
        var graph = After(args, "-filter_complex");

        Assert.Contains("ddagrab=output_idx=1:framerate=30:video_size=301x201:offset_x=80:offset_y=22:draw_mouse=0", graph);
        Assert.Contains("showinfo", graph);
        Assert.Contains("fps=30", graph);
        Assert.Contains("format=yuv444p", graph);
        Assert.Equal("m.mkv", args[^1]);
        Assert.DoesNotContain("-init_hw_device", args);
    }

    [Fact]
    public void Capture_on_second_adapter_selects_the_adapter()
    {
        var args = CaptureCommand.Build(new CaptureRequest(Target(adapter: 1), MasterEncoder.X264, "m.mkv"));

        Assert.Equal("d3d11va=d:1", After(args, "-init_hw_device"));
        Assert.Equal("libx264", After(args, "-c:v"));
    }

    [Fact]
    public void Amf_master_uses_420_because_amf_has_no_444()
    {
        var args = CaptureCommand.Build(new CaptureRequest(Target(), MasterEncoder.Amf, "m.mkv"));

        Assert.Contains("format=yuv420p", After(args, "-filter_complex"));
    }

    [Fact]
    public void Gif_uses_two_passes_and_loops_by_default()
    {
        var steps = ExportCommand.Steps(new GifOptions("m.mkv", "o.gif") { Fps = 12, MaxWidth = 480 });

        Assert.Equal(2, steps.Count);
        var palette = After(steps[0], "-vf");
        Assert.Contains("fps=12", palette);
        Assert.Contains("min(480,iw)", palette);
        Assert.Contains("palettegen=max_colors=256:stats_mode=diff", palette);
        Assert.Equal("o.gif.palette.png", steps[0][^1]);

        var graph = After(steps[1], "-filter_complex");
        Assert.Contains("fps=12", graph);
        Assert.Contains("min(480,iw)", graph);
        Assert.Contains("[v][1:v]paletteuse=dither=sierra2_4a:diff_mode=rectangle", graph);
        Assert.DoesNotContain("palettegen", graph);
        Assert.Contains("o.gif.palette.png", steps[1]);
        Assert.Equal("0", After(steps[1], "-loop"));
    }

    [Fact]
    public void Gif_trim_applies_identically_to_both_passes()
    {
        var steps = ExportCommand.Steps(new GifOptions("m.mkv", "o.gif") { TrimStart = 1.5, TrimEnd = 4.25 });

        foreach (var step in steps)
        {
            Assert.Equal("1.5", After(step, "-ss"));
            Assert.Equal("2.75", After(step, "-t"));
        }
    }

    [Fact]
    public void Mp4_needs_a_single_pass_without_temp_file()
    {
        var options = new Mp4Options("m.mkv", "o.mp4");

        Assert.Single(ExportCommand.Steps(options));
        Assert.Null(ExportCommand.TempFile(options));
    }

    [Fact]
    public void Gif_without_loop_plays_once()
    {
        var args = ExportCommand.Build(new GifOptions("m.mkv", "o.gif") { Loop = false });

        Assert.Equal("-1", After(args, "-loop"));
    }

    [Fact]
    public void Mp4_forces_even_dimensions_and_web_playback()
    {
        var args = ExportCommand.Build(new Mp4Options("m.mkv", "o.mp4"));
        var filter = After(args, "-vf");

        Assert.Contains("trunc(iw/2)*2:trunc(ih/2)*2", filter);
        Assert.Contains("format=yuv420p", filter);
        Assert.Equal("+faststart", After(args, "-movflags"));
    }

    [Fact]
    public void Trim_becomes_seek_and_duration_with_invariant_decimals()
    {
        var args = ExportCommand.Build(new Mp4Options("m.mkv", "o.mp4") { TrimStart = 1.5, TrimEnd = 4.25 });

        Assert.Equal("1.5", After(args, "-ss"));
        Assert.Equal("2.75", After(args, "-t"));
        Assert.True(args.IndexOf("-ss") < args.IndexOf("-i"));
    }

    [Fact]
    public void Without_trim_no_seek_is_added()
    {
        var args = ExportCommand.Build(new GifOptions("m.mkv", "o.gif"));

        Assert.DoesNotContain("-ss", args);
        Assert.DoesNotContain("-t", args);
    }
}
