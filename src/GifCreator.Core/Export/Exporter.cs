using System.Diagnostics;
using System.Globalization;

namespace GifCreator.Core.Export;

public static class Exporter
{
    /// <summary>
    /// Führt den Export aus. Fortschritt meldet die bereits geschriebene Dauer, und zwar nur aus dem letzten Durchgang.
    /// Bei Fehler oder Abbruch wird die unfertige Zieldatei entfernt, Zwischendateien in jedem Fall.
    /// </summary>
    public static async Task RunAsync(FfmpegTool tool, ExportOptions options, IProgress<TimeSpan>? progress = null, CancellationToken ct = default)
    {
        var steps = ExportCommand.Steps(options);
        try
        {
            for (var i = 0; i < steps.Count; i++)
                await RunStepAsync(tool, steps[i], i == steps.Count - 1 ? progress : null, ct);
        }
        catch
        {
            TryDelete(options.OutputPath);
            throw;
        }
        finally
        {
            if (ExportCommand.TempFile(options) is { } temp)
                TryDelete(temp);
        }
    }

    private static async Task RunStepAsync(FfmpegTool tool, List<string> arguments, IProgress<TimeSpan>? progress, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(tool.FfmpegPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in arguments)
            psi.ArgumentList.Add(arg);

        using var process = Process.Start(psi)!;
        var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
        var stdout = ReadProgressAsync(process.StandardOutput, progress);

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

        await stdout;
        var errors = await stderr;
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"Export fehlgeschlagen (Code {process.ExitCode}): {errors.Trim()}");
    }

    private static async Task ReadProgressAsync(StreamReader reader, IProgress<TimeSpan>? progress)
    {
        const string key = "out_time_us=";
        while (await reader.ReadLineAsync() is { } line)
        {
            if (progress is not null && line.StartsWith(key, StringComparison.Ordinal)
                && long.TryParse(line.AsSpan(key.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out var us) && us >= 0)
            {
                progress.Report(TimeSpan.FromMicroseconds(us));
            }
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
