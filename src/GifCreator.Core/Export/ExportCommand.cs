using System.Globalization;

namespace GifCreator.Core.Export;

/// <summary>Gemeinsame Export-Angaben. Trim-Zeiten sind Sekunden im Master, MaxWidth null lässt die Größe unverändert.</summary>
public abstract record ExportOptions(string InputPath, string OutputPath)
{
    public double? TrimStart { get; init; }
    public double? TrimEnd { get; init; }
    public int? MaxWidth { get; init; }
}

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
}

public static class ExportCommand
{
    public static List<string> Build(ExportOptions options) => options switch
    {
        GifOptions gif => BuildGif(gif),
        Mp4Options mp4 => BuildMp4(mp4),
        _ => throw new ArgumentOutOfRangeException(nameof(options)),
    };

    private static List<string> BuildGif(GifOptions o)
    {
        var scale = o.MaxWidth is { } w ? Invariant($",scale='min({w},iw)':-1:flags=lanczos") : "";
        var graph = Invariant($"[0:v]fps={o.Fps}{scale},split[a][b];[a]palettegen=max_colors={o.MaxColors}:stats_mode=diff[p];[b][p]paletteuse=dither={o.Dither}:diff_mode=rectangle[out]");

        var args = Prefix(o);
        args.AddRange(["-filter_complex", graph, "-map", "[out]"]);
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
        var filter = Invariant($"fps={o.Fps},{scale},format=yuv420p");

        var args = Prefix(o);
        args.AddRange(["-vf", filter, "-c:v", "libx264", "-preset", "medium", "-crf", Invariant($"{o.Crf}")]);
        args.AddRange(["-movflags", "+faststart", "-an", o.OutputPath]);
        return args;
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
