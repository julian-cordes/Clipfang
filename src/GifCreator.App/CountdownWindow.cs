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

    public CountdownWindow(double centerX, double centerY)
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
        Left = centerX - Size / 2;
        Top = centerY - Size / 2;
        Title = "GIF-Creator Countdown";
        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xC0, 0x20, 0x20, 0x20)),
            CornerRadius = new CornerRadius(Size / 2),
            Child = _number,
        };
        SourceInitialized += (_, _) => NativeMethods.ExcludeFromCapture(this);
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
