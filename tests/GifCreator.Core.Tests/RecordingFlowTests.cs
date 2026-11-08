using GifCreator.Core.Capture;
using GifCreator.Core.Export;
using NAudio.Wave;

namespace GifCreator.Core.Tests;

public class RecordingFlowTests
{
    [Theory]
    [InlineData(RecorderState.Idle, RecorderAction.BeginCountdown)]
    [InlineData(RecorderState.Countdown, RecorderAction.CancelCountdown)]
    [InlineData(RecorderState.Recording, RecorderAction.Stop)]
    [InlineData(RecorderState.Paused, RecorderAction.Stop)]
    [InlineData(RecorderState.Starting, RecorderAction.None)]
    [InlineData(RecorderState.Pausing, RecorderAction.None)]
    [InlineData(RecorderState.Resuming, RecorderAction.None)]
    [InlineData(RecorderState.Stopping, RecorderAction.None)]
    public void Start_stop_key_follows_the_state(RecorderState state, RecorderAction expected)
    {
        Assert.Equal(expected, RecordingFlow.OnStartStop(state));
    }

    [Theory]
    [InlineData(RecorderState.Recording, RecorderAction.Pause)]
    [InlineData(RecorderState.Paused, RecorderAction.Resume)]
    [InlineData(RecorderState.Idle, RecorderAction.None)]
    [InlineData(RecorderState.Countdown, RecorderAction.None)]
    [InlineData(RecorderState.Pausing, RecorderAction.None)]
    public void Pause_key_only_works_while_recording(RecorderState state, RecorderAction expected)
    {
        Assert.Equal(expected, RecordingFlow.OnPause(state));
    }

    [Theory]
    [InlineData(HotkeyBinding.Control, 0x41, true)]
    [InlineData(0, 0x78, true)]
    [InlineData(0, 0x41, false)]
    [InlineData(HotkeyBinding.Control, 0x1B, false)]
    [InlineData(HotkeyBinding.Control, 0, false)]
    public void Only_safe_combinations_are_valid(int modifiers, int key, bool valid)
    {
        Assert.Equal(valid, new HotkeyBinding(modifiers, key).IsValid);
    }

    [Fact]
    public void Default_keys_avoid_altgr_and_differ()
    {
        var start = HotkeyBinding.DefaultStartStop;
        var pause = HotkeyBinding.DefaultPause;

        Assert.NotEqual(start, pause);
        Assert.NotEqual(HotkeyBinding.Control | HotkeyBinding.Alt, start.Modifiers & (HotkeyBinding.Control | HotkeyBinding.Alt));
        Assert.True(start.IsValid && pause.IsValid);
    }

    [Fact]
    public void Description_lists_modifiers_in_fixed_order()
    {
        var text = new HotkeyBinding(HotkeyBinding.Shift | HotkeyBinding.Control, 0x78).Describe(_ => "F9");

        Assert.Equal("Strg+Umschalt+F9", text);
    }

    [Fact]
    public void Audio_pieces_follow_the_video_clock_across_a_pause()
    {
        // Ton startet 1 s vor dem ersten Bild. Abschnitt 2 beginnt 10 s nach Abschnitt 1, der 3 s lang ist.
        var pieces = SegmentMerger.AudioPieces(99, [(100, 3), (110, 2)], 1000);

        Assert.Equal([new AudioPiece(1000, 3000), new AudioPiece(11000, 2000)], pieces);
    }

    [Fact]
    public void Audio_piece_lengths_add_up_without_rounding_loss()
    {
        var pieces = SegmentMerger.AudioPieces(0, [(0, 0.3333), (1, 0.3333), (2, 0.3334)], 48000);

        Assert.Equal(48000, pieces.Sum(p => p.Frames));
    }

    [Fact]
    public void Concat_list_uses_forward_slashes_and_escapes_apostrophes()
    {
        var list = ExportCommand.ConcatList([@"C:\a b\it's.mkv"]);

        Assert.Equal("file 'C:/a b/it'\\''s.mkv'\n", list);
    }

    [Fact]
    public void Concat_copies_streams_without_reencoding()
    {
        var args = ExportCommand.Build(new ConcatOptions("l.txt", "m.mkv"));

        Assert.Equal("concat", args[args.IndexOf("-f") + 1]);
        Assert.Equal("copy", args[args.IndexOf("-c") + 1]);
    }

    private static string WriteWave(short[] samples)
    {
        var path = Path.Combine(Path.GetTempPath(), $"cut-{Guid.NewGuid():N}.wav");
        using var writer = new WaveFileWriter(path, new WaveFormat(1000, 16, 1));
        writer.WriteSamples(samples, 0, samples.Length);
        return path;
    }

    private static short[] ReadWave(string path)
    {
        using var reader = new WaveFileReader(path);
        var bytes = new byte[reader.Length];
        var read = reader.Read(bytes, 0, bytes.Length);
        var result = new short[read / 2];
        Buffer.BlockCopy(bytes, 0, result, 0, read);
        return result;
    }

    [Fact]
    public void Cut_keeps_the_pieces_and_fills_missing_audio_with_silence()
    {
        var path = WriteWave([1, 2, 3, 4, 5, 6]);
        try
        {
            var frames = SegmentMerger.CutWave(path, [new AudioPiece(-1, 3), new AudioPiece(4, 4)]);

            Assert.Equal(7, frames);
            Assert.Equal(new short[] { 0, 1, 2, 5, 6, 0, 0 }, ReadWave(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
