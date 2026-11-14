using System.Windows;
using System.Windows.Threading;
using Clipfang.Core;

namespace Clipfang.App;

public partial class App : Application
{
    public App() => DispatcherUnhandledException += OnUnhandledException;

    /// <summary>
    /// Während einer Aufnahme läuft die App weiter, damit sie noch gestoppt werden kann. Sonst endet sie mit einer
    /// Meldung, denn nach einem unbekannten Fehler ist ihr Zustand nicht mehr verlässlich.
    /// </summary>
    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        ErrorLog.Write(e.Exception);
        if (Current.MainWindow is global::Clipfang.App.MainWindow { IsRecordingActive: true } main)
        {
            e.Handled = true;
            main.ShowUnexpectedError(e.Exception);
            return;
        }
        MessageBox.Show($"Unerwarteter Fehler, die App wird beendet: {e.Exception.Message}", "Clipfang", MessageBoxButton.OK, MessageBoxImage.Error);
    }
}
