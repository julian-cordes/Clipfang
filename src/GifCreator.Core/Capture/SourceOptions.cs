namespace GifCreator.Core.Capture;

/// <summary>Ein Eintrag der Quellenauswahl: freier Bereich, ganzer Monitor oder feste Größe.</summary>
public sealed record SourceOption(string Label, PixelRect? Monitor = null, int Width = 0, int Height = 0)
{
    public override string ToString() => Label;
}

public static class SourceOptions
{
    private static readonly (int Width, int Height)[] Sizes = [(640, 360), (1280, 720), (1920, 1080)];

    /// <summary>Hauptmonitor zuerst, danach von links nach rechts, damit die Nummern stabil bleiben.</summary>
    public static IReadOnlyList<SourceOption> Build(IEnumerable<DisplayOutput> outputs)
    {
        var options = new List<SourceOption> { new("Freier Bereich") };

        var monitors = outputs
            .OrderByDescending(IsPrimary)
            .ThenBy(o => o.Bounds.X)
            .ThenBy(o => o.Bounds.Y)
            .ToList();
        for (int i = 0; i < monitors.Count; i++)
        {
            var b = monitors[i].Bounds;
            var suffix = IsPrimary(monitors[i]) ? ", Hauptmonitor" : "";
            options.Add(new SourceOption($"Monitor {i + 1} ({b.Width} × {b.Height}{suffix})", b));
        }

        foreach (var (width, height) in Sizes)
            options.Add(new SourceOption($"{width} × {height}", null, width, height));
        return options;
    }

    /// <summary>Der Eintrag, der zum aktuellen Bereich passt. Die Auswahl leitet sich immer aus dem Bereich ab.</summary>
    public static SourceOption Match(IReadOnlyList<SourceOption> options, PixelRect region) =>
        options.FirstOrDefault(o => o.Monitor == region)
        ?? options.FirstOrDefault(o => o.Width == region.Width && o.Height == region.Height)
        ?? options[0];

    /// <summary>Der neue Bereich für einen Eintrag, oder null, wenn der Eintrag nichts verändert.</summary>
    public static PixelRect? Apply(SourceOption option, PixelRect current, IEnumerable<DisplayOutput> outputs)
    {
        if (option.Monitor is { } monitor)
            return monitor;
        return option.Width > 0 ? FitSize(current, option.Width, option.Height, outputs) : null;
    }

    /// <summary>
    /// Gibt dem Bereich eine feste Größe auf seinem Monitor. Die linke obere Ecke bleibt stehen,
    /// bis der Bereich über den Rand ragen würde. Ist der Monitor zu klein, wird die Größe begrenzt.
    /// </summary>
    public static PixelRect FitSize(PixelRect current, int width, int height, IEnumerable<DisplayOutput> outputs)
    {
        var list = outputs.ToList();
        var bounds = RegionResolver.Resolve(current, list)?.Output.Bounds
            ?? list.FirstOrDefault(IsPrimary)?.Bounds
            ?? current;

        int w = Math.Min(width, bounds.Width), h = Math.Min(height, bounds.Height);
        return new PixelRect(
            Math.Clamp(current.X, bounds.X, bounds.Right - w),
            Math.Clamp(current.Y, bounds.Y, bounds.Bottom - h),
            w,
            h);
    }

    private static bool IsPrimary(DisplayOutput output) => output.Bounds is { X: 0, Y: 0 };
}
