namespace GifCreator.Core;

/// <summary>Zeitangaben für die Oberfläche. Ab einer Stunde kommen die Stunden dazu, statt bei 00:00 neu zu zählen.</summary>
public static class TimeText
{
    public static string Clock(TimeSpan time) =>
        time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}" : $"{time.Minutes:00}:{time.Seconds:00}";

    /// <summary>Mit Hundertstelsekunden, für den Schnitt.</summary>
    public static string Precise(TimeSpan time) => $"{Clock(time)},{time.Milliseconds / 10:00}";
}
