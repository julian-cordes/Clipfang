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
    private const long MergeMarginBytes = 100L * 1024 * 1024;
    private const double MergeToleranceSeconds = 0.5;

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
    /// mit Pause liegt der Ton danach genau auf der Zeitachse des Masters. Scheitert das Zusammenfügen,
    /// kommt eine Ausnahme und alle Abschnitte bleiben unverändert, der Aufruf lässt sich also wiederholen.
    /// </summary>
    /// <param name="endedInPause">Die Aufnahme wurde aus der Pause gestoppt, der Ton danach muss weg.</param>
    /// <param name="freeBytes">Ermittelt den freien Platz eines Ordners. Ohne Angabe gilt das echte Laufwerk.</param>
    public static async Task<MergedRecording> MergeAsync(
        FfmpegTool tool, RecordingSession session, IReadOnlyList<RecordedSegment> segments, IReadOnlyList<AudioTrackInfo> tracks,
        bool endedInPause = false, Func<string, long?>? freeBytes = null, CancellationToken ct = default)
    {
        if (segments.Count == 1)
        {
            var duration = await ReadableDurationAsync(tool, segments[0].Path, ct);
            File.Move(segments[0].Path, session.MasterPath, overwrite: true);
            if (!endedInPause || duration is not { } length)
                return new MergedRecording(tracks, [(segments[0].VideoZeroSeconds, double.PositiveInfinity)]);

            var trimmed = new List<AudioTrackInfo>(tracks.Count);
            foreach (var track in tracks)
                trimmed.Add(await TrimTailAsync(session, track, length, ct));
            return new MergedRecording(trimmed, [(segments[0].VideoZeroSeconds, length)]);
        }

        var usable = new List<(RecordedSegment Segment, double Duration)>();
        foreach (var segment in segments)
        {
            // Ein leerer oder unrettbarer Abschnitt fällt weg, der Rest bleibt erhalten.
            if (await ReadableDurationAsync(tool, segment.Path, ct) is { } duration)
                usable.Add((segment, duration));
        }
        if (usable.Count == 0)
            throw new InvalidOperationException("Keiner der aufgenommenen Abschnitte ist lesbar.");

        var needed = MergeBytesNeeded(usable.Select(u => u.Segment.Path).Concat(tracks.Select(t => Path.Combine(session.Directory, t.FileName))));
        if ((freeBytes ?? Housekeeping.FreeBytes)(session.Directory) is { } free && free < needed)
            throw new InvalidOperationException($"Zum Zusammenfügen ist nicht genug Speicher frei (gebraucht: {needed / 1024.0 / 1024.0 / 1024.0:0.0} GB).");

        var list = session.SegmentListPath;
        await File.WriteAllTextAsync(list, ExportCommand.ConcatList(usable.Select(u => u.Segment.Path)), ct);
        await Exporter.RunAsync(tool, new ConcatOptions(list, session.MasterPath), ct: ct);

        // Die Abschnitte werden gleich gelöscht, ein abgeschnittenes Master darf das nicht auslösen.
        var expected = usable.Sum(u => u.Duration);
        if ((await MediaProbe.ReadAsync(tool, session.MasterPath, ct)).Duration < expected - usable.Count * MergeToleranceSeconds)
        {
            TryDelete(session.MasterPath);
            throw new InvalidOperationException("Das Zusammenfügen hat eine unvollständige Datei ergeben.");
        }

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
            try
            {
                var frames = await Task.Run(() => CutWave(Path.Combine(session.Directory, track.FileName), pieces), ct);
                result.Add(track with { StartSeconds = 0, Frames = frames });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Das Bild ist gesichert. Ungeschnittener Ton läge falsch, die Spur entfällt deshalb.
                result.Add(track with { Frames = 0, Error = $"Die Tonspur ließ sich nicht schneiden: {e.Message}" });
            }
        }

        TryDelete(list);
        foreach (var (segment, _) in usable)
            TryDelete(segment.Path);
        return new MergedRecording(result, timing);
    }

    /// <summary>Platz, den das Zusammenfügen dieser Dateien braucht: Alle Abschnitte existieren währenddessen doppelt.</summary>
    public static long MergeBytesNeeded(IEnumerable<string> files) =>
        MergeMarginBytes + files.Select(file => new FileInfo(file)).Where(info => info.Exists).Sum(info => info.Length);

    /// <summary>Dauer eines Abschnitts. Einer hart beendeten Datei fehlt sie, dann wird sie ohne Neukodierung neu geschrieben.</summary>
    private static async Task<double?> ReadableDurationAsync(FfmpegTool tool, string path, CancellationToken ct)
    {
        try
        {
            return (await MediaProbe.ReadAsync(tool, path, ct)).Duration;
        }
        catch (InvalidOperationException)
        {
        }

        var repaired = path + ".fixed.mkv";
        try
        {
            await Exporter.RunAsync(tool, new RemuxOptions(path, repaired), ct: ct);
            File.Move(repaired, path, overwrite: true);
            return (await MediaProbe.ReadAsync(tool, path, ct)).Duration;
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            TryDelete(repaired);
            return null;
        }
    }

    /// <summary>Kürzt den Ton auf das Ende des Bildes. StartSeconds bleibt, weil nur hinten etwas wegfällt.</summary>
    private static async Task<AudioTrackInfo> TrimTailAsync(RecordingSession session, AudioTrackInfo track, double videoSeconds, CancellationToken ct)
    {
        var keep = (long)Math.Round((videoSeconds - track.StartSeconds) * track.SampleRate);
        if (track.Frames == 0 || keep >= track.Frames)
            return track;
        try
        {
            var frames = await Task.Run(() => CutWave(Path.Combine(session.Directory, track.FileName), [new AudioPiece(0, Math.Max(0, keep))]), ct);
            return track with { Frames = frames };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Der Export schneidet ohnehin auf die Länge des Bildes, nur die Datei bleibt länger.
            return track;
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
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
