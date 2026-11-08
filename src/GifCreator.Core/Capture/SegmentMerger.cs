using GifCreator.Core.Audio;
using GifCreator.Core.Export;
using NAudio.Wave;

namespace GifCreator.Core.Capture;

/// <summary>Ein aufgenommener Abschnitt. VideoZeroSeconds ist sein erstes Bild auf der Systemuhr.</summary>
public sealed record RecordedSegment(string Path, double VideoZeroSeconds);

/// <summary>Ein Stück der durchlaufenden Tondatei. Start kann außerhalb der Datei liegen, dort entsteht Stille.</summary>
public readonly record struct AudioPiece(long StartFrame, long Frames);

/// <summary>Ergebnis des Zusammenfügens. Timing ordnet die Systemzeit den Abschnitten des Masters zu.</summary>
public sealed record MergedRecording(IReadOnlyList<AudioTrackInfo> Tracks, IReadOnlyList<(double VideoZero, double Duration)> Timing);

/// <summary>Fügt die Abschnitte einer pausierten Aufnahme zum Master zusammen und schneidet den Ton passend.</summary>
public static class SegmentMerger
{
    /// <summary>
    /// Stücke des Tons je Abschnitt. Die Länge kommt aus den aufsummierten Dauern,
    /// damit sich Rundungsfehler über viele Pausen nicht addieren.
    /// </summary>
    public static IReadOnlyList<AudioPiece> AudioPieces(double audioZero, IReadOnlyList<(double VideoZero, double Duration)> segments, int sampleRate)
    {
        var pieces = new List<AudioPiece>(segments.Count);
        var sum = 0.0;
        var written = 0L;
        foreach (var (videoZero, duration) in segments)
        {
            sum += duration;
            var end = (long)Math.Round(sum * sampleRate);
            pieces.Add(new AudioPiece((long)Math.Round((videoZero - audioZero) * sampleRate), end - written));
            written = end;
        }
        return pieces;
    }

    /// <summary>
    /// Erzeugt master.mkv und gibt die Tonspuren passend dazu zurück. Ohne Pause wird nur umbenannt,
    /// mit Pause liegt der Ton danach genau auf der Zeitachse des Masters.
    /// </summary>
    public static async Task<MergedRecording> MergeAsync(
        FfmpegTool tool, RecordingSession session, IReadOnlyList<RecordedSegment> segments, IReadOnlyList<AudioTrackInfo> tracks, CancellationToken ct = default)
    {
        if (segments.Count == 1)
        {
            File.Move(segments[0].Path, session.MasterPath, overwrite: true);
            return new MergedRecording(tracks, [(segments[0].VideoZeroSeconds, double.PositiveInfinity)]);
        }

        var usable = new List<(RecordedSegment Segment, double Duration)>();
        foreach (var segment in segments)
        {
            try
            {
                usable.Add((segment, (await MediaProbe.ReadAsync(tool, segment.Path, ct)).Duration));
            }
            catch (InvalidOperationException)
            {
                // Ein leerer oder abgebrochener Abschnitt fällt weg, der Rest bleibt erhalten.
            }
        }
        if (usable.Count == 0)
            throw new InvalidOperationException("Keiner der aufgenommenen Abschnitte ist lesbar.");

        var list = session.SegmentListPath;
        await File.WriteAllTextAsync(list, ExportCommand.ConcatList(usable.Select(u => u.Segment.Path)), ct);
        await Exporter.RunAsync(tool, new ConcatOptions(list, session.MasterPath), ct: ct);

        var timing = usable.Select(u => (u.Segment.VideoZeroSeconds, u.Duration)).ToList();
        var firstZero = segments[0].VideoZeroSeconds;
        var result = new List<AudioTrackInfo>(tracks.Count);
        foreach (var track in tracks)
        {
            if (track.Frames == 0)
            {
                result.Add(track);
                continue;
            }
            var pieces = AudioPieces(firstZero + track.StartSeconds, timing, track.SampleRate);
            var frames = await Task.Run(() => CutWave(Path.Combine(session.Directory, track.FileName), pieces), ct);
            result.Add(track with { StartSeconds = 0, Frames = frames });
        }

        File.Delete(list);
        foreach (var segment in segments)
            File.Delete(segment.Path);
        return new MergedRecording(result, timing);
    }

    /// <summary>Ersetzt die WAV-Datei durch die aneinandergehängten Stücke und gibt die neue Länge in Frames zurück.</summary>
    public static long CutWave(string path, IReadOnlyList<AudioPiece> pieces)
    {
        var temp = path + ".cut";
        long written = 0;
        using (var reader = new WaveFileReader(path))
        using (var writer = new WaveFileWriter(temp, reader.WaveFormat))
        {
            var align = reader.WaveFormat.BlockAlign;
            var available = reader.Length / align;
            var buffer = new byte[align * 4096];

            foreach (var piece in pieces)
            {
                var leading = Math.Min(piece.Frames, Math.Max(0, -piece.StartFrame));
                var readFrom = Math.Max(0, piece.StartFrame);
                var readable = Math.Clamp(available - readFrom, 0, piece.Frames - leading);

                WriteSilence(writer, buffer, leading * align);
                reader.Position = readFrom * align;
                CopyBytes(reader, writer, buffer, readable * align);
                WriteSilence(writer, buffer, (piece.Frames - leading - readable) * align);
                written += piece.Frames;
            }
        }
        File.Move(temp, path, overwrite: true);
        return written;
    }

    private static void CopyBytes(WaveFileReader reader, WaveFileWriter writer, byte[] buffer, long bytes)
    {
        while (bytes > 0)
        {
            var read = reader.Read(buffer, 0, (int)Math.Min(bytes, buffer.Length));
            if (read <= 0)
                return;
            writer.Write(buffer, 0, read);
            bytes -= read;
        }
    }

    private static void WriteSilence(WaveFileWriter writer, byte[] buffer, long bytes)
    {
        Array.Clear(buffer);
        while (bytes > 0)
        {
            var count = (int)Math.Min(bytes, buffer.Length);
            writer.Write(buffer, 0, count);
            bytes -= count;
        }
    }
}
