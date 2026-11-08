using System.Globalization;
using System.Text;
using GifCreator.Core.Capture;

namespace GifCreator.Core.Export;

/// <summary>Ein Mausklick auf der Systemuhr, in physischen Desktop-Pixeln.</summary>
public sealed record RawClick(double QpcSeconds, int X, int Y, bool Right);

/// <summary>Ein Klick auf der Zeitachse des Masters, in Pixeln relativ zum Aufnahmebereich.</summary>
public sealed record MarkedClick(double Time, int X, int Y, bool Right);

/// <summary>Klicks für den Export. Width und Height sind die Maße des Masters.</summary>
public sealed record ClickMarks(IReadOnlyList<MarkedClick> Clicks, int Width, int Height);

public static class ClickOverlay
{
    private const double Duration = 0.45;
    private const int Radius = 22;

    /// <summary>Ordnet Klicks dem Master zu. Klicks in Pausen oder außerhalb des Bereichs entfallen.</summary>
    public static List<MarkedClick> ToMaster(IEnumerable<RawClick> clicks, IReadOnlyList<(double VideoZero, double Duration)> segments, PixelRect region)
    {
        var result = new List<MarkedClick>();
        foreach (var click in clicks)
        {
            if (click.X < region.X || click.X >= region.Right || click.Y < region.Y || click.Y >= region.Bottom)
                continue;

            var offset = 0.0;
            foreach (var (zero, duration) in segments)
            {
                var inside = click.QpcSeconds - zero;
                if (inside >= 0 && inside < duration)
                {
                    result.Add(new MarkedClick(offset + inside, click.X - region.X, click.Y - region.Y, click.Right));
                    break;
                }
                offset += duration;
            }
        }
        return result;
    }

    /// <summary>Erzeugt ASS-Untertitel mit einem sich öffnenden Ring je Klick. Die Zeiten zählen ab dem Schnittanfang.</summary>
    public static string BuildAss(ClickMarks marks, double trimStart)
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"""
            [Script Info]
            ScriptType: v4.00+
            PlayResX: {marks.Width}
            PlayResY: {marks.Height}
            ScaledBorderAndShadow: yes

            [V4+ Styles]
            Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding
            Style: Click,Arial,20,&H00FFFFFF,&H00FFFFFF,&H00FFFFFF,&H00000000,0,0,0,0,100,100,0,0,1,3,0,7,0,0,0,1

            [Events]
            Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text

            """);

        foreach (var click in marks.Clicks)
        {
            var end = click.Time - trimStart + Duration;
            if (end <= 0)
                continue;
            var start = Math.Max(0, click.Time - trimStart);
            // Farben stehen in ASS als Blau-Grün-Rot.
            var colour = click.Right ? "&HE0A030&" : "&H17A3E8&";
            text.Append(CultureInfo.InvariantCulture,
                $"Dialogue: 0,{Stamp(start)},{Stamp(end)},Click,,0,0,0,,{{\\an5\\pos({click.X},{click.Y})\\1a&HFF&\\3c{colour}\\fscx50\\fscy50\\t(\\fscx120\\fscy120)\\fad(0,150)\\p1}}{Circle(Radius)}{{\\p0}}\n");
        }
        return text.ToString();
    }

    private static string Stamp(double seconds)
    {
        var total = (long)Math.Round(seconds * 100);
        return string.Create(CultureInfo.InvariantCulture, $"{total / 360000}:{total / 6000 % 60:00}:{total / 100 % 60:00}.{total % 100:00}");
    }

    /// <summary>
    /// Kreis aus vier Bézier-Bögen im positiven Bereich. libass misst die Zeichnung ab dem Ursprung,
    /// mit negativen Koordinaten säße sie trotz \an5 nach links oben versetzt.
    /// </summary>
    private static string Circle(int r)
    {
        var k = (int)Math.Round(r * 0.5523);
        int d = 2 * r, a = r - k, b = r + k;
        return string.Create(CultureInfo.InvariantCulture,
            $"m {r} 0 b {b} 0 {d} {a} {d} {r} b {d} {b} {b} {d} {r} {d} b {a} {d} 0 {b} 0 {r} b 0 {a} {a} 0 {r} 0");
    }
}
