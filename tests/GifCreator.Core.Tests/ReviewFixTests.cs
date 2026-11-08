using GifCreator.Core.Audio;
using GifCreator.Core.Capture;
using GifCreator.Core.Export;

namespace GifCreator.Core.Tests;

public class ReviewFixTests
{
    [Theory]
    [InlineData(RecorderState.Idle, CloseAction.Close)]
    [InlineData(RecorderState.Countdown, CloseAction.Close)]
    [InlineData(RecorderState.Recording, CloseAction.Ask)]
    [InlineData(RecorderState.Paused, CloseAction.Ask)]
    [InlineData(RecorderState.Starting, CloseAction.Wait)]
    [InlineData(RecorderState.Pausing, CloseAction.Wait)]
    [InlineData(RecorderState.Resuming, CloseAction.Wait)]
    [InlineData(RecorderState.Stopping, CloseAction.Wait)]
    public void Closing_depends_on_the_recording_state(RecorderState state, CloseAction expected)
    {
        Assert.Equal(expected, RecordingFlow.OnClose(state));
    }

    [Fact]
    public void Clock_keeps_counting_past_an_hour()
    {
        Assert.Equal("59:59", TimeText.Clock(TimeSpan.FromSeconds(3599)));
        Assert.Equal("1:01:30", TimeText.Clock(TimeSpan.FromSeconds(3690)));
        Assert.Equal("00:01,25", TimeText.Precise(TimeSpan.FromSeconds(1.25)));
    }

    [Theory]
    [InlineData(32, 1080, 48, 1620)]
    [InlineData(32, 4000, 32, 4096)]
    public void Proxy_size_keeps_narrow_regions_decodable(int w, int h, int expectedW, int expectedH)
    {
        Assert.Equal((expectedW, expectedH), ExportCommand.ProxySize(w, h));
    }

    [Fact]
    public void Absurd_device_jumps_do_not_write_silence()
    {
        var timeline = new AudioTimeline(48000);
        timeline.Advance(480, 0, 10_000_000, false);

        var gap = timeline.Advance(480, 480 + 48000L * 3600, 20_000_000, false);

        Assert.Equal(0, gap);
        Assert.Equal(960, timeline.Frames);
    }

    [Fact]
    public void Ordinary_gaps_are_still_filled()
    {
        var timeline = new AudioTimeline(48000);
        timeline.Advance(480, 0, 10_000_000, false);

        Assert.Equal(4800, timeline.Advance(480, 480 + 4800, 20_000_000, false));
    }

    [Fact]
    public void Recording_stops_while_a_merge_is_still_possible()
    {
        const long gb = 1024L * 1024 * 1024;

        Assert.True(Housekeeping.MustStopRecording(3 * gb, 3 * gb));
        Assert.False(Housekeeping.MustStopRecording(5 * gb, 3 * gb));
        Assert.True(Housekeeping.MustStopRecording(gb / 2, 0));
    }

    [Fact]
    public void Colour_tags_are_on_master_and_mp4()
    {
        var mp4 = ExportCommand.Build(new Mp4Options("m", "o.mp4"));

        Assert.Equal("smpte170m", mp4[mp4.IndexOf("-colorspace") + 1]);
        Assert.Contains("-color_range", mp4);
    }

    [Fact]
    public void Saving_settings_to_a_read_only_file_reports_false()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.SetAttributes(file, FileAttributes.ReadOnly);

            Assert.False(new AppSettings().Save(file));
        }
        finally
        {
            File.SetAttributes(file, FileAttributes.Normal);
            File.Delete(file);
        }
    }

    [Fact]
    public void Track_file_names_cannot_leave_the_session_folder()
    {
        var dir = Directory.CreateTempSubdirectory("gifcreator-tracks-").FullName;
        try
        {
            var session = new RecordingSession(dir);
            session.SaveAudioTracks([new AudioTrackInfo("mic", @"C:\Windows\win.ini", 0, 48000, 1, null, 0, null)]);

            Assert.Equal("win.ini", session.LoadAudioTracks()[0].FileName);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Undeletable_sessions_are_mentioned_and_locked_ones_are_not()
    {
        Assert.Contains("nicht vollständig", Housekeeping.CleanupNotice(new CleanupResult(0, false, 2)));
        Assert.Null(Housekeeping.CleanupNotice(new CleanupResult(0, false)));
    }
}
