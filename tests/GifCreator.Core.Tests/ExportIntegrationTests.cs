using System.Diagnostics;
using System.Globalization;
using GifCreator.Core.Capture;
using GifCreator.Core.Export;

namespace GifCreator.Core.Tests;

/// <summary>Läuft mit echtem ffmpeg: Eine Testquelle dient als Master, ffprobe prüft das Ergebnis.</summary>
public sealed class ExportIntegrationTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("gifcreator-test-").FullName;
    private readonly FfmpegTool _tool = FfmpegTool.Locate() ?? throw new InvalidOperationException("ffmpeg nicht im PATH");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Path_(string name) => Path.Combine(_dir, name);

    /// <summary>3 Sekunden Master mit ungeraden Maßen, wie sie ein frei gezogener Bereich liefert.</summary>
    private string CreateMaster()
    {
        var master = Path_("master.mkv");
        Run(_tool.FfmpegPath, "-hide_banner", "-y", "-loglevel", "error", "-f", "lavfi", "-i", "color=c=blue:s=321x241:r=30:d=3,noise=alls=20:allf=t",
            "-pix_fmt", "yuv444p", "-c:v", "libx264", "-preset", "ultrafast", "-qp", "0", master);
        return master;
    }

    private static string Run(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var a in args)
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, err.Result);
        return output.Trim();
    }

    private (string Codec, int Width, int Height, double Duration, string PixFmt, int Audio) Probe(string file)
    {
        var video = Run(_tool.FfprobePath, "-v", "error", "-select_streams", "v:0", "-show_entries", "stream=codec_name,width,height,pix_fmt", "-of", "csv=p=0", file).Split(',');
        var duration = Run(_tool.FfprobePath, "-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", file);
        var audio = Run(_tool.FfprobePath, "-v", "error", "-select_streams", "a", "-show_entries", "stream=index", "-of", "csv=p=0", file);
        return (video[0], int.Parse(video[1]), int.Parse(video[2]), double.Parse(duration, CultureInfo.InvariantCulture), video[3], audio.Length == 0 ? 0 : audio.Split('\n').Length);
    }

    [Fact]
    public async Task Gif_export_produces_gif_with_original_size_and_duration()
    {
        var output = Path_("o.gif");

        await Exporter.RunAsync(_tool, new GifOptions(CreateMaster(), output));

        var r = Probe(output);
        Assert.Equal("gif", r.Codec);
        Assert.Equal((321, 241), (r.Width, r.Height));
        Assert.InRange(r.Duration, 2.8, 3.2);
    }

    [Fact]
    public async Task Gif_export_applies_trim_and_scale()
    {
        var output = Path_("o.gif");

        await Exporter.RunAsync(_tool, new GifOptions(CreateMaster(), output) { TrimStart = 1, TrimEnd = 2.5, MaxWidth = 160 });

        var r = Probe(output);
        Assert.Equal(160, r.Width);
        Assert.InRange(r.Duration, 1.3, 1.7);
    }

    [Fact]
    public async Task Mp4_export_rounds_odd_size_down_and_has_no_audio()
    {
        var output = Path_("o.mp4");

        await Exporter.RunAsync(_tool, new Mp4Options(CreateMaster(), output));

        var r = Probe(output);
        Assert.Equal("h264", r.Codec);
        Assert.Equal("yuv420p", r.PixFmt);
        Assert.Equal((320, 240), (r.Width, r.Height));
        Assert.InRange(r.Duration, 2.9, 3.1);
        Assert.Equal(0, r.Audio);
    }

    [Fact]
    public async Task Failed_export_throws_and_leaves_no_file()
    {
        var output = Path_("o.mp4");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Exporter.RunAsync(_tool, new Mp4Options(Path_("fehlt.mkv"), output)));

        Assert.False(File.Exists(output));
    }

    [Fact]
    public async Task Cancelled_export_leaves_no_file()
    {
        var output = Path_("o.gif");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Exporter.RunAsync(_tool, new GifOptions(CreateMaster(), output), ct: cts.Token));

        Assert.False(File.Exists(output));
    }

    [Fact]
    public async Task Small_region_falls_back_to_a_working_encoder()
    {
        // NVENC lehnt 40x30 ab, die Auswahl muss trotzdem einen Encoder liefern, der funktioniert.
        var encoder = await EncoderProbe.FindAsync(_tool, 40, 30);

        Assert.NotEqual(MasterEncoder.Nvenc, encoder);
        if (encoder != MasterEncoder.X264)
            Assert.True(await EncoderProbe.WorksAsync(_tool, encoder, 40, 30));
    }
}
