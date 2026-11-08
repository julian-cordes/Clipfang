using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using GifCreator.App.Interop;
using GifCreator.Core.Capture;

namespace GifCreator.App;

/// <summary>Rahmen um den Aufnahmebereich. Er liegt außerhalb des Bereichs, das Innere ist durchklickbar.</summary>
public partial class RegionFrameWindow : Window
{
    // Rahmenbreiten in DIP, passend zum Grid im XAML.
    private const double Side = 6, Top_ = 26, Bottom = 6;
    private const double MinHole = 32;

    private static readonly Brush IdleBrush = Freeze(Color.FromRgb(0xE8, 0xA3, 0x17));
    private static readonly Brush RecordingBrush = Freeze(Color.FromRgb(0xD6, 0x2B, 0x2B));
    private static readonly Brush PausedBrush = Freeze(Color.FromRgb(0x8A, 0x93, 0x9E));

    private bool _recording;
    private string? _statusText;
    private bool _mayClose;

    public RegionFrameWindow()
    {
        InitializeComponent();
        // Alt+F4 auf dem Rahmen ließe die App ohne Aufnahmebereich zurück.
        Closing += (_, e) => e.Cancel = !_mayClose;
        SourceInitialized += (_, _) =>
        {
            NativeMethods.ExcludeFromCapture(this);
            NativeMethods.AllowAnyWindowSize(this);
        };
        Loaded += (_, _) => Refresh();
        SizeChanged += (_, _) => Refresh();
        LocationChanged += (_, _) => Refresh();
        DpiChanged += (_, _) => Refresh();
    }

    public event Action? RegionChanged;

    /// <summary>Der Rahmen endet nur mit der App.</summary>
    public void CloseForExit()
    {
        _mayClose = true;
        Close();
    }

    /// <summary>Der Aufnahmebereich in physischen Desktop-Pixeln.</summary>
    public PixelRect Region
    {
        get
        {
            var topLeft = Hole.PointToScreen(new Point(0, 0));
            var bottomRight = Hole.PointToScreen(new Point(Hole.ActualWidth, Hole.ActualHeight));
            int x = (int)Math.Round(topLeft.X), y = (int)Math.Round(topLeft.Y);
            return new PixelRect(x, y, (int)Math.Round(bottomRight.X) - x, (int)Math.Round(bottomRight.Y) - y);
        }
    }

    /// <summary>Setzt den Bereich in physischen Pixeln. Muss nach Show aufgerufen werden.</summary>
    public void SetRegion(PixelRect region)
    {
        int x = 0, y = 0, width = 0, height = 0;

        // Zweimal: Der erste Aufruf kann das Fenster auf einen Monitor mit anderer Skalierung bringen,
        // erst danach stimmt die Umrechnung der Rahmenbreiten.
        for (int i = 0; i < 2; i++)
        {
            double s = NativeMethods.DpiScale(this);
            x = region.X - (int)Math.Round(Side * s);
            y = region.Y - (int)Math.Round(Top_ * s);
            width = region.Width + (int)Math.Round(2 * Side * s);
            height = region.Height + (int)Math.Round((Top_ + Bottom) * s);
            NativeMethods.MoveWindowPixels(this, x, y, width, height);
        }
        UpdateLayout();

        // Bei krummer Skalierung rundet das Layout die Rahmenbreiten anders als die Rechnung oben.
        // Maßgeblich ist das Loch, deshalb wird die verbleibende Abweichung nachgemessen und ausgeglichen.
        var actual = Region;
        if (actual != region)
        {
            NativeMethods.MoveWindowPixels(this,
                x + region.X - actual.X,
                y + region.Y - actual.Y,
                width + region.Width - actual.Width,
                height + region.Height - actual.Height);
            UpdateLayout();
        }
        Refresh();
    }

    /// <summary>Während der Aufnahme ist der Rahmen gesperrt und rot.</summary>
    public void SetRecording(bool recording)
    {
        _recording = recording;
        var brush = recording ? RecordingBrush : IdleBrush;
        TitleBar.Background = brush;
        TitleBar.IsHitTestVisible = !recording;
        foreach (var grip in Root.Children.OfType<Thumb>())
        {
            grip.Background = brush;
            grip.IsEnabled = !recording;
        }
        Refresh();
    }

    /// <summary>Zeigt Laufzeit und Pause in der Leiste, weil das Hauptfenster während der Aufnahme verdeckt sein kann.</summary>
    public void SetRecordingStatus(string? text, bool paused)
    {
        _statusText = text;
        if (_recording)
        {
            var brush = paused ? PausedBrush : RecordingBrush;
            TitleBar.Background = brush;
            foreach (var grip in Root.Children.OfType<Thumb>())
                grip.Background = brush;
        }
        Refresh();
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        DragMove();
        RegionChanged?.Invoke();
    }

    private void Grip_DragDelta(object sender, DragDeltaEventArgs e)
    {
        var edge = (string)((Thumb)sender).Tag;
        double minWidth = MinHole + 2 * Side, minHeight = MinHole + Top_ + Bottom;

        if (edge.Contains('E'))
            Width = Math.Max(minWidth, Width + e.HorizontalChange);
        if (edge.Contains('S'))
            Height = Math.Max(minHeight, Height + e.VerticalChange);
        if (edge.Contains('W'))
        {
            double width = Math.Max(minWidth, Width - e.HorizontalChange);
            Left += Width - width;
            Width = width;
        }
        if (edge.Contains('N'))
        {
            double height = Math.Max(minHeight, Height - e.VerticalChange);
            Top += Height - height;
            Height = height;
        }
    }

    private void Grip_DragCompleted(object sender, DragCompletedEventArgs e) => RegionChanged?.Invoke();

    private void Refresh()
    {
        if (!IsLoaded || PresentationSource.FromVisual(Hole) is null)
            return;
        var r = Region;
        SizeLabel.Text = _statusText ?? $"{r.Width} × {r.Height}";

        // Liegt die Leiste über dem Monitorrand, wäre der Rahmen nicht mehr greifbar. Dann rutscht sie
        // in den Bereich hinein; im Bild stört sie dort nicht, weil das Fenster von der Aufnahme ausgeschlossen ist.
        double scale = NativeMethods.DpiScale(this);
        bool noRoomAbove = r.Y - Top_ * scale < NativeMethods.MonitorBoundsOf(this).Y;
        var shift = new TranslateTransform(0, noRoomAbove ? Top_ : 0);
        TitleBar.RenderTransform = shift;
        GripN.RenderTransform = shift;

        // Eine Leiste im Bereich würde während der Aufnahme die Klicks auf das Programm darunter schlucken.
        var bar = _recording && noRoomAbove ? Visibility.Hidden : Visibility.Visible;
        TitleBar.Visibility = bar;
        GripN.Visibility = bar;
    }

    private static SolidColorBrush Freeze(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
