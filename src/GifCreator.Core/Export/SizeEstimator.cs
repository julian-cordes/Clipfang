namespace GifCreator.Core.Export;

/// <summary>Schätzt die Dateigröße, indem kurze Proben mit demselben Befehl wie der echte Export kodiert werden.</summary>
public static class SizeEstimator
{
    /// <summary>Gleichmäßig verteilte Proben. Ist der Schnitt kaum länger als die Proben, wird er ganz kodiert.</summary>
    public static IReadOnlyList<(double Start, double End)> SampleWindows(double start, double end, int count = 3, double sampleSeconds = 1)
    {
        var length = end - start;
        if (length <= count * sampleSeconds)
            return [(start, end)];

        var windows = new List<(double, double)>(count);
        for (var i = 0; i < count; i++)
        {
            var center = start + length * (2 * i + 1) / (2 * count);
            windows.Add((center - sampleSeconds / 2, center + sampleSeconds / 2));
        }
        return windows;
    }

    public static long Extrapolate(IEnumerable<long> sampleBytes, double sampledSeconds, double totalSeconds) =>
        sampledSeconds <= 0 ? 0 : (long)(sampleBytes.Sum() / sampledSeconds * totalSeconds);

    public static async Task<long> EstimateAsync(FfmpegTool tool, ExportOptions options, double masterDuration, string tempDirectory, CancellationToken ct = default)
    {
        var start = options.TrimStart ?? 0;
        var end = options.TrimEnd ?? masterDuration;
        var windows = SampleWindows(start, end);
        var extension = Path.GetExtension(options.OutputPath);

        Directory.CreateDirectory(tempDirectory);
        try
        {
            var sizes = new List<long>(windows.Count);
            foreach (var (from, to) in windows)
            {
                var sample = Path.Combine(tempDirectory, $"probe-{sizes.Count}{extension}");
                await Exporter.RunAsync(tool, options with { OutputPath = sample, TrimStart = from, TrimEnd = to }, ct: ct);
                sizes.Add(new FileInfo(sample).Length);
            }
            return Extrapolate(sizes, windows.Sum(w => w.End - w.Start), end - start);
        }
        finally
        {
            try { Directory.Delete(tempDirectory, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
