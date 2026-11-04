using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using GifCreator.App.Interop;
using GifCreator.Core;
using GifCreator.Core.Capture;
using GifCreator.Core.Export;
using Microsoft.Win32;

namespace GifCreator.App;

public partial class MainWindow : Window
{
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly RegionFrameWindow _frame = new();
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly Stopwatch _elapsed = new();

    private FfmpegTool? _tool;
    private FfmpegCapture? _capture;
    private RecordingSession? _lastSession;
    private TimeSpan _lastDuration;
    private string? _lastExport;
    private CancellationTokenSource? _exportCts;
    private bool _syncingSource;
    private PixelRect? _monitorRegion;

    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => NativeMethods.ExcludeFromCapture(this);
        Loaded += OnLoaded;
        Closing += OnClosing;
        _clock.Tick += (_, _) => TimeLabel.Text = $"{_elapsed.Elapsed:mm\\:ss}";
        _frame.RegionChanged += SaveRegion;
        _frame.RegionChanged += SyncSourceBox;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _frame.Show();
        _frame.SetRegion(DefaultRegion());
        if (_settings.LastRegion is { } saved && RegionResolver.Resolve(saved, DxgiOutputs.Enumerate()) is not null)
            ApplyRegion(saved);

        // Erst nach dem Setzen verbinden, sonst schriebe schon das Laden die Einstellungen zurück.
        MouseCheck.IsChecked = _settings.DrawMouse;
        MouseCheck.Checked += MouseCheck_Changed;
        MouseCheck.Unchecked += MouseCheck_Changed;
        RebuildSourceBox();

        _tool = FfmpegTool.Locate(_settings.FfmpegPath);
        if (_tool is null)
        {
            RecordButton.IsEnabled = false;
            StatusLabel.Text = "ffmpeg nicht gefunden. Bitte installieren (winget install Gyan.FFmpeg) und die App neu starten.";
        }
    }

    private static PixelRect DefaultRegion()
    {
        var m = NativeMethods.PrimaryMonitorBounds();
        const int w = 640, h = 360;
        return new PixelRect(m.X + (m.Width - w) / 2, m.Y + (m.Height - h) / 2, w, h);
    }

    private PixelRect CurrentRegion => _monitorRegion ?? _frame.Region;

    /// <summary>
    /// Setzt den Aufnahmebereich. Für einen ganzen Monitor wird der Rahmen ausgeblendet: Ein Fenster, das den
    /// Monitor überdeckt, hält Windows für eine Vollbild-App und unterdrückt unter anderem Benachrichtigungen.
    /// Der Rahmen behält dabei seine Position für die Rückkehr zum freien Bereich.
    /// </summary>
    private void ApplyRegion(PixelRect region)
    {
        if (DxgiOutputs.Enumerate().Any(o => o.Bounds == region))
        {
            _monitorRegion = region;
            _frame.Hide();
            return;
        }
        ShowFrame();
        _frame.SetRegion(region);
    }

    private void ShowFrame()
    {
        _monitorRegion = null;
        if (!_frame.IsVisible)
            _frame.Show();
    }

    private void SaveRegion()
    {
        _settings.LastRegion = CurrentRegion;
        _settings.Save();
    }

    private void RebuildSourceBox()
    {
        _syncingSource = true;
        SourceBox.ItemsSource = SourceOptions.Build(DxgiOutputs.Enumerate());
        _syncingSource = false;
        SyncSourceBox();
    }

    /// <summary>Die Auswahl folgt dem Rahmen: Wird er von Hand verändert, springt sie auf den passenden Eintrag.</summary>
    private void SyncSourceBox()
    {
        if (SourceBox.ItemsSource is not IReadOnlyList<SourceOption> options)
            return;
        _syncingSource = true;
        SourceBox.SelectedItem = SourceOptions.Match(options, CurrentRegion);
        _syncingSource = false;
    }

    /// <summary>Beim Öffnen neu einlesen, damit ein gerade angesteckter Monitor in der Liste steht.</summary>
    private void SourceBox_DropDownOpened(object? sender, EventArgs e) => RebuildSourceBox();

    private void SourceBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_syncingSource || SourceBox.SelectedItem is not SourceOption option)
            return;
        if (SourceOptions.Apply(option, CurrentRegion, DxgiOutputs.Enumerate()) is { } region)
            ApplyRegion(region);
        else
            ShowFrame();
        SaveRegion();
        SyncSourceBox();
        StatusLabel.Text = _monitorRegion is null
            ? "Rahmen platzieren und aufnehmen."
            : "Der ganze Monitor wird aufgenommen, der Rahmen ist dafür ausgeblendet.";
    }

    private void PickWindow_Click(object sender, RoutedEventArgs e)
    {
        var before = CurrentRegion;
        var frameBefore = _frame.Region;
        var previousStatus = StatusLabel.Text;
        SetSourceControlsEnabled(false);
        RecordButton.IsEnabled = false;
        StatusLabel.Text = "Fenster anklicken. Esc oder Rechtsklick bricht ab.";

        // Auch im Monitormodus zeigt der Rahmen beim Überfahren, was aufgenommen würde.
        _frame.Show();
        var overlay = new WindowPickOverlay();
        overlay.Hovered += bounds =>
        {
            if (RegionResolver.Resolve(bounds, DxgiOutputs.Enumerate()) is { } target)
                _frame.SetRegion(target.DesktopRegion);
        };
        overlay.Finished += bounds =>
        {
            var target = bounds is { } b ? RegionResolver.Resolve(b, DxgiOutputs.Enumerate()) : null;
            if (target is null)
            {
                _frame.SetRegion(frameBefore);
                ApplyRegion(before);
            }
            else
            {
                ApplyRegion(target.DesktopRegion);
                SaveRegion();
            }
            SyncSourceBox();
            SetSourceControlsEnabled(true);
            RecordButton.IsEnabled = _tool is not null;
            StatusLabel.Text = target is null
                ? previousStatus
                : target.WasClipped
                    ? "Fenster gewählt und auf einen Monitor begrenzt. Der Rahmen verfolgt das Fenster nicht."
                    : "Fenster gewählt. Der Rahmen verfolgt das Fenster nicht.";
        };
        overlay.Show();
    }

    private void MouseCheck_Changed(object sender, RoutedEventArgs e)
    {
        _settings.DrawMouse = MouseCheck.IsChecked == true;
        _settings.Save();
    }

    private void SetSourceControlsEnabled(bool enabled) =>
        SourceBox.IsEnabled = PickWindowButton.IsEnabled = MouseCheck.IsEnabled = enabled;

    private async void Record_Click(object sender, RoutedEventArgs e)
    {
        if (_tool is null)
            return;

        var target = RegionResolver.Resolve(CurrentRegion, DxgiOutputs.Enumerate());
        if (target is null)
        {
            StatusLabel.Text = "Der Bereich liegt nicht ausreichend auf einem Monitor.";
            return;
        }

        RecordButton.IsEnabled = false;
        SetSourceControlsEnabled(false);
        GifButton.IsEnabled = Mp4Button.IsEnabled = false;
        ShowFileButton.Visibility = Visibility.Collapsed;
        StatusLabel.Text = "Starte Aufnahme…";
        _frame.SetRecording(true);
        SaveRegion();

        FfmpegCapture? capture = null;
        try
        {
            var region = target.MonitorRelative;
            var encoder = await EncoderProbe.FindAsync(_tool, region.Width, region.Height);
            var session = RecordingSession.Create();
            capture = new FfmpegCapture(_tool, new CaptureRequest(target, encoder, session.MasterPath, DrawMouse: _settings.DrawMouse));
            capture.Faulted += OnCaptureFaulted;
            await capture.StartAsync();

            _capture = capture;
            _lastSession = session;
            _elapsed.Restart();
            _clock.Start();
            StopButton.IsEnabled = true;
            StatusLabel.Text = target.WasClipped
                ? $"Aufnahme läuft ({region.Width} × {region.Height}, auf einen Monitor begrenzt)."
                : $"Aufnahme läuft ({region.Width} × {region.Height}, {encoder}).";
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            if (capture is not null)
                await capture.DisposeAsync();
            ResetToIdle();
            StatusLabel.Text = $"Aufnahme konnte nicht starten: {ex.Message}";
        }
    }

    private void OnCaptureFaulted(string message) => Dispatcher.Invoke(() =>
    {
        _clock.Stop();
        _elapsed.Stop();
        _capture = null;
        ResetToIdle();
        StatusLabel.Text = message;
    });

    private async void Stop_Click(object sender, RoutedEventArgs e)
    {
        var capture = _capture;
        if (capture is null)
            return;

        StopButton.IsEnabled = false;
        StatusLabel.Text = "Beende Aufnahme…";
        _clock.Stop();
        _elapsed.Stop();
        _capture = null;
        _lastDuration = _elapsed.Elapsed;

        try
        {
            await capture.StopAsync();
            GifButton.IsEnabled = Mp4Button.IsEnabled = true;
            StatusLabel.Text = $"Aufnahme fertig ({_lastDuration:mm\\:ss}). Format wählen oder neu aufnehmen.";
        }
        catch (InvalidOperationException ex)
        {
            StatusLabel.Text = ex.Message;
        }
        finally
        {
            await capture.DisposeAsync();
            ResetToIdle(keepExport: true);
        }
    }

    private void ResetToIdle(bool keepExport = false)
    {
        _frame.SetRecording(false);
        SetSourceControlsEnabled(true);
        RecordButton.IsEnabled = _tool is not null;
        StopButton.IsEnabled = false;
        if (!keepExport)
            GifButton.IsEnabled = Mp4Button.IsEnabled = false;
    }

    private void ExportGif_Click(object sender, RoutedEventArgs e)
    {
        if (AskTarget("GIF-Datei|*.gif", ".gif") is { } path)
            _ = ExportAsync(new GifOptions(_lastSession!.MasterPath, path));
    }

    private void ExportMp4_Click(object sender, RoutedEventArgs e)
    {
        if (AskTarget("MP4-Video|*.mp4", ".mp4") is { } path)
            _ = ExportAsync(new Mp4Options(_lastSession!.MasterPath, path));
    }

    private string? AskTarget(string filter, string extension)
    {
        var dialog = new SaveFileDialog
        {
            Filter = filter,
            DefaultExt = extension,
            FileName = $"Aufnahme {DateTime.Now:yyyy-MM-dd HH-mm-ss}{extension}",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private async Task ExportAsync(ExportOptions options)
    {
        RecordButton.IsEnabled = GifButton.IsEnabled = Mp4Button.IsEnabled = false;
        ShowFileButton.Visibility = Visibility.Collapsed;
        CancelExportButton.Visibility = Visibility.Visible;
        _exportCts = new CancellationTokenSource();

        var total = _lastDuration.TotalSeconds;
        var progress = new Progress<TimeSpan>(done =>
            StatusLabel.Text = total > 0 ? $"Exportiere… {Math.Min(100, done.TotalSeconds / total * 100):0} %" : "Exportiere…");

        try
        {
            StatusLabel.Text = "Exportiere…";
            await Exporter.RunAsync(_tool!, options, progress, _exportCts.Token);
            _lastExport = options.OutputPath;
            ShowFileButton.Visibility = Visibility.Visible;
            StatusLabel.Text = $"Gespeichert: {Path.GetFileName(options.OutputPath)} ({new FileInfo(options.OutputPath).Length / 1024.0 / 1024.0:0.0} MB)";
        }
        catch (OperationCanceledException)
        {
            StatusLabel.Text = "Export abgebrochen.";
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            StatusLabel.Text = ex.Message;
        }
        finally
        {
            CancelExportButton.Visibility = Visibility.Collapsed;
            RecordButton.IsEnabled = GifButton.IsEnabled = Mp4Button.IsEnabled = true;
            _exportCts.Dispose();
            _exportCts = null;
        }
    }

    private void CancelExport_Click(object sender, RoutedEventArgs e) => _exportCts?.Cancel();

    private void ShowFile_Click(object sender, RoutedEventArgs e)
    {
        if (_lastExport is not null)
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_lastExport}\"") { UseShellExecute = true });
    }

    private async void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _exportCts?.Cancel();
        var capture = _capture;
        if (capture is not null)
        {
            // Erst sauber stoppen und dann schließen, sonst bliebe ffmpeg ohne Stopp-Befehl zurück.
            e.Cancel = true;
            _capture = null;
            _clock.Stop();
            await capture.DisposeAsync();
            Close();
            return;
        }
        _frame.Close();
    }
}
