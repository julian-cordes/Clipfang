using System.Text.Json.Serialization;

namespace GifCreator.Core.Capture;

/// <summary>Rechteck in physischen Pixeln.</summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    [JsonIgnore] public int Right => X + Width;
    [JsonIgnore] public int Bottom => Y + Height;
    [JsonIgnore] public long Area => (long)Width * Height;

    public PixelRect Intersect(PixelRect other)
    {
        int left = Math.Max(X, other.X);
        int top = Math.Max(Y, other.Y);
        int right = Math.Min(Right, other.Right);
        int bottom = Math.Min(Bottom, other.Bottom);
        return right <= left || bottom <= top
            ? default
            : new PixelRect(left, top, right - left, bottom - top);
    }
}

/// <summary>Ein Monitor, wie DXGI ihn sieht. Bounds sind physische Desktop-Koordinaten und können negativ sein.</summary>
public sealed record DisplayOutput(int AdapterIndex, int OutputIndex, string DeviceName, PixelRect Bounds);

/// <summary>Aufnahmeziel: ein Monitor und das Rechteck relativ zu dessen linker oberer Ecke.</summary>
public sealed record CaptureTarget(DisplayOutput Output, PixelRect MonitorRelative, bool WasClipped)
{
    /// <summary>Der tatsächlich aufgenommene Bereich in Desktop-Koordinaten.</summary>
    public PixelRect DesktopRegion => MonitorRelative with
    {
        X = MonitorRelative.X + Output.Bounds.X,
        Y = MonitorRelative.Y + Output.Bounds.Y,
    };
}

public static class RegionResolver
{
    /// <summary>Kleinste Seitenlänge, die noch als Aufnahmebereich gilt.</summary>
    public const int MinSide = 16;

    /// <summary>
    /// Ordnet einen Desktop-Bereich dem Monitor mit der größten Überlappung zu und begrenzt ihn darauf.
    /// ddagrab meldet bei überstehenden Bereichen keinen Fehler, deshalb geschieht das hier.
    /// Gibt null zurück, wenn zu wenig vom Bereich auf einem Monitor liegt.
    /// </summary>
    public static CaptureTarget? Resolve(PixelRect desktopRegion, IEnumerable<DisplayOutput> outputs)
    {
        DisplayOutput? best = null;
        PixelRect bestOverlap = default;
        foreach (var output in outputs)
        {
            var overlap = desktopRegion.Intersect(output.Bounds);
            if (overlap.Area > bestOverlap.Area)
            {
                best = output;
                bestOverlap = overlap;
            }
        }

        if (best is null || bestOverlap.Width < MinSide || bestOverlap.Height < MinSide)
            return null;

        var relative = new PixelRect(
            bestOverlap.X - best.Bounds.X,
            bestOverlap.Y - best.Bounds.Y,
            bestOverlap.Width,
            bestOverlap.Height);
        return new CaptureTarget(best, relative, bestOverlap != desktopRegion);
    }
}
