using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using GifCreator.App.Interop;
using GifCreator.Core;
using GifCreator.Core.Audio;
using GifCreator.Core.Capture;

namespace GifCreator.App;

public partial class MainWindow : Window
{
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly RegionFrameWindow _frame = new();
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly Stopwatch _elapsed = new();
    private readonly List<WasapiTrackRecorder> _recorders = [];

    private FfmpegTool? _tool;
    private FfmpegCapture? _capture;
    private RecordingSession? _lastSession;
    private TimeSpan _lastDuration;
    private EditorWindow? _editor;
    private bool _syncingSource;
    private bool _syncingAudio;
    private PixelRect? _monitorRegion;

    private sealed record DeviceOption(string Name, string? Id);

    public MainWindow()
    {
        InitializeComponent();
        ShowActivated = !AppPaths.NoActivate;
        RestorePosition();
        SourceInitialized += (_, _) => NativeMethods.ExcludeFromCapture(this);
        Loaded += OnLoaded;
        Closing += OnClosing;
        _clock.Tick += (_, _) => OnClockTick();
        _frame.RegionChanged += SaveRegion;
        _frame.RegionChanged += SyncSourceBox;
    }

    /// <summary>Stellt die letzte Position nur wieder her, wenn sie noch auf einem Monitor liegt.</summary>
    private void RestorePosition()
    {
        if (_settings.MainWindowLeft is not { } left || _settings.MainWindowTop is not { } top)
            return;
        if (DxgiOutputs.Enumerate().Any(o => left >= o.Bounds.X && left < o.Bounds.Right && top >= o.Bounds.Y && top < o.Bounds.Bottom))
        {
            Left = left;
            Top = top;
        }
    }

    private void SavePosition()
    {
        if (WindowState != WindowState.Normal)
            return;
        _settings.MainWindowLeft = Left;
        _settings.MainWindowTop = Top;
        _settings.Save();
    }

    private void OnClockTick()
    {
        TimeLabel.Text = $"{_elapsed.Elapsed:mm\\:ss}";
        foreach (var recorder in _recorders)
            (recorder.Name == "system" ? SystemLevel : MicLevel).Value = recorder.TakePeak();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var outputs = DxgiOutputs.Enumerate();
        var saved = _settings.LastRegion is { } last && RegionResolver.Resolve(last, outputs) is not null ? last : (PixelRect?)null;
        var initial = saved is { } s && !outputs.Any(o => o.Bounds == s) ? s : DefaultRegion();

        // Vor dem Anzeigen hinsetzen, sonst blitzt der Rahmen kurz an der Standardposition auf.
        _frame.Left = initial.X;
        _frame.Top = initial.Y;
        _frame.Show();
        _frame.SetRegion(initial);
        if (saved is { } region)
            ApplyRegion(region);

        // Erst nach dem Setzen verbinden, sonst schriebe schon das Laden die Einstellungen zurück.
        MouseCheck.IsChecked = _settings.DrawMouse;
        MouseCheck.Checked += MouseCheck_Changed;
        MouseCheck.Unchecked += MouseCheck_Changed;
        RebuildSourceBox();
        SetupAudioControls();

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
        _frame.Topmost = true;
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
            _frame.Topmost = _editor is null;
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
        SourceBox.IsEnabled = PickWindowButton.IsEnabled = MouseCheck.IsEnabled =
            SystemAudioCheck.IsEnabled = SystemDeviceBox.IsEnabled = MicCheck.IsEnabled = MicDeviceBox.IsEnabled = enabled;

    private void SetupAudioControls()
    {
        SystemAudioCheck.IsChecked = _settings.RecordSystemAudio;
        MicCheck.IsChecked = _settings.RecordMicrophone;
        FillDevices(SystemDeviceBox, loopback: true, _settings.SystemAudioDevice);
        FillDevices(MicDeviceBox, loopback: false, _settings.MicrophoneDevice);

        foreach (var check in new[] { SystemAudioCheck, MicCheck })
        {
            check.Checked += (_, _) => SaveAudioChoice();
            check.Unchecked += (_, _) => SaveAudioChoice();
        }
        SystemDeviceBox.SelectionChanged += (_, _) => SaveAudioChoice();
        MicDeviceBox.SelectionChanged += (_, _) => SaveAudioChoice();
    }

    /// <summary>„Standardgerät“ folgt der Windows-Einstellung und ist deshalb immer der erste Eintrag.</summary>
    private void FillDevices(System.Windows.Controls.ComboBox box, bool loopback, string? selectedId)
    {
        var options = new List<DeviceOption> { new("Standardgerät", null) };
        try
        {
            options.AddRange(AudioDevices.Enumerate(loopback).Select(d => new DeviceOption(d.Name, d.Id)));
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // Ohne Audiodienst bleibt nur der Standardeintrag; beim Start kommt dann eine klare Meldung.
        }
        _syncingAudio = true;
        box.ItemsSource = options;
        box.SelectedItem = options.FirstOrDefault(o => o.Id == selectedId) ?? options[0];
        _syncingAudio = false;
    }

    /// <summary>Beim Öffnen neu einlesen, damit ein gerade angestecktes Gerät in der Liste steht.</summary>
    private void DeviceBox_DropDownOpened(object? sender, EventArgs e)
    {
        var box = (System.Windows.Controls.ComboBox)sender!;
        FillDevices(box, box == SystemDeviceBox, (box.SelectedItem as DeviceOption)?.Id);
    }

    private void SaveAudioChoice()
    {
        if (_syncingAudio)
            return;
        _settings.RecordSystemAudio = SystemAudioCheck.IsChecked == true;
        _settings.RecordMicrophone = MicCheck.IsChecked == true;
        _settings.SystemAudioDevice = (SystemDeviceBox.SelectedItem as DeviceOption)?.Id;
        _settings.MicrophoneDevice = (MicDeviceBox.SelectedItem as DeviceOption)?.Id;
        _settings.Save();
    }

    private async Task StartAudioAsync(RecordingSession session)
    {
        var requests = new List<AudioSourceRequest>();
        if (SystemAudioCheck.IsChecked == true)
            requests.Add(new AudioSourceRequest("system", true, _settings.SystemAudioDevice, session.SystemAudioPath));
        if (MicCheck.IsChecked == true)
            requests.Add(new AudioSourceRequest("mic", false, _settings.MicrophoneDevice, session.MicAudioPath));

        foreach (var request in requests)
        {
            var recorder = new WasapiTrackRecorder(request);
            _recorders.Add(recorder);
            await recorder.StartAsync();
        }
    }

    /// <summary>Beendet die Tonspuren und legt ihre Lage zum Bild in der Sitzung ab. Gibt Warnungen zurück.</summary>
    private string StopAudio(RecordingSession? session, double videoZero)
    {
        var tracks = _recorders.Select(r => r.Stop(videoZero)).ToList();
        _recorders.Clear();
        SystemLevel.Value = MicLevel.Value = 0;
        session?.SaveAudioTracks(tracks);
        return string.Join(" ", tracks.Select(t => t.Error).OfType<string>());
    }

    /// <summary>Editor mittig auf dem Monitor des Hauptfensters, nicht dort, wo gerade die Maus steht.</summary>
    private void CenterOnCurrentMonitor(Window window, double width, double height)
    {
        var scale = NativeMethods.DpiScale(this);
        var own = new PixelRect((int)(Left * scale), (int)(Top * scale), (int)(ActualWidth * scale), (int)(ActualHeight * scale));
        if (RegionResolver.Resolve(own, DxgiOutputs.Enumerate()) is not { } target)
            return;
        var monitor = target.Output.Bounds;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = monitor.X / scale + (monitor.Width / scale - width) / 2;
        window.Top = Math.Max(monitor.Y / scale, monitor.Y / scale + (monitor.Height / scale - height) / 2);
    }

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
        EditButton.IsEnabled = false;
        StatusLabel.Text = "Starte Aufnahme…";
        if (_editor is not null)
            await _editor.CloseAndWaitAsync();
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
            // Ton zuerst, damit er das erste Bild sicher einschließt. Der Überhang wird beim Export abgeschnitten.
            await StartAudioAsync(session);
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
            StopAudio(null, 0);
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
        StopAudio(null, 0);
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
            // Der Ton läuft etwas nach, damit das letzte Bild nicht ohne Ton bleibt.
            await Task.Delay(300);
            var warnings = StopAudio(_lastSession, capture.VideoZeroSeconds);
            EditButton.IsEnabled = true;
            StatusLabel.Text = warnings.Length > 0
                ? $"Aufnahme fertig ({_lastDuration:mm\\:ss}). Ton: {warnings}"
                : $"Aufnahme fertig ({_lastDuration:mm\\:ss}).";
            OpenEditor();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            StopAudio(null, 0);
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
            EditButton.IsEnabled = false;
    }

    private void Edit_Click(object sender, RoutedEventArgs e) => OpenEditor();

    private void OpenEditor()
    {
        if (_editor is not null)
        {
            _editor.Activate();
            return;
        }
        if (_tool is null || _lastSession is null)
            return;

        // Ohne Owner, sonst holt das Editorfenster das Hauptfenster mit nach vorn.
        var editor = new EditorWindow(_tool, _lastSession, _settings);
        CenterOnCurrentMonitor(editor, 720, 740);
        editor.ExportRunningChanged += running => UpdateRecordAfterEditor(!running);
        editor.Closed += (_, _) =>
        {
            _editor = null;
            _frame.Topmost = true;
            UpdateRecordAfterEditor(true);
        };
        _editor = editor;
        // Der Rahmen liegt nur vor und während einer Aufnahme über allem.
        _frame.Topmost = false;
        editor.Show();
    }

    /// <summary>Während eine neue Aufnahme startet oder läuft, darf das Editorfenster den Knopf nicht wieder freigeben.</summary>
    private void UpdateRecordAfterEditor(bool enabled)
    {
        if (_capture is null && SourceBox.IsEnabled)
            RecordButton.IsEnabled = enabled;
    }

    private async void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        SavePosition();
        if (_editor is { } editor)
        {
            // Erst alle Export-Prozesse beenden, sonst blieben sie und halbfertige Dateien zurück.
            e.Cancel = true;
            await editor.CloseAndWaitAsync();
            Close();
            return;
        }
        var capture = _capture;
        if (capture is not null)
        {
            // Erst sauber stoppen und dann schließen, sonst bliebe ffmpeg ohne Stopp-Befehl zurück.
            e.Cancel = true;
            _capture = null;
            _clock.Stop();
            StopAudio(null, 0);
            await capture.DisposeAsync();
            Close();
            return;
        }
        _frame.Close();
    }
}
