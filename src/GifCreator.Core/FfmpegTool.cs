namespace GifCreator.Core;

/// <summary>Pfade zu ffmpeg und ffprobe.</summary>
public sealed record FfmpegTool(string FfmpegPath, string FfprobePath)
{
    /// <summary>Sucht zuerst im eingestellten Pfad, dann im PATH. Gibt null zurück, wenn nichts gefunden wird.</summary>
    public static FfmpegTool? Locate(string? configuredPath = null)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath) && File.Exists(configuredPath))
            return FromFfmpeg(configuredPath);

        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate;
            try { candidate = Path.Combine(dir.Trim(), "ffmpeg.exe"); }
            catch (ArgumentException) { continue; }
            if (File.Exists(candidate))
                return FromFfmpeg(candidate);
        }
        return null;
    }

    private static FfmpegTool FromFfmpeg(string ffmpeg)
    {
        var probe = Path.Combine(Path.GetDirectoryName(ffmpeg) ?? "", "ffprobe.exe");
        return new FfmpegTool(ffmpeg, File.Exists(probe) ? probe : "ffprobe");
    }
}
