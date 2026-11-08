using System.Diagnostics;
using System.Globalization;

namespace GifCreator.Core.Export;

public static class Exporter
{
    /// <summary>
    /// Führt den Export aus. Fortschritt meldet die bereits geschriebene Dauer, und zwar nur aus dem letzten Durchgang.
    /// ffmpeg schreibt in eine eigene Datei im Zielordner, das Ziel wird erst am Ende ersetzt: So überlebt eine
    /// vorhandene Datei jeden Abbruch und Fehler, und erfundene Namen treffen keine fremden Dateien im Ordner.
    /// </summary>
    public static async Task RunAsync(FfmpegTool tool, ExportOptions options, IProgress<TimeSpan>? progress = null, CancellationToken ct = default)
    {
        var id = Guid.NewGuid().ToString("N")[..12];
        var work = options with
        {
            // Die Endung bleibt, denn MP4, Vorschau und Zusammenfügen legen das Format über sie fest.
            OutputPath = Path.Combine(Path.GetDirectoryName(options.OutputPath) ?? "", $"gifcreator-{id}{Path.GetExtension(options.OutputPath)}"),
            MarksFileName = $"gifcreator-{id}.ass",
        };
        var steps = ExportCommand.Steps(work);
        var marksPath = ExportCommand.MarksPath(work);
        try
        {
            if (marksPath is not null)
                await File.WriteAllTextAsync(marksPath, ClickOverlay.BuildAss(work.Marks!, work.TrimStart ?? 0), ct);
            var workingDirectory = marksPath is null ? null : Path.GetDirectoryName(marksPath);
            for (var i = 0; i < steps.Count; i++)
                await RunStepAsync(tool, steps[i], workingDirectory, i == steps.Count - 1 ? progress : null, ct);
            File.Move(work.OutputPath, options.OutputPath, overwrite: true);
        }
        catch
        {
            TryDelete(work.OutputPath);
            throw;
        }
        finally
        {
            if (ExportCommand.TempFile(work) is { } temp)
                TryDelete(temp);
            if (marksPath is not null)
                TryDelete(marksPath);
        }
    }

    private static async Task RunStepAsync(FfmpegTool tool, List<string> arguments, string? workingDirectory, IProgress<TimeSpan>? progress, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(tool.FfmpegPath)
        {
            WorkingDirectory = workingDirectory ?? "",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in arguments)
            psi.ArgumentList.Add(arg);

        using var process = Process.Start(psi)!;
        ChildProcessJob.Shared.Add(process);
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
