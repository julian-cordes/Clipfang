using System.Text.Json;
using Clipfang.Core.Audio;
using Clipfang.Core.Capture;
using Clipfang.Core.Export;

namespace Clipfang.Core;

public static class AppPaths
{
    /// <summary>CLIPFANG_DATA_DIR lenkt die Daten um, damit Testläufe echte Einstellungen und Aufnahmen nicht berühren.</summary>
    public static string DataRoot { get; } = ResolveDataRoot(
        Environment.GetEnvironmentVariable("CLIPFANG_DATA_DIR"),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    /// <summary>
    /// Bis zur Umbenennung hieß die App „GIF-Creator“ und lag unter <c>GifCreator</c>. Der alte Ordner wird beim ersten
    /// Start verschoben. Klappt das nicht (eine alte Instanz hält <c>.lock</c> offen), bleibt die App für diesen Lauf im
    /// alten Ordner und versucht es beim nächsten Start erneut, damit keine Aufnahme und keine Einstellung verschwindet.
    /// </summary>
    public static string ResolveDataRoot(string? redirectedDataRoot, string localAppData)
    {
        if (!string.IsNullOrEmpty(redirectedDataRoot))
            return redirectedDataRoot;

        var current = Path.Combine(localAppData, "Clipfang");
        var legacy = Path.Combine(localAppData, "GifCreator");
        if (Directory.Exists(current) || !Directory.Exists(legacy))
            return current;

        try
        {
            Directory.Move(legacy, current);
            return current;
        }
        catch (IOException) { return legacy; }
        catch (UnauthorizedAccessException) { return legacy; }
    }

    public static string SessionsRoot => Path.Combine(DataRoot, "sessions");
    public static string SettingsFile => Path.Combine(DataRoot, "settings.json");

    /// <summary>CLIPFANG_NO_ACTIVATE=1: Fenster öffnen ohne Fokus, damit Testläufe die laufende Arbeit nicht stören.</summary>
    public static bool NoActivate => Environment.GetEnvironmentVariable("CLIPFANG_NO_ACTIVATE") == "1";

    /// <summary>Startordner des Speicherdialogs. Testläufe sollen nicht in den echten Videos-Ordner schreiben.</summary>
    public static string ExportFolder => ResolveExportFolder(
        Environment.GetEnvironmentVariable("CLIPFANG_DATA_DIR"),
        Environment.GetFolderPath(Environment.SpecialFolder.MyVideos));

    public static string ResolveExportFolder(string? redirectedDataRoot, string videosFolder) =>
        string.IsNullOrEmpty(redirectedDataRoot) ? videosFolder : Path.Combine(redirectedDataRoot, "exports");
}

/// <summary>Ordner einer einzelnen Aufnahme.</summary>
public sealed record RecordingSession(string Directory)
{
    public string MasterPath => Path.Combine(Directory, "master.mkv");
    public string ProxyPath => Path.Combine(Directory, "proxy.mp4");
    public string EstimateDirectory => Path.Combine(Directory, "estimate");
    public string SystemAudioPath => Path.Combine(Directory, "system.wav");
    public string MicAudioPath => Path.Combine(Directory, "mic.wav");
    private string InfoPath => Path.Combine(Directory, "session.json");
    public string SegmentListPath => Path.Combine(Directory, "segments.txt");
    public string SegmentPath(int index) => Path.Combine(Directory, $"segment-{index:000}.mkv");

    private string ClicksPath => Path.Combine(Directory, "events.json");
    public string LockPath => Path.Combine(Directory, ".lock");
    public string ExportedMarkerPath => Path.Combine(Directory, "exported");

    /// <summary>Merkt sich den Export fürs Aufräumen. Scheitert das, stimmt nur ein späterer Hinweis nicht, der Export selbst bleibt gültig.</summary>
    public void MarkExported()
    {
        try { File.WriteAllBytes(ExportedMarkerPath, []); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void SaveClicks(IReadOnlyList<MarkedClick> clicks) => AtomicFile.WriteAllText(ClicksPath, JsonSerializer.Serialize(clicks));

    /// <summary>Klicks der Aufnahme. Ohne Datei oder bei Schaden: keine Klicks.</summary>
    public IReadOnlyList<MarkedClick> LoadClicks()
    {
        try
        {
            return JsonSerializer.Deserialize<List<MarkedClick>>(File.ReadAllText(ClicksPath)) ?? [];
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public void SaveAudioTracks(IReadOnlyList<AudioTrackInfo> tracks) =>
        AtomicFile.WriteAllText(InfoPath, JsonSerializer.Serialize(tracks, new JsonSerializerOptions { WriteIndented = true }));

    /// <summary>Tonspuren der Aufnahme. Ohne Datei oder bei Schaden: keine Tonspuren. Dateinamen bleiben im Sitzungsordner.</summary>
    public IReadOnlyList<AudioTrackInfo> LoadAudioTracks()
    {
        try
        {
            var tracks = JsonSerializer.Deserialize<List<AudioTrackInfo>>(File.ReadAllText(InfoPath)) ?? [];
            return tracks.Select(t => t with { FileName = Path.GetFileName(t.FileName) }).ToList();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public static RecordingSession Create(string? root = null)
    {
        // UTC, weil das Aufräumen das Alter aus dem Namen liest und die Ortszeit bei der Zeitumstellung springt.
        var id = $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
        var dir = Path.Combine(root ?? AppPaths.SessionsRoot, id);
        System.IO.Directory.CreateDirectory(dir);
        return new RecordingSession(dir);
    }
}

/// <summary>
/// Hält die Sperrdatei einer Sitzung offen, solange die App sie braucht. So lässt eine zweite Instanz sie beim
/// Aufräumen in Ruhe, und nach einem Absturz gibt Windows die Sperre von selbst frei.
/// </summary>
public sealed class SessionLock(RecordingSession session) : IDisposable
{
    private readonly FileStream _file = new(session.LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    public void Dispose() => _file.Dispose();
}

public sealed class AppSettings
{
    public PixelRect? LastRegion { get; set; }
    public int KeepSessionDays { get; set; } = Housekeeping.KeepSessionDays;
    public string? FfmpegPath { get; set; }
    public bool DrawMouse { get; set; } = true;
    public ExportFormat ExportFormat { get; set; } = ExportFormat.Gif;
    public int GifFps { get; set; } = 15;
    public int Mp4Fps { get; set; } = 30;
    public int? ExportMaxWidth { get; set; }
    public ExportQuality ExportQuality { get; set; } = ExportQuality.High;
    public bool GifLoop { get; set; } = true;
    public bool RecordSystemAudio { get; set; }
    public bool RecordMicrophone { get; set; }
    public string? SystemAudioDevice { get; set; }
    public string? MicrophoneDevice { get; set; }
    public int SystemVolumePercent { get; set; } = 100;
    public int MicVolumePercent { get; set; } = 100;
    /// <summary>Negativ legt den Ton früher. Gemessen lag das Bild 57 bis 89 ms vor dem Ton.</summary>
    public int AudioShiftMs { get; set; } = -70;
    public bool PreviewAudio { get; set; }
    public bool MarkClicks { get; set; }
    public HotkeyBinding StartStopHotkey { get; set; } = HotkeyBinding.DefaultStartStop;
    public HotkeyBinding PauseHotkey { get; set; } = HotkeyBinding.DefaultPause;
    public double? MainWindowLeft { get; set; }
    public double? MainWindowTop { get; set; }

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    /// <summary>Eine fehlende oder beschädigte Datei führt zu Standardwerten statt zum Absturz.</summary>
    public static AppSettings Load(string? path = null)
    {
        try
        {
            var json = File.ReadAllText(path ?? AppPaths.SettingsFile);
            return JsonSerializer.Deserialize<AppSettings>(json, Options) ?? new AppSettings();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return new AppSettings();
        }
    }

    /// <summary>Gibt false zurück, wenn nicht gespeichert werden konnte. Einstellungen sind es nicht wert, die App anzuhalten.</summary>
    public bool Save(string? path = null)
    {
        var target = path ?? AppPaths.SettingsFile;
        try
        {
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            AtomicFile.WriteAllText(target, JsonSerializer.Serialize(this, Options));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

/// <summary>Hält unerwartete Fehler fest. Das Protokoll selbst darf nie einen weiteren Fehler auslösen.</summary>
public static class ErrorLog
{
    public static void Write(Exception error)
    {
        try
        {
            System.IO.Directory.CreateDirectory(AppPaths.DataRoot);
            File.AppendAllText(Path.Combine(AppPaths.DataRoot, "error.log"), $"{DateTime.UtcNow:O} {error}\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>Schreibt erst daneben und ersetzt dann, damit ein Absturz keine halbe Datei hinterlässt.</summary>
internal static class AtomicFile
{
    public static void WriteAllText(string path, string text)
    {
        var temp = $"{path}.{Environment.ProcessId}.tmp";
        try
        {
            File.WriteAllText(temp, text);
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }
    }
}
