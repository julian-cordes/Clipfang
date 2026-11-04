using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using GifCreator.App.Interop;
using GifCreator.Core.Capture;

namespace GifCreator.App;

/// <summary>
/// Fast unsichtbare Fläche über dem ganzen Desktop, solange ein Fenster gewählt wird. Sie fängt den
/// Klick ab, damit das gewählte Programm ihn nicht erhält, und liefert Fadenkreuz und Esc ohne globalen Hook.
/// </summary>
internal sealed class WindowPickOverlay : Window
{
    private bool _finished;
    private PixelRect? _lastHover;

    /// <summary>Das Fenster unter der Maus hat gewechselt.</summary>
    public event Action<PixelRect>? Hovered;

    /// <summary>Wahl beendet: die Fenstergrenzen, oder null bei Abbruch.</summary>
    public event Action<PixelRect?>? Finished;

    public WindowPickOverlay()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        // Alpha 1 ist nicht zu sehen, reicht aber, damit Windows die Klicks an dieses Fenster gibt.
        Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        Cursor = Cursors.Cross;

        SourceInitialized += (_, _) =>
        {
            NativeMethods.ExcludeFromCapture(this);
            NativeMethods.AllowAnyWindowSize(this);
        };
        Loaded += (_, _) =>
        {
            var desktop = NativeMethods.VirtualScreen();
            NativeMethods.MoveWindowPixels(this, desktop.X, desktop.Y, desktop.Width, desktop.Height);
            Activate();
            Focus();
        };
        MouseMove += (_, _) =>
        {
            if (WindowUnderCursor() is { } bounds && bounds != _lastHover)
            {
                _lastHover = bounds;
                Hovered?.Invoke(bounds);
            }
        };
        MouseLeftButtonDown += (_, _) =>
        {
            // Über dem Desktop liegt kein Fenster: Die Wahl bleibt offen, statt still etwas Falsches zu nehmen.
            if (WindowUnderCursor() is { } bounds)
                Finish(bounds);
        };
        MouseRightButtonDown += (_, _) => Finish(null);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                Finish(null);
        };
        Deactivated += (_, _) => Finish(null);
    }

    private static PixelRect? WindowUnderCursor()
    {
        var (x, y) = NativeMethods.CursorPosition();
        return WindowHit.TopmostAt(x, y, NativeMethods.VisibleForeignWindows())?.Bounds;
    }

    private void Finish(PixelRect? result)
    {
        if (_finished)
            return;
        _finished = true;
        Close();
        Finished?.Invoke(result);
    }
}
