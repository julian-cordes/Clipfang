using System.Diagnostics;
using GifCreator.Core.Capture;
using GifCreator.Core.Export;

namespace GifCreator.Core.Tests;

/// <summary>Läuft mit echtem ffmpeg: Prozesse dürfen die App nicht überleben, Abbrüche keine Dateien zerstören.</summary>
public sealed class ProcessAndExportSafetyTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("gifcreator-safety-").FullName;
    private readonly FfmpegTool _tool = FfmpegTool.Locate() ?? throw new InvalidOperationException("ffmpeg nicht im PATH");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Path_(string name) => Path.Combine(_dir, name);

    private Process StartEndlessFfmpeg(string output)
    {
        var psi = new ProcessStartInfo(_tool.FfmpegPath) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardInput = true };
        foreach (var arg in new[] { "-hide_banner", "-loglevel", "error", "-y", "-f", "lavfi", "-i", "testsrc2=s=1280x720:r=30,realtime", "-pix_fmt", "yuv444p", "-c:v", "libx264", "-preset", "ultrafast", "-qp", "0", output })
            psi.ArgumentList.Add(arg);
        var process = Process.Start(psi)!;
        _ = process.StandardError.ReadToEndAsync();
        return process;
    }

    private string CreateMaster(int seconds = 3, string size = "320x240")
    {
        var master = Path_("master.mkv");
        var psi = new ProcessStartInfo(_tool.FfmpegPath) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "-hide_banner", "-y", "-loglevel", "error", "-f", "lavfi", "-i", $"testsrc2=s={size}:r=30:d={seconds}", "-pix_fmt", "yuv444p", "-c:v", "libx264", "-preset", "ultrafast", "-qp", "0", master })
            psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi)!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        return master;
    }

    private async Task<(RecordingSession Session, RecordedSegment[] Segments)> TwoSegments()
    {
        var session = new RecordingSession(_dir);
        foreach (var index in new[] { 0, 1 })
            File.Move(CreateMaster(2), session.SegmentPath(index));
        await Task.CompletedTask;
        return (session, [new RecordedSegment(session.SegmentPath(0), 100), new RecordedSegment(session.SegmentPath(1), 110)]);
    }

    /// <summary>
    /// Beendet ffmpeg hart beim Schreiben, die Datei hat dann Bilder, aber keine Dauer.
    /// Das Bild ist groß, weil der MKV-Muxer erst nach 5 MB oder 5 s den ersten Block auf die Platte schreibt.
    /// </summary>
    private async Task<string> HardKilledRecording(string path)
    {
        using var process = StartEndlessFfmpeg(path);
        await Task.Delay(3000);
        process.Kill();
        await process.WaitForExitAsync();
        return path;
    }

    [Fact]
    public async Task A_hard_killed_single_segment_becomes_a_readable_master()
    {
        var session = new RecordingSession(_dir);
        var segment = await HardKilledRecording(session.SegmentPath(0));
        await Assert.ThrowsAsync<InvalidOperationException>(() => MediaProbe.ReadAsync(_tool, segment));

        await SegmentMerger.MergeAsync(_tool, session, [new RecordedSegment(segment, 5)], []);

        Assert.True((await MediaProbe.ReadAsync(_tool, session.MasterPath)).Duration > 0.5);
    }

    [Fact]
    public async Task A_hard_killed_segment_is_kept_in_the_merge()
    {
        var session = new RecordingSession(_dir);
        File.Move(CreateMaster(2), session.SegmentPath(0));
        await HardKilledRecording(session.SegmentPath(1));

        await SegmentMerger.MergeAsync(_tool, session, [new RecordedSegment(session.SegmentPath(0), 100), new RecordedSegment(session.SegmentPath(1), 110)], []);

        Assert.True((await MediaProbe.ReadAsync(_tool, session.MasterPath)).Duration > 2.5);
    }

    [Fact]
    public async Task Without_enough_space_every_segment_stays_for_a_retry()
    {
        var (session, segments) = await TwoSegments();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => SegmentMerger.MergeAsync(_tool, session, segments, [], freeBytes: _ => 1));

        Assert.Contains("nicht genug Speicher", error.Message);
        Assert.True(File.Exists(segments[0].Path) && File.Exists(segments[1].Path));
        Assert.False(File.Exists(session.MasterPath));

        await SegmentMerger.MergeAsync(_tool, session, segments, [], freeBytes: _ => long.MaxValue);
        Assert.True(File.Exists(session.MasterPath));
    }

    [Fact]
    public async Task A_locked_segment_does_not_fail_a_finished_merge()
    {
        var (session, segments) = await TwoSegments();

        using (new FileStream(segments[0].Path, FileMode.Open, FileAccess.Read, FileShare.Read))
            await SegmentMerger.MergeAsync(_tool, session, segments, []);

        Assert.True(File.Exists(session.MasterPath));
    }

    [Fact]
    public async Task Stopping_from_a_pause_cuts_the_sound_after_the_last_frame()
    {
        var session = new RecordingSession(_dir);
        File.Move(CreateMaster(2), session.SegmentPath(0));
        using (var writer = new NAudio.Wave.WaveFileWriter(session.MicAudioPath, new NAudio.Wave.WaveFormat(1000, 16, 1)))
            writer.Write(new byte[2 * 10_000], 0, 2 * 10_000);
        var tracks = new[] { new Core.Audio.AudioTrackInfo("mic", "mic.wav", -0.5, 1000, 10_000, null, 0, null) };

        var merged = await SegmentMerger.MergeAsync(_tool, session, [new RecordedSegment(session.SegmentPath(0), 100)], tracks, endedInPause: true);

        // 0,5 s Vorlauf plus 2 s Bild.
        Assert.InRange(merged.Tracks[0].Frames, 2400, 2600);
        Assert.Equal(-0.5, merged.Tracks[0].StartSeconds);
        using var reader = new NAudio.Wave.WaveFileReader(session.MicAudioPath);
        Assert.InRange(reader.Length / reader.WaveFormat.BlockAlign, 2400, 2600);
        Assert.Empty(ClickOverlay.ToMaster([new RawClick(105, 10, 10, false)], merged.Timing, new Capture.PixelRect(0, 0, 100, 100)));
    }

    [Fact]
    public async Task Colours_survive_the_tagged_chain_into_gif_and_mp4()
    {
        var master = Path_("red.mkv");
        var psi = new ProcessStartInfo(_tool.FfmpegPath) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "-hide_banner", "-y", "-loglevel", "error", "-f", "lavfi", "-i", "color=c=#FF0000:s=1280x720:r=30:d=1,format=bgra,format=yuv444p", "-c:v", "libx264", "-preset", "ultrafast", "-qp", "0" }.Concat(Capture.CaptureCommand.ColorTags).Append(master))
            psi.ArgumentList.Add(arg);
        using (var process = Process.Start(psi)!)
        {
            process.WaitForExit();
            Assert.Equal(0, process.ExitCode);
        }

        var gif = Path_("o.gif");
        var mp4 = Path_("o.mp4");
        await Exporter.RunAsync(_tool, new GifOptions(master, gif));
        await Exporter.RunAsync(_tool, new Mp4Options(master, mp4));

        foreach (var file in new[] { gif, mp4 })
        {
            var (r, g, b) = FirstPixel(file);
            Assert.True(r > 235 && g < 25 && b < 25, $"{Path.GetFileName(file)}: {r},{g},{b}");
        }
    }

    private (int R, int G, int B) FirstPixel(string file)
    {
        var raw = Path_(Guid.NewGuid().ToString("N") + ".rgb");
        var psi = new ProcessStartInfo(_tool.FfmpegPath) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "-hide_banner", "-y", "-loglevel", "error", "-i", file, "-frames:v", "1", "-f", "rawvideo", "-pix_fmt", "rgb24", raw })
            psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi)!;
        process.WaitForExit();
        var bytes = File.ReadAllBytes(raw);
        var middle = bytes.Length / 2 / 3 * 3;
        return (bytes[middle], bytes[middle + 1], bytes[middle + 2]);
    }

    [Fact]
    public void Closing_the_job_ends_ffmpeg()
    {
        using var process = StartEndlessFfmpeg(Path_("job.mkv"));
        try
        {
            using (var job = new ChildProcessJob())
                Assert.True(job.Add(process));

            Assert.True(process.WaitForExit(5000), "ffmpeg lief nach dem Schließen des Jobs weiter");
        }
        finally
        {
            if (!process.HasExited)
                process.Kill();
        }
    }

    [Fact]
    public void Ffprobe_must_sit_next_to_ffmpeg()
    {
        var ffmpeg = Path_("ffmpeg.exe");
        File.WriteAllText(ffmpeg, "x");

        Assert.Null(FfmpegTool.FromFfmpeg(ffmpeg));

        File.WriteAllText(Path_("ffprobe.exe"), "x");
        Assert.Equal(Path_("ffprobe.exe"), FfmpegTool.FromFfmpeg(ffmpeg)!.FfprobePath);
    }

    [Fact]
    public void Missing_filters_are_named()
    {
        const string list = " ... showinfo  V->V  Show\n T.. ass  V->V  Subs\n ... palettegen  V->V  x\n ... paletteuse  VV->V  y\n";

        Assert.Equal(["ddagrab"], FfmpegTool.MissingFilters(list));
    }

    [Fact]
    public async Task The_installed_ffmpeg_has_every_filter_the_app_needs()
    {
        Assert.Empty(await _tool.FindMissingFiltersAsync());
    }

    [Fact]
    public async Task Cancel_during_the_palette_pass_keeps_an_existing_target()
    {
        var master = CreateMaster(40, "1280x720");
        var target = Path_("o.gif");
        File.WriteAllText(target, "alt");
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Exporter.RunAsync(_tool, new GifOptions(master, target), ct: cts.Token));

        Assert.Equal("alt", File.ReadAllText(target));
        Assert.Equal(["master.mkv", "o.gif"], Directory.GetFiles(_dir).Select(Path.GetFileName).Order());
    }

    [Fact]
    public async Task Cancel_during_the_second_pass_keeps_an_existing_target()
    {
        var master = CreateMaster(40, "1280x720");
        var target = Path_("o.gif");
        File.WriteAllText(target, "alt");
        using var cts = new CancellationTokenSource();
        var progress = new Progress<TimeSpan>(_ => cts.Cancel());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Exporter.RunAsync(_tool, new GifOptions(master, target), progress, cts.Token));

        Assert.Equal("alt", File.ReadAllText(target));
        Assert.Equal(["master.mkv", "o.gif"], Directory.GetFiles(_dir).Select(Path.GetFileName).Order());
    }

    [Fact]
    public async Task A_successful_export_replaces_the_target_and_leaves_nothing_else()
    {
        var master = CreateMaster();
        var target = Path_("50% schneller.gif");
        File.WriteAllText(target, "alt");
        File.WriteAllText(Path_("gifcreator-clicks.ass"), "meins");
        var marks = new ClickMarks([new MarkedClick(1, 10, 10, false)], 320, 240);

        await Exporter.RunAsync(_tool, new GifOptions(master, target) { Marks = marks });

        Assert.NotEqual("alt", File.ReadAllText(target));
        Assert.Equal("meins", File.ReadAllText(Path_("gifcreator-clicks.ass")));
        Assert.Equal(["50% schneller.gif", "gifcreator-clicks.ass", "master.mkv"], Directory.GetFiles(_dir).Select(Path.GetFileName).Order());
    }
}
