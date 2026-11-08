using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GifCreator.App.Interop;

namespace GifCreator.App;

/// <summary>Zählt mitten im Aufnahmebereich herunter. Nimmt keinen Fokus und erscheint nicht in der Aufnahme.</summary>
internal sealed class CountdownWindow : Window
{
    private const double Size = 180;

    private readonly TextBlock _number = new()
    {
        Foreground = Brushes.White,
        FontSize = 110,
        FontWeight = FontWeights.SemiBold,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <param name="centerX">Mitte in physischen Pixeln, denn der Bereich kann auf einem Monitor mit anderer Skalierung liegen.</param>
    /// <param name="centerY">Siehe <paramref name="centerX"/>.</param>
    public CountdownWindow(int centerX, int centerY)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Width = Height = Size;
        Left = centerX;
        Top = centerY;
        Title = "GIF-Creator Countdown";
        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xC0, 0x20, 0x20, 0x20)),
            CornerRadius = new CornerRadius(Size / 2),
            Child = _number,
        };
        SourceInitialized += (_, _) =>
        {
            NativeMethods.ExcludeFromCapture(this);
            // Zweimal: Der erste Aufruf kann das Fenster auf einen Monitor mit anderer Skalierung bringen.
            for (var i = 0; i < 2; i++)
            {
                var side = (int)Math.Round(Size * NativeMethods.DpiScale(this));
                NativeMethods.MoveWindowPixels(this, centerX - side / 2, centerY - side / 2, side, side);
            }
        };
    }

    /// <summary>Gibt true zurück, wenn der Countdown durchgelaufen ist, und false bei Abbruch.</summary>
    public async Task<bool> RunAsync(int seconds, CancellationToken ct)
    {
        Show();
        try
        {
            for (var remaining = seconds; remaining > 0; remaining--)
            {
                _number.Text = remaining.ToString();
                await Task.Delay(1000, ct);
            }
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            Close();
        }
    }
}
