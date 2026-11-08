using System.Diagnostics;

namespace GifCreator.Core;

/// <summary>Pfade zu ffmpeg und ffprobe.</summary>
public sealed record FfmpegTool(string FfmpegPath, string FfprobePath)
{
    private static readonly string[] RequiredFilters = ["ddagrab", "showinfo", "palettegen", "paletteuse", "ass"];

    /// <summary>
    /// Sucht zuerst im eingestellten Pfad, dann im PATH. Gibt null zurück, wenn nichts gefunden wird.
    /// Relative PATH-Einträge zählen nicht, sonst entschiede der aktuelle Ordner, welches Programm startet.
    /// </summary>
    public static FfmpegTool? Locate(string? configuredPath = null)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath) && File.Exists(configuredPath) && FromFfmpeg(Path.GetFullPath(configuredPath)) is { } configured)
            return configured;

        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate;
            try
            {
                if (!Path.IsPathRooted(dir.Trim()))
                    continue;
                candidate = Path.Combine(dir.Trim(), "ffmpeg.exe");
            }
            catch (ArgumentException) { continue; }
            if (File.Exists(candidate) && FromFfmpeg(candidate) is { } found)
                return found;
        }
        return null;
    }

    /// <summary>ffprobe muss neben ffmpeg liegen. Ein bloßer Programmname würde auch im Arbeitsordner gesucht.</summary>
    public static FfmpegTool? FromFfmpeg(string ffmpeg)
    {
        var probe = Path.Combine(Path.GetDirectoryName(ffmpeg) ?? "", "ffprobe.exe");
        return File.Exists(probe) ? new FfmpegTool(ffmpeg, probe) : null;
    }

    /// <summary>Filter, die der App in der Ausgabe von „ffmpeg -filters“ fehlen.</summary>
    public static IReadOnlyList<string> MissingFilters(string filterList)
    {
        var present = filterList.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(parts => parts.Length >= 2)
            .Select(parts => parts[1])
            .ToHashSet(StringComparer.Ordinal);
        return RequiredFilters.Where(filter => !present.Contains(filter)).ToList();
    }

    /// <summary>Fragt ffmpeg nach seinen Filtern. Lässt sich das nicht ermitteln, gilt nichts als fehlend.</summary>
    public async Task<IReadOnlyList<string>> FindMissingFiltersAsync(CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(FfmpegPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("-hide_banner");
        psi.ArgumentList.Add("-filters");
        try
        {
            using var process = Process.Start(psi)!;
            ChildProcessJob.Shared.Add(process);
            var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
            var output = await process.StandardOutput.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            await stderr;
            return process.ExitCode == 0 ? MissingFilters(output) : [];
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            return [];
        }
    }
}
