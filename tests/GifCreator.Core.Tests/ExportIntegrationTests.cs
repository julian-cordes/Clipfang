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
    public async Task Probe_reads_the_real_master()
    {
        var info = await MediaProbe.ReadAsync(_tool, CreateMaster());

        Assert.Equal((321, 241), (info.Width, info.Height));
        Assert.InRange(info.Duration, 2.9, 3.1);
    }

    [Fact]
    public async Task Proxy_is_playable_and_as_long_as_the_master()
    {
        var master = CreateMaster();
        var info = await MediaProbe.ReadAsync(_tool, master);
        var (width, height) = ExportCommand.ProxySize(info.Width, info.Height);
        var output = Path_("p.mp4");

        await Exporter.RunAsync(_tool, new ProxyOptions(master, output, width, height));

        var r = Probe(output);
        Assert.Equal("h264", r.Codec);
        Assert.Equal("yuv420p", r.PixFmt);
        Assert.Equal((320, 240), (r.Width, r.Height));
        Assert.InRange(r.Duration, info.Duration - 0.05, info.Duration + 0.05);
    }

    /// <summary>Ähnlichkeit zweier Bilder in dB, höher heißt ähnlicher.</summary>
    private double Psnr(string a, string b)
    {
        var psi = new ProcessStartInfo(_tool.FfmpegPath) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true, CreateNoWindow = true };
        foreach (var arg in new[] { "-hide_banner", "-i", a, "-i", b, "-lavfi", "psnr", "-f", "null", "-" })
            psi.ArgumentList.Add(arg);
        using var p = Process.Start(psi)!;
        p.StandardOutput.ReadToEndAsync();
        var log = p.StandardError.ReadToEnd();
        p.WaitForExit();
        const string marker = "average:";
        var start = log.LastIndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0, log);
        var value = log[(start + marker.Length)..].Split(' ')[0];
        return value == "inf" ? double.PositiveInfinity : double.Parse(value, CultureInfo.InvariantCulture);
    }

    private string FrameAt(string input, double? seconds, string name)
    {
        var output = Path_(name);
        var args = new List<string> { "-hide_banner", "-y", "-loglevel", "error" };
        if (seconds is { } s)
            args.AddRange(["-ss", s.ToString(CultureInfo.InvariantCulture)]);
        args.AddRange(["-i", input, "-frames:v", "1", output]);
        Run(_tool.FfmpegPath, [.. args]);
        return output;
    }

    [Fact]
    public async Task Trim_start_matches_the_proxy_frame_at_the_same_time()
    {
        var master = Path_("moving.mkv");
        Run(_tool.FfmpegPath, "-hide_banner", "-y", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=s=320x240:r=30:d=3",
            "-pix_fmt", "yuv444p", "-c:v", "libx264", "-preset", "ultrafast", "-qp", "0", master);
        var proxy = Path_("p.mp4");
        await Exporter.RunAsync(_tool, new ProxyOptions(master, proxy, 320, 240));
        var trimmed = Path_("t.mp4");
        await Exporter.RunAsync(_tool, new Mp4Options(master, trimmed) { TrimStart = 1, TrimEnd = 2 });

        var first = FrameAt(trimmed, null, "first.png");
        var same = Psnr(first, FrameAt(proxy, 1.0, "same.png"));
        var other = Psnr(first, FrameAt(proxy, 1.5, "other.png"));

        Assert.True(same > other + 3, $"gleich={same} dB, anders={other} dB");
    }

    [Fact]
    public async Task Estimate_lands_near_the_real_size_and_cleans_up()
    {
        var master = CreateMaster();
        var options = new Mp4Options(master, Path_("o.mp4"));
        var temp = Path_("estimate");

        var estimate = await SizeEstimator.EstimateAsync(_tool, options, 3.0, temp);
        await Exporter.RunAsync(_tool, options);

        Assert.InRange(estimate, new FileInfo(options.OutputPath).Length / 2, new FileInfo(options.OutputPath).Length * 2);
        Assert.False(Directory.Exists(temp));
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

    /// <summary>WAV mit Stille und einem 1-kHz-Ton von 0,2 s ab der Sekunde <paramref name="beepAt"/>.</summary>
    private string CreateBeepWav(string name, double seconds, double beepAt)
    {
        var path = Path_(name);
        var expr = FormattableString.Invariant($"if(between(t,{beepAt},{beepAt + 0.2}),0.5*sin(2*PI*1000*t),0)");
        Run(_tool.FfmpegPath, "-hide_banner", "-y", "-loglevel", "error", "-f", "lavfi", "-i",
            FormattableString.Invariant($"aevalsrc='{expr}':s=48000:d={seconds}"), path);
        return path;
    }

    /// <summary>Zeitpunkt, an dem nach der ersten Stille der erste Ton beginnt.</summary>
    private double FirstSoundAt(string file)
    {
        var psi = new ProcessStartInfo(_tool.FfmpegPath) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true, CreateNoWindow = true };
        foreach (var arg in new[] { "-hide_banner", "-i", file, "-af", "silencedetect=noise=-30dB:d=0.05", "-f", "null", "-" })
            psi.ArgumentList.Add(arg);
        using var p = Process.Start(psi)!;
        p.StandardOutput.ReadToEndAsync();
        var log = p.StandardError.ReadToEnd();
        p.WaitForExit();
        const string marker = "silence_end: ";
        var start = log.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0, log);
        return double.Parse(log[(start + marker.Length)..].Split(' ', '|')[0], CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task Beep_lands_at_the_expected_time_after_shift_and_trim()
    {
        // Die WAV beginnt 0,5 s vor dem Bild, der Ton liegt also auf dem Master bei 2,0 - 0,5 = 1,5 s.
        var wav = CreateBeepWav("a.wav", 5, beepAt: 2.0);
        var mix = new AudioMix([new AudioSource(wav, -0.5, 1)], 0, 3.0);
        var output = Path_("o.mp4");

        await Exporter.RunAsync(_tool, new Mp4Options(CreateMaster(), output) { TrimStart = 1, TrimEnd = 3, Audio = mix });

        var r = Probe(output);
        Assert.Equal(1, r.Audio);
        Assert.InRange(r.Duration, 1.95, 2.05);
        Assert.InRange(FirstSoundAt(output), 0.5 - 0.05, 0.5 + 0.05);
    }

    [Fact]
    public async Task Audio_starting_late_is_delayed_and_padded_to_the_video()
    {
        var wav = CreateBeepWav("a.wav", 1, beepAt: 0.2);
        var mix = new AudioMix([new AudioSource(wav, 1.0, 1)], 0, 3.0);
        var output = Path_("o.mp4");

        await Exporter.RunAsync(_tool, new Mp4Options(CreateMaster(), output) { Audio = mix });

        var r = Probe(output);
        Assert.InRange(r.Duration, 2.9, 3.1);
        Assert.InRange(FirstSoundAt(output), 1.2 - 0.05, 1.2 + 0.05);
    }

    [Fact]
    public async Task Proxy_with_sound_stays_as_long_as_the_master()
    {
        var mix = new AudioMix([new AudioSource(CreateBeepWav("a.wav", 2, 0.5), 0.2, 1)], 0, 3.0);
        var output = Path_("p.mp4");

        await Exporter.RunAsync(_tool, new ProxyOptions(CreateMaster(), output, 320, 240) { Audio = mix });

        var r = Probe(output);
        Assert.Equal(1, r.Audio);
        Assert.InRange(r.Duration, 2.95, 3.05);
    }

    [Fact]
    public async Task Two_tracks_mix_into_one_stream_with_estimate()
    {
        var mix = new AudioMix([new AudioSource(CreateBeepWav("a.wav", 3, 0.5), 0, 1), new AudioSource(CreateBeepWav("b.wav", 3, 1.5), 0, 0.5)], 0, 3.0);
        var options = new Mp4Options(CreateMaster(), Path_("o.mp4")) { Audio = mix };

        var estimate = await SizeEstimator.EstimateAsync(_tool, options, 3.0, Path_("estimate"));
        await Exporter.RunAsync(_tool, options);

        Assert.Equal(1, Probe(options.OutputPath).Audio);
        Assert.True(estimate > 0);
    }

    [Fact]
    public async Task Pause_merges_segments_and_cuts_the_pause_out_of_the_sound()
    {
        var session = new RecordingSession(_dir);
        // Zwei Abschnitte von je 2 s mit 5 s Pause dazwischen. Der Ton läuft durch und startet 1 s vor dem ersten Bild.
        foreach (var index in new[] { 0, 1 })
        {
            Run(_tool.FfmpegPath, "-hide_banner", "-y", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=s=320x240:r=30:d=2",
                "-pix_fmt", "yuv444p", "-c:v", "libx264", "-preset", "ultrafast", "-qp", "0", session.SegmentPath(index));
        }
        // Der Ton liegt 1 s nach dem Beginn von Abschnitt 2, also bei 2 + 1 = 3 s auf dem Master.
        const double videoZero = 100;
        var beepAt = 1 + 2 + 5 + 1.0;
        var wav = CreateBeepWav("system.wav", 12, beepAt);
        var tracks = new[] { new Core.Audio.AudioTrackInfo("system", "system.wav", -1, 48000, 12 * 48000, null, 0, null) };
        var segments = new[] { new RecordedSegment(session.SegmentPath(0), videoZero), new RecordedSegment(session.SegmentPath(1), videoZero + 7) };

        var merged = await SegmentMerger.MergeAsync(_tool, session, segments, tracks);

        Assert.Equal(0, merged.Tracks[0].StartSeconds);
        var master = await MediaProbe.ReadAsync(_tool, session.MasterPath);
        Assert.InRange(master.Duration, 3.9, 4.1);
        Assert.False(File.Exists(session.SegmentPath(0)));
        var output = Path_("o.mp4");
        await Exporter.RunAsync(_tool, new Mp4Options(session.MasterPath, output) { Audio = new AudioMix([new AudioSource(wav, 0, 1)], 0, master.Duration) });
        Assert.InRange(FirstSoundAt(output), 3.0 - 0.05, 3.0 + 0.05);
    }

    [Fact]
    public async Task Single_segment_is_only_renamed_and_keeps_its_audio_position()
    {
        var session = new RecordingSession(_dir);
        File.Copy(CreateMaster(), session.SegmentPath(0));
        var tracks = new[] { new Core.Audio.AudioTrackInfo("system", "system.wav", -0.3, 48000, 1000, null, 0, null) };

        var merged = await SegmentMerger.MergeAsync(_tool, session, [new RecordedSegment(session.SegmentPath(0), 5)], tracks);

        Assert.Equal(-0.3, merged.Tracks[0].StartSeconds);
        Assert.True(File.Exists(session.MasterPath));
    }

    /// <summary>Mittlere Helligkeit eines Bildausschnitts im ersten Bild ab einer Sekunde.</summary>
    private double Brightness(string file, double at, string crop)
    {
        var png = FrameAt(file, at, Guid.NewGuid().ToString("N") + ".png");
        var psi = new ProcessStartInfo(_tool.FfprobePath) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        psi.WorkingDirectory = _dir;
        foreach (var arg in new[] { "-v", "error", "-f", "lavfi", "-i", $"movie={Path.GetFileName(png)},crop={crop},signalstats", "-show_entries", "frame_tags=lavfi.signalstats.YAVG", "-of", "csv=p=0" })
            psi.ArgumentList.Add(arg);
        using var p = Process.Start(psi)!;
        p.StandardError.ReadToEndAsync();
        var line = p.StandardOutput.ReadToEnd().Trim();
        p.WaitForExit();
        return double.Parse(line.Split(',')[0], CultureInfo.InvariantCulture);
    }

    private string BlackMaster()
    {
        var master = Path_("black.mkv");
        Run(_tool.FfmpegPath, "-hide_banner", "-y", "-loglevel", "error", "-f", "lavfi", "-i", "color=c=black:s=320x240:r=30:d=3",
            "-pix_fmt", "yuv444p", "-c:v", "libx264", "-preset", "ultrafast", "-qp", "0", master);
        return master;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Click_ring_is_burned_in_at_the_right_time_and_place(bool gif)
    {
        var marks = new ClickMarks([new MarkedClick(2.0, 160, 120, false)], 320, 240);
        var output = Path_(gif ? "o.gif" : "o.mp4");
        ExportOptions options = gif
            ? new GifOptions(BlackMaster(), output) { TrimStart = 1, TrimEnd = 3, Marks = marks }
            : new Mp4Options(BlackMaster(), output) { TrimStart = 1, TrimEnd = 3, Marks = marks };

        await Exporter.RunAsync(_tool, options);

        // Der Klick liegt bei 2,0 s im Master, nach dem Schnitt ab 1,0 s also bei 1,0 s. Bei 1,3 s ist der Ring etwa 21 Pixel weit.
        const double late = 1.3;
        var sides = new[] { "8:8:135:116", "8:8:177:116", "8:8:156:95", "8:8:156:137" }.Select(c => Brightness(output, late, c)).ToList();
        Assert.True(sides.Min() > 15, $"Ring nicht ringsum um die Klickstelle: {string.Join(", ", sides)}");
        Assert.True(sides.Min() * 2 > sides.Max(), $"Ring sitzt schief: {string.Join(", ", sides)}");
        Assert.True(Brightness(output, late, "8:8:156:116") < 5, "Der Ring muss innen hohl sein");
        Assert.True(Brightness(output, late, "40:40:10:10") < 2, "Ring an falscher Stelle");
        Assert.True(Brightness(output, 0.5, "60:60:130:90") < 2, "Ring zu früh");
        Assert.False(File.Exists(ExportCommand.MarksPath(options)));
    }

    [Fact]
    public async Task Successful_gif_export_removes_the_palette()
    {
        var options = new GifOptions(CreateMaster(), Path_("o.gif"));

        await Exporter.RunAsync(_tool, options);

        Assert.True(File.Exists(options.OutputPath));
        Assert.False(File.Exists(ExportCommand.TempFile(options)));
    }

    [Fact]
    public async Task Cancel_during_the_second_gif_pass_removes_palette_and_output()
    {
        var master = Path_("long.mkv");
        Run(_tool.FfmpegPath, "-hide_banner", "-y", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=s=1280x720:r=30:d=40",
            "-pix_fmt", "yuv444p", "-c:v", "libx264", "-preset", "ultrafast", "-qp", "0", master);
        var options = new GifOptions(master, Path_("o.gif"));
        using var cts = new CancellationTokenSource();
        // Nur der letzte Durchgang meldet Fortschritt, die Palette liegt dann also schon auf der Platte.
        var progress = new Progress<TimeSpan>(_ => cts.Cancel());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Exporter.RunAsync(_tool, options, progress, cts.Token));

        Assert.False(File.Exists(options.OutputPath));
        Assert.False(File.Exists(ExportCommand.TempFile(options)));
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
