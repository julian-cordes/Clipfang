namespace GifCreator.Core.Capture;

public enum RecorderState { Idle, Countdown, Starting, Recording, Pausing, Paused, Resuming, Stopping }

public enum RecorderAction { None, BeginCountdown, CancelCountdown, Stop, Pause, Resume }

public enum CloseAction { Close, Ask, Wait }

/// <summary>Was ein Knopf oder Hotkey im aktuellen Zustand bewirkt. In Übergängen passiert nichts.</summary>
public static class RecordingFlow
{
    public static RecorderAction OnStartStop(RecorderState state) => state switch
    {
        RecorderState.Idle => RecorderAction.BeginCountdown,
        RecorderState.Countdown => RecorderAction.CancelCountdown,
        RecorderState.Recording or RecorderState.Paused => RecorderAction.Stop,
        _ => RecorderAction.None,
    };

    public static RecorderAction OnPause(RecorderState state) => state switch
    {
        RecorderState.Recording => RecorderAction.Pause,
        RecorderState.Paused => RecorderAction.Resume,
        _ => RecorderAction.None,
    };

    /// <summary>Was das Schließen des Hauptfensters bewirkt. In Übergängen wäre ffmpeg nicht erreichbar, dort wird gewartet.</summary>
    public static CloseAction OnClose(RecorderState state) => state switch
    {
        RecorderState.Idle or RecorderState.Countdown => CloseAction.Close,
        RecorderState.Recording or RecorderState.Paused => CloseAction.Ask,
        _ => CloseAction.Wait,
    };
}

/// <summary>Globales Tastenkürzel: Win32-Modifizierer und virtueller Tastencode.</summary>
public sealed record HotkeyBinding(int Modifiers, int VirtualKey)
{
    public const int Alt = 1, Control = 2, Shift = 4, Windows = 8;
    private const int F1 = 0x70, F24 = 0x87, Escape = 0x1B;

    // Strg+Alt scheidet aus, das ist auf deutschen Tastaturen AltGr.
    public static HotkeyBinding DefaultStartStop => new(Control | Shift, F1 + 8);
    public static HotkeyBinding DefaultPause => new(Control | Shift, F1 + 9);

    /// <summary>Ohne Modifizierer sind nur F-Tasten erlaubt, Esc bleibt dem Countdown vorbehalten.</summary>
    public bool IsValid => VirtualKey != Escape && VirtualKey != 0 && (Modifiers != 0 || VirtualKey is >= F1 and <= F24);

    public string Describe(Func<int, string> keyName)
    {
        var parts = new List<string>();
        if ((Modifiers & Control) != 0) parts.Add("Strg");
        if ((Modifiers & Shift) != 0) parts.Add("Umschalt");
        if ((Modifiers & Alt) != 0) parts.Add("Alt");
        if ((Modifiers & Windows) != 0) parts.Add("Win");
        parts.Add(keyName(VirtualKey));
        return string.Join('+', parts);
    }
}
