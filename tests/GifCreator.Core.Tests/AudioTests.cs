using GifCreator.Core.Audio;
using GifCreator.Core.Export;

namespace GifCreator.Core.Tests;

public class AudioTests
{
    private static string After(List<string> args, string key) => args[args.IndexOf(key) + 1];

    private static string Graph(Mp4Options o) => After(ExportCommand.Build(o), "-filter_complex");

    private static AudioMix Mix(double start, double offset = 0, double volume = 1) =>
        new([new AudioSource("s.wav", start, volume)], offset, 10);

    [Fact]
    public void Zero_is_taken_from_the_first_packet_stamp()
    {
        var timeline = new AudioTimeline(48000);

        timeline.Advance(480, 96000, 50_000_000, false);

        Assert.Equal(5.0, timeline.ZeroSeconds!.Value, 6);
    }

    [Fact]
    public void Device_position_jump_becomes_silence()
    {
        var timeline = new AudioTimeline(48000);
        timeline.Advance(480, 1000, 10_000_000, false);

        var gap = timeline.Advance(480, 1000 + 480 + 240, 10_150_000, false);

        Assert.Equal(240, gap);
        Assert.Equal(240, timeline.GapFrames);
        Assert.Equal(480 + 240 + 480, timeline.Frames);
    }

    [Fact]
    public void Continuous_packets_add_no_silence()
    {
        var timeline = new AudioTimeline(48000);
        timeline.Advance(480, 0, 10_000_000, false);

        Assert.Equal(0, timeline.Advance(480, 480, 10_100_000, false));
    }

    [Fact]
    public void Bad_timestamp_is_skipped_but_counted_as_audio()
    {
        var timeline = new AudioTimeline(48000);

        timeline.Advance(480, 0, 12345, true);
        Assert.Null(timeline.ZeroSeconds);

        timeline.Advance(480, 480, 10_000_000, false);
        Assert.Equal(1.0 - 480.0 / 48000, timeline.ZeroSeconds!.Value, 6);
    }

    [Fact]
    public void Measured_rate_compares_device_clock_with_system_clock()
    {
        var timeline = new AudioTimeline(48000);
        timeline.Advance(480, 0, 10_000_000, false);
        // 10 s Systemzeit, das Gerät hat aber nur 479 990 statt 480 000 Frames geliefert.
        timeline.Advance(480, 479_990, 110_000_000, false);

        Assert.Equal(47_999.0, timeline.MeasuredRate!.Value, 1);
    }

    [Fact]
    public void Audio_that_started_before_the_video_is_cut_at_the_front()
    {
        var graph = Graph(new Mp4Options("m", "o.mp4") { Audio = Mix(-0.5) });

        Assert.Contains("atrim=start=0.5:end=10.5,asetpts=PTS-STARTPTS", graph);
        Assert.DoesNotContain("adelay", graph);
    }

    [Fact]
    public void Audio_that_started_after_the_video_is_delayed()
    {
        var graph = Graph(new Mp4Options("m", "o.mp4") { Audio = Mix(0.25) });

        Assert.Contains("atrim=end=9.75,asetpts=PTS-STARTPTS,adelay=250:all=1", graph);
    }

    [Fact]
    public void Trim_moves_the_audio_window_with_the_video()
    {
        var graph = Graph(new Mp4Options("m", "o.mp4") { TrimStart = 2, TrimEnd = 5, Audio = Mix(-0.5) });

        Assert.Contains("atrim=start=2.5:end=5.5", graph);
        Assert.Contains("apad=whole_dur=3,atrim=end=3[a]", graph);
    }

    [Fact]
    public void Positive_offset_makes_the_sound_later()
    {
        var graph = Graph(new Mp4Options("m", "o.mp4") { TrimStart = 2, TrimEnd = 5, Audio = Mix(-0.5, offset: 0.1) });

        Assert.Contains("atrim=start=2.4:end=5.4", graph);
    }

    [Fact]
    public void Two_sources_are_mixed_without_lowering_their_level()
    {
        var mix = new AudioMix([new AudioSource("s.wav", 0, 1), new AudioSource("m.wav", 0, 0.5)], 0, 10);
        var args = ExportCommand.Build(new Mp4Options("master", "o.mp4") { Audio = mix });
        var graph = After(args, "-filter_complex");

        Assert.Contains("[a0][a1]amix=inputs=2:duration=longest:normalize=0,", graph);
        Assert.Contains("volume=0.5[a1]", graph);
        Assert.Equal(3, args.Count(a => a == "-i"));
    }

    [Fact]
    public void Audio_export_uses_aac_and_maps_both_streams()
    {
        var args = ExportCommand.Build(new Mp4Options("m", "o.mp4") { Audio = Mix(0) });

        Assert.Equal("aac", After(args, "-c:a"));
        Assert.DoesNotContain("-an", args);
        Assert.DoesNotContain("-vf", args);
        Assert.Contains("[a]", args);
    }

    [Fact]
    public void Mp4_without_sources_stays_silent()
    {
        var args = ExportCommand.Build(new Mp4Options("m", "o.mp4") { Audio = new AudioMix([], 0, 10) });

        Assert.Contains("-an", args);
        Assert.Contains("-vf", args);
    }

    [Fact]
    public void Proxy_with_tracks_carries_the_mixed_sound()
    {
        var args = ExportCommand.Build(new ProxyOptions("m", "p.mp4", 320, 240) { Audio = Mix(-0.5) });

        Assert.Contains("scale=320:240", After(args, "-filter_complex"));
        Assert.Contains("atrim=start=0.5:end=10.5", After(args, "-filter_complex"));
        Assert.Equal("aac", After(args, "-c:a"));
        Assert.DoesNotContain("-an", args);
    }

    [Fact]
    public void Tracks_survive_a_round_trip_through_the_session_file()
    {
        var dir = Directory.CreateTempSubdirectory("gifcreator-session-").FullName;
        try
        {
            var session = new RecordingSession(dir);
            AudioTrackInfo[] tracks = [new("system", "system.wav", -0.5, 48000, 96000, 47999.5, 12, null)];

            session.SaveAudioTracks(tracks);

            Assert.Equal(tracks, session.LoadAudioTracks());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Lost_device_gets_a_readable_message_with_the_end_time()
    {
        var text = AudioFailure.Describe("mic", AudioFailure.DeviceInvalidated, "COM error", 75);

        Assert.Equal("Mikrofon: Das Audiogerät wurde getrennt, der Ton endet bei 01:15.", text);
    }

    [Fact]
    public void Other_audio_errors_keep_their_message()
    {
        Assert.Equal("Systemton: kaputt", AudioFailure.Describe("system", 1, "kaputt", 0));
    }

    [Fact]
    public void Settings_from_before_the_measured_default_get_the_new_shift()
    {
        var file = Path.GetTempFileName();
        try
        {
            // Ältere Dateien enthalten den Regler unter dem alten Namen mit 0, das wäre sonst die neue Vorgabe.
            File.WriteAllText(file, """{"AudioOffsetMs":0}""");

            Assert.Equal(-70, AppSettings.Load(file).AudioShiftMs);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void Missing_session_file_means_no_tracks()
    {
        Assert.Empty(new RecordingSession(Path.Combine(Path.GetTempPath(), "gibt-es-nicht-" + Guid.NewGuid())).LoadAudioTracks());
    }
}
