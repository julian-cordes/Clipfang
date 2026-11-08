using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using GifCreator.App.Interop;
using GifCreator.Core;

namespace GifCreator.App;

/// <summary>Fragt vor dem Beenden einer laufenden Aufnahme nach. Eigenes Fenster, weil eine MessageBox in der Aufnahme erschiene.</summary>
internal sealed class ConfirmCloseWindow : Window
{
    public ConfirmCloseWindow(Window owner)
    {
        Owner = owner;
        Title = "GIF-Creator";
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = !AppPaths.NoActivate;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SourceInitialized += (_, _) => NativeMethods.ExcludeFromCapture(this);

        var close = new Button { Content = "Beenden", Padding = new Thickness(16, 4, 16, 4), Margin = new Thickness(0, 0, 8, 0) };
        AutomationProperties.SetAutomationId(close, "ConfirmCloseButton");
        close.Click += (_, _) => DialogResult = true;

        var back = new Button { Content = "Weiter aufnehmen", Padding = new Thickness(16, 4, 16, 4), IsDefault = true, IsCancel = true };
        AutomationProperties.SetAutomationId(back, "ContinueRecordingButton");

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(close);
        buttons.Children.Add(back);

        var panel = new StackPanel { Margin = new Thickness(20), MaxWidth = 380 };
        panel.Children.Add(new TextBlock { Text = "Die Aufnahme ist noch nicht abgeschlossen. Beim Beenden geht sie verloren.", TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(buttons);
        Content = panel;
    }
}
