using System.Globalization;

namespace GifCreator.Core;

public enum DiskState { Ok, Low, Critical }

/// <summary>Ergebnis des Aufräumens beim Start.</summary>
public readonly record struct CleanupResult(int RemovedUnexported, bool Failed, int NotRemoved = 0);

/// <summary>Bewertet den freien Speicher und räumt alte Sitzungen auf.</summary>
public static class Housekeeping
{
    public const long LowBytes = 5L * 1024 * 1024 * 1024;
    public const long CriticalBytes = 1L * 1024 * 1024 * 1024;

    public const int KeepSessionDays = 1;

    // Die Grenzen fangen eine von Hand bearbeitete settings.json ab: 0 löschte jede freie Sitzung, int.MaxValue sprengte TimeSpan.
    private const int MinKeepDays = 1;
    private const int MaxKeepDays = 3650;

    private const string DeletingSuffix = ".deleting";

    public static DiskState Classify(long freeBytes) =>
        freeBytes < CriticalBytes ? DiskState.Critical : freeBytes < LowBytes ? DiskState.Low : DiskState.Ok;

    /// <summary>Die Aufnahme muss enden, solange noch genug Platz bleibt, um ihre Abschnitte zusammenzufügen.</summary>
    public static bool MustStopRecording(long freeBytes, long mergeBytes) => freeBytes < CriticalBytes + mergeBytes;

    /// <summary>Freier Platz am Datenordner, oder null, wenn er sich nicht ermitteln lässt.</summary>
    public static long? FreeBytes(string directory)
    {
        try
        {
            return new DriveInfo(Path.GetFullPath(directory)).AvailableFreeSpace;
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Wählt Sitzungen, die älter als die Frist sind. Es zählen nur Ordner mit dem Namensmuster der App,
    /// damit nie etwas Fremdes gelöscht wird. Die Namen tragen UTC, Zeitumstellungen verschieben die Frist also nicht.
    /// </summary>
    public static IReadOnlyList<string> ExpiredSessions(IEnumerable<string> directoryNames, DateTime nowUtc, int keepDays = KeepSessionDays)
    {
        var keep = TimeSpan.FromDays(Math.Clamp(keepDays, MinKeepDays, MaxKeepDays));
        return directoryNames.Where(name => SessionCreatedUtc(name) is { } created && nowUtc - created > keep).ToList();
    }

    /// <summary>
    /// Löscht abgelaufene Sitzungen. Der Ordner wird zuerst umbenannt: Das schlägt fehl, solange eine Datei darin
    /// offen ist, eine benutzte Sitzung bleibt also vollständig erhalten. Einen Rest nach Teillöschung holt der nächste Start.
    /// </summary>
    public static CleanupResult DeleteExpiredSessions(string sessionsRoot, DateTime nowUtc, int keepDays = KeepSessionDays)
    {
        if (!Directory.Exists(sessionsRoot))
            return new CleanupResult(0, false);

        string[] names;
        try
        {
            names = Directory.GetDirectories(sessionsRoot).Select(Path.GetFileName).OfType<string>().ToArray();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new CleanupResult(0, true);
        }

        foreach (var leftover in names.Where(n => n.EndsWith(DeletingSuffix, StringComparison.Ordinal)
                                                  && SessionCreatedUtc(n[..^DeletingSuffix.Length]) is not null))
            TryDelete(Path.Combine(sessionsRoot, leftover));

        var removedUnexported = 0;
        var notRemoved = 0;
        foreach (var name in ExpiredSessions(names, nowUtc, keepDays))
        {
            var doomed = Path.Combine(sessionsRoot, name + DeletingSuffix);
            try
            {
                Directory.Move(Path.Combine(sessionsRoot, name), doomed);
                if (HoldsUnexportedRecording(doomed))
                    removedUnexported++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Eine Sitzung in Benutzung ist kein Fehler, das ist genau der Schutz durch die Sperre.
                continue;
            }
            if (!TryDelete(doomed))
                notRemoved++;
        }
        return new CleanupResult(removedUnexported, false, notRemoved);
    }

    /// <summary>Text für die Statuszeile, oder null, wenn es nichts zu melden gibt.</summary>
    public static string? CleanupNotice(CleanupResult result)
    {
        if (result.Failed)
            return "Alte Aufnahmen konnten nicht aufgeräumt werden, der Aufnahmeordner ist nicht erreichbar.";
        var parts = new List<string>();
        if (result.RemovedUnexported == 1)
            parts.Add("1 nicht exportierte Aufnahme wurde entfernt, weil die Aufbewahrungsfrist abgelaufen ist.");
        else if (result.RemovedUnexported > 1)
            parts.Add($"{result.RemovedUnexported} nicht exportierte Aufnahmen wurden entfernt, weil die Aufbewahrungsfrist abgelaufen ist.");
        if (result.NotRemoved > 0)
            parts.Add($"Alte Aufnahmen ließen sich nicht vollständig löschen ({result.NotRemoved}), der nächste Start versucht es erneut.");
        return parts.Count > 0 ? string.Join(" ", parts) : null;
    }

    private static DateTime? SessionCreatedUtc(string name)
    {
        var parts = name.Split('-');
        return parts.Length == 3 && parts[2].Length == 6
            && DateTime.TryParseExact($"{parts[0]}-{parts[1]}", "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var created)
                ? created
                : null;
    }

    /// <summary>Ein Fehlstart ohne Bild zählt nicht als verlorene Aufnahme, ein Absturz mitten in der Aufnahme schon.</summary>
    private static bool HoldsUnexportedRecording(string directory) =>
        !File.Exists(new RecordingSession(directory).ExportedMarkerPath)
        && Directory.EnumerateFiles(directory, "*.mkv").Any(file => new FileInfo(file).Length > 0);

    private static bool TryDelete(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
