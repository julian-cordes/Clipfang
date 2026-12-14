namespace Clipfang.Core.Export;

public enum ExportFormat { Gif, Mp4 }

public enum ExportQuality { High, Medium, Low }

/// <summary>Was im Exportfenster eingestellt ist, unabhängig von Dateipfaden und Schnitt.
/// <see cref="Fps"/> gilt nur für GIF: MP4 behält immer die Bildrate des Masters, weniger Bilder sparen dort kaum Platz.</summary>
public sealed record ExportChoice(ExportFormat Format, int Fps, int? MaxWidth, ExportQuality Quality, bool Loop = true)
{
    public string Extension => Format == ExportFormat.Gif ? ".gif" : ".mp4";

    public ExportOptions ToOptions(string inputPath, string outputPath, double start, double end, double duration, AudioMix? audio = null, ClickMarks? marks = null)
    {
        // Ein Schnitt, der praktisch alles behält, soll keinen Sprung im Befehl auslösen.
        var trimStart = start > TrimRange.HalfFrame ? start : (double?)null;
        var trimEnd = end < duration - TrimRange.HalfFrame ? end : (double?)null;

        if (Format == ExportFormat.Mp4)
        {
            return new Mp4Options(inputPath, outputPath)
            {
                Fps = TrimRange.MasterFps,
                MaxWidth = MaxWidth,
                TrimStart = trimStart,
                TrimEnd = trimEnd,
                Crf = Quality switch { ExportQuality.High => 20, ExportQuality.Medium => 24, _ => 28 },
                Audio = audio,
                Marks = marks,
            };
        }

        return new GifOptions(inputPath, outputPath)
        {
            Fps = Fps,
            MaxWidth = MaxWidth,
            TrimStart = trimStart,
            TrimEnd = trimEnd,
            Loop = Loop,
            Marks = marks,
            MaxColors = Quality switch { ExportQuality.High => 256, ExportQuality.Medium => 128, _ => 64 },
            Dither = Quality == ExportQuality.Low ? "bayer" : "sierra2_4a",
        };
    }
}

/// <summary>Schnittgrenzen im Raster des Masters.</summary>
public static class TrimRange
{
    public const int MasterFps = 30;
    public const double Frame = 1.0 / MasterFps;
    public const double HalfFrame = Frame / 2;

    /// <summary>Der Anfang bleibt mindestens ein Bild vor dem Ende.</summary>
    public static double ClampStart(double start, double end) => Math.Max(0, Math.Min(start, end - Frame));

    /// <summary>Das Ende bleibt mindestens ein Bild hinter dem Anfang.</summary>
    public static double ClampEnd(double end, double start, double duration) => Math.Min(duration, Math.Max(end, start + Frame));
}
