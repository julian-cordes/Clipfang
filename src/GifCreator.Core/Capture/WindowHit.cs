namespace GifCreator.Core.Capture;

/// <summary>Ein sichtbares Fenster. Bounds sind die sichtbaren Grenzen ohne den unsichtbaren Schattenrand.</summary>
public sealed record WindowCandidate(string ClassName, PixelRect Bounds);

public static class WindowHit
{
    private static readonly string[] DesktopClasses = ["Progman", "WorkerW"];

    /// <summary>
    /// Das oberste Fenster unter einem Punkt. Die Kandidaten müssen in Z-Reihenfolge von oben nach unten kommen.
    /// Der Desktop selbst zählt nicht als Fenster und gibt null zurück.
    /// </summary>
    public static WindowCandidate? TopmostAt(int x, int y, IEnumerable<WindowCandidate> candidates)
    {
        foreach (var candidate in candidates)
        {
            var b = candidate.Bounds;
            if (x < b.X || x >= b.Right || y < b.Y || y >= b.Bottom)
                continue;
            return DesktopClasses.Contains(candidate.ClassName) ? null : candidate;
        }
        return null;
    }
}
