using System.Globalization;
using System.Text;

namespace GifCreator.Core.Export;

/// <summary>Gemeinsame Export-Angaben. Trim-Zeiten sind Sekunden im Master, MaxWidth null lässt die Größe unverändert.</summary>
public abstract record ExportOptions(string InputPath, string OutputPath)
{
    public double? TrimStart { get; init; }
    public double? TrimEnd { get; init; }
    public int? MaxWidth { get; init; }
    public ClickMarks? Marks { get; init; }

    /// <summary>Name der Untertiteldatei neben der Ausgabe. Der Exporter vergibt für jeden Lauf einen eigenen.</summary>
    public string MarksFileName { get; init; } = "gifcreator-clicks.ass";

    /// <summary>Länge des Ergebnisses. Fortschritt zählt ab dem Schnittanfang, nicht ab dem Anfang des Masters.</summary>
    public double OutputDuration(double masterDuration) => (TrimEnd ?? masterDuration) - (TrimStart ?? 0);
}

/// <summary>Abspielbare Kopie für die Vorschau, ohne Schnitt: Ihre Zeitachse entspricht genau der des Masters.</summary>
public sealed record ProxyOptions(string InputPath, string OutputPath, int Width, int Height) : ExportOptions(InputPath, OutputPath)
{
    public AudioMix? Audio { get; init; }
}

/// <summary>Hängt die Abschnitte einer Aufnahme ohne Neukodierung aneinander. InputPath ist die Liste für ffmpeg.</summary>
public sealed record ConcatOptions(string ListPath, string OutputPath) : ExportOptions(ListPath, OutputPath);

/// <summary>Schreibt eine Aufnahme ohne Neukodierung neu, damit eine hart beendete Datei wieder eine Dauer bekommt.</summary>
public sealed record RemuxOptions(string InputPath, string OutputPath) : ExportOptions(InputPath, OutputPath);

public sealed record GifOptions(string InputPath, string OutputPath) : ExportOptions(InputPath, OutputPath)
{
    public int Fps { get; init; } = 15;
    public int MaxColors { get; init; } = 256;
    public string Dither { get; init; } = "sierra2_4a";
    public bool Loop { get; init; } = true;
}

public sealed record Mp4Options(string InputPath, string OutputPath) : ExportOptions(InputPath, OutputPath)
{
    public int Fps { get; init; } = 30;
    public int Crf { get; init; } = 20;
    public AudioMix? Audio { get; init; }
}

/// <summary>Eine Tonspur im Export. StartSeconds ist die Lage ihres ersten Samples auf der Zeitachse des Masters.</summary>
public sealed record AudioSource(string Path, double StartSeconds, double Volume);

/// <summary>Tonspuren eines Exports. OffsetSeconds positiv verschiebt den Ton nach hinten.</summary>
public sealed record AudioMix(IReadOnlyList<AudioSource> Sources, double OffsetSeconds, double MasterDuration);

public static class ExportCommand
{
    /// <summary>Der letzte Durchgang, also der, der die Zieldatei schreibt.</summary>
    public static List<string> Build(ExportOptions options) => Steps(options)[^1];

    /// <summary>
    /// Alle ffmpeg-Aufrufe in Reihenfolge. GIF braucht zwei: In einem einzigen Filtergraphen müsste paletteuse
    /// auf das Ende von palettegen warten und ffmpeg alle Bilder im Speicher halten (gemessen 7,4 GB bei 60 s Full HD).
    /// </summary>
    public static IReadOnlyList<List<string>> Steps(ExportOptions options) => options switch
    {
        GifOptions gif => [BuildPalette(gif), BuildGif(gif)],
        Mp4Options mp4 => [BuildMp4(mp4)],
        ProxyOptions proxy => [BuildProxy(proxy)],
        ConcatOptions concat => [BuildConcat(concat)],
        RemuxOptions remux => [BuildRemux(remux)],
        _ => throw new ArgumentOutOfRangeException(nameof(options)),
    };

    /// <summary>Zwischendatei des Exports, die danach entfernt werden muss, oder null.</summary>
    public static string? TempFile(ExportOptions options) => options is GifOptions gif ? PalettePath(gif) : null;

    private static string PalettePath(GifOptions o) => o.OutputPath + ".palette.png";

    /// <summary>
    /// Ort der Untertiteldatei, oder null ohne Klicks. Sie liegt neben der Ausgabe, und ffmpeg läuft dort,
    /// denn der ass-Filter verlangt für Laufwerkspfade eine eigene Maskierung.
    /// </summary>
    public static string? MarksPath(ExportOptions options) =>
        options.Marks is { Clicks.Count: > 0 }
            ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(options.OutputPath))!, options.MarksFileName)
            : null;

    private static string MarkFilter(ExportOptions o) => o.Marks is { Clicks.Count: > 0 } ? $"ass={o.MarksFileName}," : "";

    /// <summary>
    /// Maße der Vorschau: Die längere Seite höchstens 1280, die kürzere mindestens 48 Pixel,
    /// weil der H.264-Decoder von Windows kleinere Videos ablehnt. Bei sehr schmalen Bereichen geht das
    /// Mindestmaß vor, die längere Seite bleibt dann aber innerhalb der 4096 Pixel, die der Decoder annimmt.
    /// Das Seitenverhältnis bleibt erhalten.
    /// </summary>
    public static (int Width, int Height) ProxySize(int width, int height)
    {
        var longer = Math.Max(width, height);
        var factor = Math.Max(Math.Min(1.0, 1280.0 / longer), 48.0 / Math.Min(width, height));
        factor = Math.Min(factor, MaxDecodableSide / (double)longer);
        return (Even(width * factor), Even(height * factor));
    }

    private const int MaxDecodableSide = 4096;

    private static int Even(double value) => (int)Math.Round(value / 2) * 2;

    /// <summary>Inhalt der Liste für den concat-Demuxer. Ein Apostroph im Pfad muss besonders maskiert werden.</summary>
    public static string ConcatList(IEnumerable<string> paths) =>
        string.Concat(paths.Select(p => $"file '{p.Replace('\\', '/').Replace("'", "'\\''")}'\n"));

    private static List<string> BuildConcat(ConcatOptions o) =>
        ["-hide_banner", "-nostats", "-y", "-loglevel", "error", "-progress", "pipe:1", "-f", "concat", "-safe", "0", "-i", o.InputPath, "-map", "0", "-c", "copy", o.OutputPath];

    private static List<string> BuildRemux(RemuxOptions o)
    {
        var args = Prefix(o);
        args.AddRange(["-map", "0", "-c", "copy", o.OutputPath]);
        return args;
    }

    private static List<string> BuildProxy(ProxyOptions o)
    {
        var args = Prefix(o);
        AddStreams(args, Invariant($"scale={o.Width}:{o.Height}:flags=bilinear,format=yuv420p"), o, o.Audio);
        // Kurzer Keyframe-Abstand, damit das Springen in der Vorschau schnell geht.
        args.AddRange(["-c:v", "libx264", "-preset", "veryfast", "-crf", "26", "-g", "15"]);
        args.AddRange(Capture.CaptureCommand.ColorTags);
        args.AddRange(["-movflags", "+faststart", o.OutputPath]);
        return args;
    }

    /// <summary>Bildfilter und, falls Tonspuren da sind, die Tonmischung. Ohne Ton bleibt die Datei stumm.</summary>
    private static void AddStreams(List<string> args, string videoFilter, ExportOptions o, AudioMix? audio)
    {
        if (audio is not { Sources.Count: > 0 } mix)
        {
            args.AddRange(["-vf", videoFilter, "-an"]);
            return;
        }
        foreach (var source in mix.Sources)
            args.AddRange(["-i", source.Path]);
        args.AddRange(["-filter_complex", $"[0:v]{videoFilter}[v];{AudioGraph(o, mix)}", "-map", "[v]", "-map", "[a]"]);
        args.AddRange(["-c:a", "aac", "-b:a", "160k", "-ar", "48000"]);
    }

    private static string GifFilters(GifOptions o)
    {
        var scale = o.MaxWidth is { } w ? Invariant($",scale='min({w},iw)':-1:flags=lanczos") : "";
        return MarkFilter(o) + Invariant($"fps={o.Fps}{scale}");
    }

    private static List<string> BuildPalette(GifOptions o)
    {
        var args = Prefix(o);
        args.AddRange(["-vf", Invariant($"{GifFilters(o)},palettegen=max_colors={o.MaxColors}:stats_mode=diff")]);
        args.AddRange(["-frames:v", "1", "-update", "1", PalettePath(o)]);
        return args;
    }

    private static List<string> BuildGif(GifOptions o)
    {
        var graph = Invariant($"[0:v]{GifFilters(o)}[v];[v][1:v]paletteuse=dither={o.Dither}:diff_mode=rectangle[out]");

        var args = Prefix(o);
        args.AddRange(["-i", PalettePath(o), "-filter_complex", graph, "-map", "[out]"]);
        // GIF: 0 = endlos, -1 = einmal abspielen.
        args.AddRange(["-loop", o.Loop ? "0" : "-1", "-f", "gif", o.OutputPath]);
        return args;
    }

    private static List<string> BuildMp4(Mp4Options o)
    {
        // H.264 in yuv420p braucht gerade Abmessungen, das Master kann ungerade sein.
        var scale = o.MaxWidth is { } w
            ? Invariant($"scale='trunc(min({w},iw)/2)*2':-2:flags=lanczos")
            : "scale=trunc(iw/2)*2:trunc(ih/2)*2:flags=neighbor";
        var filter = MarkFilter(o) + Invariant($"fps={o.Fps},{scale},format=yuv420p");

        var args = Prefix(o);
        AddStreams(args, filter, o, o.Audio);
        args.AddRange(["-c:v", "libx264", "-preset", "medium", "-crf", Invariant($"{o.Crf}")]);
        args.AddRange(Capture.CaptureCommand.ColorTags);
        args.AddRange(["-movflags", "+faststart", o.OutputPath]);
        return args;
    }

    /// <summary>
    /// Schneidet jede Spur im Filter passend zum Bild, denn -ss und -t gelten nur für das Master.
    /// Am Ende wird genau auf die Länge des Bildes aufgefüllt oder gekürzt.
    /// </summary>
    private static string AudioGraph(ExportOptions o, AudioMix audio)
    {
        var length = o.OutputDuration(audio.MasterDuration);
        var trimStart = o.TrimStart ?? 0;
        var chains = new List<string>();
        var labels = new StringBuilder();

        for (var i = 0; i < audio.Sources.Count; i++)
        {
            var source = audio.Sources[i];
            var from = trimStart - source.StartSeconds - audio.OffsetSeconds;
            var to = from + length;
            var cut = from > 0
                ? $"atrim=start={Seconds(from)}:end={Seconds(to)},asetpts=PTS-STARTPTS"
                : $"atrim=end={Seconds(Math.Max(0, to))},asetpts=PTS-STARTPTS,adelay={Invariant($"{Math.Round(-from * 1000):0}")}:all=1";
            chains.Add($"[{i + 1}:a]aresample=48000,{cut},volume={Seconds(source.Volume)}[a{i}]");
            labels.Append(Invariant($"[a{i}]"));
        }

        var fit = $"apad=whole_dur={Seconds(length)},atrim=end={Seconds(length)}[a]";
        var final = audio.Sources.Count == 1
            ? $"{labels}{fit}"
            : Invariant($"{labels}amix=inputs={audio.Sources.Count}:duration=longest:normalize=0,{fit}");
        return string.Join(';', chains.Append(final));
    }

    private static List<string> Prefix(ExportOptions o)
    {
        var args = new List<string> { "-hide_banner", "-nostats", "-y", "-loglevel", "error", "-progress", "pipe:1" };
        if (o.TrimStart is { } start and > 0)
            args.AddRange(["-ss", Seconds(start)]);
        if (o.TrimEnd is { } end)
            args.AddRange(["-t", Seconds(end - (o.TrimStart ?? 0))]);
        args.AddRange(["-i", o.InputPath]);
        return args;
    }

    private static string Seconds(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static string Invariant(FormattableString s) => FormattableString.Invariant(s);
}
