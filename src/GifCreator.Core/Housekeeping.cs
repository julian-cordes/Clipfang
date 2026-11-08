using System.Globalization;

namespace GifCreator.Core;

public enum DiskState { Ok, Low, Critical }

/// <summary>Bewertet den freien Speicher und räumt alte Sitzungen auf.</summary>
public static class Housekeeping
{
    public const long LowBytes = 5L * 1024 * 1024 * 1024;
    public const long CriticalBytes = 1L * 1024 * 1024 * 1024;

    public const int KeepSessionDays = 7;

    public static DiskState Classify(long freeBytes) =>
        freeBytes < CriticalBytes ? DiskState.Critical : freeBytes < LowBytes ? DiskState.Low : DiskState.Ok;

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
    /// damit nie etwas Fremdes gelöscht wird.
    /// </summary>
    public static IReadOnlyList<string> ExpiredSessions(IEnumerable<string> directoryNames, DateTime now, int keepDays = KeepSessionDays)
    {
        var expired = new List<string>();
        foreach (var name in directoryNames)
        {
            var parts = name.Split('-');
            if (parts.Length == 3 && parts[2].Length == 6
                && DateTime.TryParseExact($"{parts[0]}-{parts[1]}", "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var created)
                && now - created > TimeSpan.FromDays(keepDays))
            {
                expired.Add(name);
            }
        }
        return expired;
    }

    /// <summary>Löscht abgelaufene Sitzungen. Ein gesperrter Ordner bleibt bis zum nächsten Start liegen.</summary>
    public static void DeleteExpiredSessions(string sessionsRoot, DateTime now)
    {
        if (!Directory.Exists(sessionsRoot))
            return;
        var names = Directory.GetDirectories(sessionsRoot).Select(Path.GetFileName).OfType<string>();
        foreach (var name in ExpiredSessions(names, now))
        {
            try { Directory.Delete(Path.Combine(sessionsRoot, name), recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
