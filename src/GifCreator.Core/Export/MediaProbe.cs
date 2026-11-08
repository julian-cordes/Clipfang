using System.Diagnostics;
using System.Globalization;

namespace GifCreator.Core.Export;

public sealed record MediaInfo(double Duration, int Width, int Height);

public static class MediaProbe
{
    public static async Task<MediaInfo> ReadAsync(FfmpegTool tool, string path, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(tool.FfprobePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in new[] { "-v", "error", "-select_streams", "v:0", "-show_entries", "stream=width,height:format=duration", "-of", "default=noprint_wrappers=1", path })
            psi.ArgumentList.Add(arg);

        using var process = Process.Start(psi)!;
        ChildProcessJob.Shared.Add(process);
        var stdout = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            await process.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
            throw;
        }

        if (process.ExitCode != 0)
            throw new InvalidOperationException($"Die Aufnahme ließ sich nicht lesen: {(await stderr).Trim()}");
        return Parse(await stdout);
    }

    /// <summary>Liest die Zeilen „schlüssel=wert“ von ffprobe. Ohne Dauer und Maße ist die Datei unbrauchbar.</summary>
    public static MediaInfo Parse(string output)
    {
        var values = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split('=', 2))
            .Where(parts => parts.Length == 2)
            .ToDictionary(parts => parts[0], parts => parts[1]);

        if (values.TryGetValue("duration", out var d) && double.TryParse(d, NumberStyles.Float, CultureInfo.InvariantCulture, out var duration) && duration > 0
            && values.TryGetValue("width", out var w) && int.TryParse(w, NumberStyles.Integer, CultureInfo.InvariantCulture, out var width) && width > 0
            && values.TryGetValue("height", out var h) && int.TryParse(h, NumberStyles.Integer, CultureInfo.InvariantCulture, out var height) && height > 0)
        {
            return new MediaInfo(duration, width, height);
        }
        throw new InvalidOperationException("Die Aufnahme enthält keine lesbare Dauer oder Größe.");
    }
}
