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

    public RegionFrameWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => NativeMethods.ExcludeFromCapture(this);
        Loaded += (_, _) => Refresh();
        SizeChanged += (_, _) => Refresh();
        LocationChanged += (_, _) => Refresh();
        DpiChanged += (_, _) => Refresh();
    }

    public event Action? RegionChanged;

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
        // Zweimal: Der erste Aufruf kann das Fenster auf einen Monitor mit anderer Skalierung bringen,
        // erst danach stimmt die Umrechnung der Rahmenbreiten.
        for (int i = 0; i < 2; i++)
        {
            double s = NativeMethods.DpiScale(this);
            NativeMethods.MoveWindowPixels(this,
                region.X - (int)Math.Round(Side * s),
                region.Y - (int)Math.Round(Top_ * s),
                region.Width + (int)Math.Round(2 * Side * s),
                region.Height + (int)Math.Round((Top_ + Bottom) * s));
        }
        UpdateLayout();
        Refresh();
    }

    /// <summary>Während der Aufnahme ist der Rahmen gesperrt und rot.</summary>
    public void SetRecording(bool recording)
    {
        var brush = recording ? RecordingBrush : IdleBrush;
        TitleBar.Background = brush;
        TitleBar.IsHitTestVisible = !recording;
        foreach (var grip in Root.Children.OfType<Thumb>())
        {
            grip.Background = brush;
            grip.IsEnabled = !recording;
        }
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
        SizeLabel.Text = $"{r.Width} × {r.Height}";

        // Liegt die Leiste über dem Monitorrand, wäre der Rahmen nicht mehr greifbar. Dann rutscht sie
        // in den Bereich hinein; im Bild stört sie dort nicht, weil das Fenster von der Aufnahme ausgeschlossen ist.
        double scale = NativeMethods.DpiScale(this);
        bool noRoomAbove = r.Y - Top_ * scale < NativeMethods.MonitorBoundsOf(this).Y;
        var shift = new TranslateTransform(0, noRoomAbove ? Top_ : 0);
        TitleBar.RenderTransform = shift;
        GripN.RenderTransform = shift;
    }

    private static SolidColorBrush Freeze(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
