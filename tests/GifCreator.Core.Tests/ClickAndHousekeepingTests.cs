using GifCreator.Core.Capture;
using GifCreator.Core.Export;

namespace GifCreator.Core.Tests;

public class ClickAndHousekeepingTests
{
    private static readonly PixelRect Region = new(2200, 200, 320, 240);

    [Fact]
    public void Click_is_mapped_to_region_and_master_time()
    {
        var mapped = ClickOverlay.ToMaster([new RawClick(102.5, 2300, 250, false)], [(100, 3)], Region);

        Assert.Equal([new MarkedClick(2.5, 100, 50, false)], mapped);
    }

    [Fact]
    public void Clicks_outside_the_region_are_dropped()
    {
        var clicks = new[] { new RawClick(101, 100, 100, false), new RawClick(101, 2520, 300, false), new RawClick(101, 2300, 440, false) };

        Assert.Empty(ClickOverlay.ToMaster(clicks, [(100, 3)], Region));
    }

    [Fact]
    public void Click_in_a_pause_is_dropped_and_later_clicks_follow_the_merged_timeline()
    {
        var clicks = new[] { new RawClick(104, 2300, 250, false), new RawClick(111, 2300, 250, true) };

        var mapped = ClickOverlay.ToMaster(clicks, [(100, 3), (110, 2)], Region);

        Assert.Equal([new MarkedClick(4, 100, 50, true)], mapped);
    }

    [Fact]
    public void Click_before_the_first_frame_is_dropped()
    {
        Assert.Empty(ClickOverlay.ToMaster([new RawClick(99, 2300, 250, false)], [(100, double.PositiveInfinity)], Region));
    }

    [Fact]
    public void Ass_uses_master_size_and_counts_from_the_trim_start()
    {
        var ass = ClickOverlay.BuildAss(new ClickMarks([new MarkedClick(2.5, 10, 20, false)], 320, 240), 1);

        Assert.Contains("PlayResX: 320", ass);
        Assert.Contains("PlayResY: 240", ass);
        Assert.Contains("Dialogue: 0,0:00:01.50,0:00:01.95,Click", ass);
        Assert.Contains("\\pos(10,20)", ass);
    }

    [Fact]
    public void Clicks_before_the_trim_are_left_out_and_running_rings_start_at_zero()
    {
        var marks = new ClickMarks([new MarkedClick(0.1, 1, 1, false), new MarkedClick(0.9, 2, 2, false)], 320, 240);

        var ass = ClickOverlay.BuildAss(marks, 1);

        Assert.DoesNotContain("\\pos(1,1)", ass);
        Assert.Contains("Dialogue: 0,0:00:00.00,0:00:00.35,Click", ass);
    }

    [Fact]
    public void Left_and_right_clicks_differ_in_colour()
    {
        var left = ClickOverlay.BuildAss(new ClickMarks([new MarkedClick(1, 1, 1, false)], 320, 240), 0);
        var right = ClickOverlay.BuildAss(new ClickMarks([new MarkedClick(1, 1, 1, true)], 320, 240), 0);

        Assert.NotEqual(left, right);
    }

    [Fact]
    public void Marks_come_before_scaling_so_coordinates_stay_in_master_pixels()
    {
        var marks = new ClickMarks([new MarkedClick(1, 1, 1, false)], 320, 240);
        var args = ExportCommand.Build(new Mp4Options("m", "o.mp4") { Marks = marks, MaxWidth = 160 });
        var filter = args[args.IndexOf("-vf") + 1];

        Assert.StartsWith("ass=gifcreator-clicks.ass,fps=", filter);
    }

    [Fact]
    public void Gif_applies_marks_in_both_passes()
    {
        var marks = new ClickMarks([new MarkedClick(1, 1, 1, false)], 320, 240);
        var steps = ExportCommand.Steps(new GifOptions("m", "o.gif") { Marks = marks });

        Assert.Contains("ass=", steps[0][steps[0].IndexOf("-vf") + 1]);
        Assert.Contains("ass=", steps[1][steps[1].IndexOf("-filter_complex") + 1]);
    }

    [Fact]
    public void Export_without_clicks_uses_no_subtitles()
    {
        var options = new Mp4Options("m", "o.mp4") { Marks = new ClickMarks([], 320, 240) };

        Assert.Null(ExportCommand.MarksPath(options));
        Assert.DoesNotContain("ass=", ExportCommand.Build(options)[ExportCommand.Build(options).IndexOf("-vf") + 1]);
    }

    [Theory]
    [InlineData(10L * 1024 * 1024 * 1024, DiskState.Ok)]
    [InlineData(3L * 1024 * 1024 * 1024, DiskState.Low)]
    [InlineData(100L * 1024 * 1024, DiskState.Critical)]
    public void Free_space_is_classified(long free, DiskState expected)
    {
        Assert.Equal(expected, Housekeeping.Classify(free));
    }

    [Fact]
    public void Only_old_folders_with_the_app_name_pattern_expire()
    {
        var now = new DateTime(2026, 11, 20, 12, 0, 0);
        string[] names = ["20261101-120000-abc123", "20261119-120000-abc123", "Urlaub", "2026-backup-old", "20261101-120000-toolongname"];

        Assert.Equal(["20261101-120000-abc123"], Housekeeping.ExpiredSessions(names, now));
    }

    [Fact]
    public void Expired_sessions_are_deleted_and_foreign_folders_stay()
    {
        var root = Directory.CreateTempSubdirectory("gifcreator-clean-").FullName;
        try
        {
            var old = Directory.CreateDirectory(Path.Combine(root, "20260101-120000-abc123")).FullName;
            File.WriteAllText(Path.Combine(old, "master.mkv"), "x");
            var foreign = Directory.CreateDirectory(Path.Combine(root, "wichtig")).FullName;

            Housekeeping.DeleteExpiredSessions(root, new DateTime(2026, 11, 20));

            Assert.False(Directory.Exists(old));
            Assert.True(Directory.Exists(foreign));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Clicks_survive_a_round_trip_through_the_session_file()
    {
        var dir = Directory.CreateTempSubdirectory("gifcreator-clicks-").FullName;
        try
        {
            var session = new RecordingSession(dir);
            MarkedClick[] clicks = [new(1.5, 10, 20, true)];

            session.SaveClicks(clicks);

            Assert.Equal(clicks, session.LoadClicks());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
