using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GifCreator.App.Interop;
using GifCreator.Core;
using GifCreator.Core.Audio;
using GifCreator.Core.Capture;
using GifCreator.Core.Export;

namespace GifCreator.App;

public partial class MainWindow : Window
{
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly RegionFrameWindow _frame = new();
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly Stopwatch _elapsed = new();
    private readonly List<WasapiTrackRecorder> _recorders = [];

    private FfmpegTool? _tool;
    private const int CountdownSeconds = 3;
    private const string DefaultStatus = "Rahmen platzieren und aufnehmen.";
    private const string WaitBeforeCloseText = "Die Aufnahme wird gerade gestartet oder abgeschlossen. Bitte einen Moment warten und dann schließen.";

    private readonly List<RecordedSegment> _segments = [];
    private RecorderState _state = RecorderState.Idle;
    private GlobalHotkeys? _hotkeys;
    private MouseClickRecorder? _clicks;
    private int _diskCheckTicks;
    private CancellationTokenSource? _countdownCts;
    private CaptureTarget? _target;
    private MasterEncoder _encoder;
    private RecordingSession? _recordingSession;
    private bool _pickingWindow;
    private bool _exportRunning;
    private bool _hasRecording;
    private FfmpegCapture? _capture;
    private RecordingSession? _lastSession;
    private SessionLock? _recordingLock;
    private SessionLock? _lastSessionLock;
    private PendingMerge? _pendingMerge;
    private SessionLock? _pendingLock;
    private bool _closeConfirmed;
    private bool _askingClose;
    private TimeSpan _lastDuration;
    private EditorWindow? _editor;
    private bool _syncingSource;
    private bool _syncingAudio;
    private PixelRect? _monitorRegion;

    private sealed record DeviceOption(string Name, string? Id);

    /// <summary>Alles, was das Zusammenfügen einer Aufnahme braucht. Scheitert es, lässt es sich damit wiederholen.</summary>
    private sealed record PendingMerge(
        RecordingSession Session,
        IReadOnlyList<RecordedSegment> Segments,
        IReadOnlyList<AudioTrackInfo> Tracks,
        IReadOnlyList<RawClick> Clicks,
        PixelRect Region,
        string? Warning,
        bool EndedInPause);

    /// <summary>Eine Aufnahme läuft oder wird gerade abgeschlossen.</summary>
    public bool IsRecordingActive => _state != RecorderState.Idle;

    public MainWindow()
    {
        InitializeComponent();
        ShowActivated = !AppPaths.NoActivate;
        RestorePosition();
        SourceInitialized += (_, _) =>
        {
            NativeMethods.ExcludeFromCapture(this);
            NativeMethods.MoveOntoPrimaryIfOffScreen(this);
        };
        Loaded += OnLoaded;
        Closing += OnClosing;
        _clock.Tick += (_, _) => OnClockTick();
        _frame.RegionChanged += SaveRegion;
        _frame.RegionChanged += SyncSourceBox;
    }

    /// <summary>Stellt die letzte Position wieder her. Liegt sie auf keinem Monitor mehr, korrigiert SourceInitialized das.</summary>
    private void RestorePosition()
    {
        if (_settings.MainWindowLeft is not { } left || _settings.MainWindowTop is not { } top)
            return;
        Left = left;
        Top = top;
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
        TimeLabel.Text = TimeText.Clock(_elapsed.Elapsed);
        RefreshFrameStatus();
        foreach (var recorder in _recorders)
            (recorder.Name == "system" ? SystemLevel : MicLevel).Value = recorder.TakePeak();

        // Alle 5 Sekunden reicht: Selbst verlustfreies Full HD füllt 1 GB nicht in dieser Zeit.
        if (_state == RecorderState.Recording && ++_diskCheckTicks >= 50)
        {
            _diskCheckTicks = 0;
            if (Housekeeping.FreeBytes(AppPaths.DataRoot) is { } free && Housekeeping.MustStopRecording(free, MergeBytesSoFar()))
                _ = RunSafelyAsync(() => FinishRecordingAsync("Der Speicherplatz wurde knapp, die Aufnahme wurde deshalb beendet."));
        }
    }

    /// <summary>Platz fürs Zusammenfügen. Ohne Pause gibt es nur einen Abschnitt, der einfach umbenannt wird.</summary>
    private long MergeBytesSoFar()
    {
        if (_segments.Count == 0 || _recordingSession is not { } session)
            return 0;
        return SegmentMerger.MergeBytesNeeded(_segments.Select(s => s.Path)
            .Append(session.SegmentPath(_segments.Count))
            .Append(session.SystemAudioPath)
            .Append(session.MicAudioPath));
    }

    /// <summary>Beobachtet eine Hintergrundaufgabe. Ohne das verschwände jeder Fehler darin, und der Zustand bliebe hängen.</summary>
    private async Task RunSafelyAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            ErrorLog.Write(ex);
            ShowUnexpectedError(ex);
        }
    }

    /// <summary>Meldet den Fehler. Läuft keine Aufnahme mehr, geht die App zurück in den Ruhezustand.</summary>
    public void ShowUnexpectedError(Exception error)
    {
        if (_capture is null && _state != RecorderState.Idle)
        {
            StopAudio(0);
            LeaveRecording();
        }
        StatusLabel.Text = $"Unerwarteter Fehler: {error.Message}";
    }

    /// <summary>Hängt einen Hinweis beim Start an, statt schon stehende Meldungen zu überschreiben.</summary>
    private void AddStartupNotice(string notice)
    {
        if (_state == RecorderState.Idle)
            StatusLabel.Text = StatusLabel.Text == DefaultStatus ? notice : $"{StatusLabel.Text} {notice}";
    }

    private async Task WarnAboutMissingFiltersAsync()
    {
        if (_tool is null)
            return;
        if (await _tool.FindMissingFiltersAsync() is { Count: > 0 } missing)
            AddStartupNotice($"Diesem ffmpeg fehlen benötigte Filter: {string.Join(", ", missing)}. Bitte aktualisieren (winget install Gyan.FFmpeg).");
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
        SetupHotkeyBoxes();
        // Hier und nicht in SourceInitialized: Mit SizeToContent kommt Loaded zuerst.
        _hotkeys = new GlobalHotkeys(this, OnHotkey);
        RegisterHotkeys();

        _tool = FfmpegTool.Locate(_settings.FfmpegPath);
        if (_tool is null)
            StatusLabel.Text = "ffmpeg oder ffprobe nicht gefunden. Bitte installieren (winget install Gyan.FFmpeg) und die App neu starten.";
        UpdateControls();
        _ = RunSafelyAsync(CleanUpSessionsAsync);
        _ = RunSafelyAsync(WarnAboutMissingFiltersAsync);
    }

    private async Task CleanUpSessionsAsync()
    {
        var keepDays = _settings.KeepSessionDays;
        var result = await Task.Run(() => Housekeeping.DeleteExpiredSessions(AppPaths.SessionsRoot, DateTime.UtcNow, keepDays));
        if (Housekeeping.CleanupNotice(result) is { } notice)
            AddStartupNotice(notice);
    }

    /// <summary>Alle Knöpfe folgen dem Aufnahmezustand. Diese Stelle ist die einzige, die sie schaltet.</summary>
    private void UpdateControls()
    {
        var idle = _state == RecorderState.Idle;
        // Solange eine Aufnahme aufs Zusammenfügen wartet, würde eine neue sie verdrängen.
        RecordButton.IsEnabled = idle && !_pickingWindow && !_exportRunning && _tool is not null && _pendingMerge is null;
        StopButton.IsEnabled = _state is RecorderState.Countdown or RecorderState.Recording or RecorderState.Paused;
        PauseButton.IsEnabled = _state is RecorderState.Recording or RecorderState.Paused;
        PauseButton.Content = _state == RecorderState.Paused ? "▶ Weiter" : "❚❚ Pause";
        EditButton.IsEnabled = idle && !_pickingWindow && (_hasRecording || _pendingMerge is not null);
        SourceBox.IsEnabled = PickWindowButton.IsEnabled = MouseCheck.IsEnabled =
            SystemAudioCheck.IsEnabled = SystemDeviceBox.IsEnabled = MicCheck.IsEnabled = MicDeviceBox.IsEnabled =
            StartStopHotkeyBox.IsEnabled = PauseHotkeyBox.IsEnabled = idle && !_pickingWindow;
    }

    private void SetState(RecorderState state)
    {
        _state = state;
        UpdateControls();
        if (state is RecorderState.Recording or RecorderState.Paused)
            RefreshFrameStatus();
    }

    private void RefreshFrameStatus()
    {
        var time = TimeText.Clock(_elapsed.Elapsed);
        var paused = _state == RecorderState.Paused;
        _frame.SetRecordingStatus(paused ? $"❚❚ Pause  {time}" : $"● {time}", paused);
    }

    private static string KeyName(int virtualKey)
    {
        var key = KeyInterop.KeyFromVirtualKey(virtualKey);
        return key is >= Key.D0 and <= Key.D9 ? (key - Key.D0).ToString() : key.ToString();
    }

    private void SetupHotkeyBoxes()
    {
        StartStopHotkeyBox.Text = _settings.StartStopHotkey.Describe(KeyName);
        PauseHotkeyBox.Text = _settings.PauseHotkey.Describe(KeyName);
        foreach (var box in new[] { StartStopHotkeyBox, PauseHotkeyBox })
        {
            box.PreviewKeyDown += HotkeyBox_PreviewKeyDown;
            // Solange ein Feld den Fokus hat, darf die alte Kombination nicht auslösen.
            box.GotKeyboardFocus += (_, _) =>
            {
                _hotkeys?.Unregister(GlobalHotkeys.StartStop);
                _hotkeys?.Unregister(GlobalHotkeys.Pause);
            };
            box.LostKeyboardFocus += (_, _) => RegisterHotkeys();
        }
    }

    private void RegisterHotkeys()
    {
        if (_hotkeys is null)
            return;
        var failed = new List<string>();
        if (!_hotkeys.Register(GlobalHotkeys.StartStop, _settings.StartStopHotkey))
            failed.Add(_settings.StartStopHotkey.Describe(KeyName));
        if (!_hotkeys.Register(GlobalHotkeys.Pause, _settings.PauseHotkey))
            failed.Add(_settings.PauseHotkey.Describe(KeyName));
        if (failed.Count > 0)
            StatusLabel.Text = $"Tastenkürzel nicht verfügbar, vermutlich von einem anderen Programm belegt: {string.Join(", ", failed)}. Die Knöpfe funktionieren weiter.";
    }

    private void HotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Tab)
            return;
        e.Handled = true;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin)
            return;

        var binding = new HotkeyBinding((int)Keyboard.Modifiers, KeyInterop.VirtualKeyFromKey(key));
        var box = (TextBox)sender;
        var other = box == StartStopHotkeyBox ? _settings.PauseHotkey : _settings.StartStopHotkey;
        if (!binding.IsValid)
        {
            StatusLabel.Text = "Bitte eine Kombination mit Strg, Umschalt, Alt oder Win wählen, oder eine F-Taste.";
            return;
        }
        if (binding == other)
        {
            StatusLabel.Text = "Diese Kombination ist schon vergeben.";
            return;
        }

        if (box == StartStopHotkeyBox)
            _settings.StartStopHotkey = binding;
        else
            _settings.PauseHotkey = binding;
        _settings.Save();
        box.Text = binding.Describe(KeyName);
        StatusLabel.Text = $"Tastenkürzel gesetzt: {box.Text}.";
        Keyboard.ClearFocus();
    }

    private void OnHotkey(int id)
    {
        switch (id)
        {
            case GlobalHotkeys.StartStop:
                Execute(RecordingFlow.OnStartStop(_state));
                break;
            case GlobalHotkeys.Pause:
                Execute(RecordingFlow.OnPause(_state));
                break;
            case GlobalHotkeys.Escape:
                _countdownCts?.Cancel();
                break;
        }
    }

    private void Execute(RecorderAction action)
    {
        switch (action)
        {
            case RecorderAction.BeginCountdown when RecordButton.IsEnabled:
                _ = RunSafelyAsync(BeginRecordingAsync);
                break;
            case RecorderAction.CancelCountdown:
                _countdownCts?.Cancel();
                break;
            case RecorderAction.Stop:
                _ = RunSafelyAsync(() => FinishRecordingAsync(null));
                break;
            case RecorderAction.Pause:
                _ = RunSafelyAsync(PauseAsync);
                break;
            case RecorderAction.Resume:
                _ = RunSafelyAsync(ResumeAsync);
                break;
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
        _pickingWindow = true;
        UpdateControls();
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
            _pickingWindow = false;
            UpdateControls();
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

    private List<AudioTrackInfo> StopAudio(double videoZero)
    {
        var tracks = _recorders.Select(r => r.Stop(videoZero)).ToList();
        _recorders.Clear();
        SystemLevel.Value = MicLevel.Value = 0;
        return tracks;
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

    private void Record_Click(object sender, RoutedEventArgs e) => Execute(RecordingFlow.OnStartStop(_state));

    private void Stop_Click(object sender, RoutedEventArgs e) => Execute(RecordingFlow.OnStartStop(_state));

    private void Pause_Click(object sender, RoutedEventArgs e) => Execute(RecordingFlow.OnPause(_state));

    private async Task BeginRecordingAsync()
    {
        var target = RegionResolver.Resolve(CurrentRegion, DxgiOutputs.Enumerate());
        if (target is null)
        {
            StatusLabel.Text = "Der Bereich liegt nicht ausreichend auf einem Monitor.";
            return;
        }

        var disk = Housekeeping.FreeBytes(AppPaths.DataRoot) is { } free ? Housekeeping.Classify(free) : DiskState.Ok;
        if (disk == DiskState.Critical)
        {
            StatusLabel.Text = "Auf dem Laufwerk der Aufnahmen ist weniger als 1 GB frei. Bitte erst Platz schaffen.";
            return;
        }

        SetState(RecorderState.Countdown);
        StatusLabel.Text = "Countdown läuft. Esc bricht ab.";
        if (_editor is not null)
            await _editor.CloseAndWaitAsync();
        _frame.SetRecording(true);
        SaveRegion();

        // Läuft schon während des Countdowns, damit nach der „1“ möglichst wenig Zeit vergeht.
        var region = target.MonitorRelative;
        var probe = EncoderProbe.FindAsync(_tool!, region.Width, region.Height);
        if (!await RunCountdownAsync(target))
        {
            LeaveRecording();
            StatusLabel.Text = "Countdown abgebrochen.";
            return;
        }

        SetState(RecorderState.Starting);
        StatusLabel.Text = "Starte Aufnahme…";
        try
        {
            _encoder = await probe;
            _target = target;
            _recordingSession = RecordingSession.Create();
            _recordingLock = new SessionLock(_recordingSession);
            _segments.Clear();
            // Ton zuerst, damit er das erste Bild sicher einschließt. Der Überhang wird beim Export abgeschnitten.
            await StartAudioAsync(_recordingSession);
            _clicks = new MouseClickRecorder();
            var clicksTracked = _clicks.Start();
            await StartSegmentAsync();

            _elapsed.Restart();
            _clock.Start();
            SetState(RecorderState.Recording);
            StatusLabel.Text = target.WasClipped
                ? $"Aufnahme läuft ({region.Width} × {region.Height}, auf einen Monitor begrenzt)."
                : $"Aufnahme läuft ({region.Width} × {region.Height}, {_encoder}).";
            if (disk == DiskState.Low)
                StatusLabel.Text += " Achtung: Der Speicherplatz wird knapp.";
            if (!clicksTracked)
                StatusLabel.Text += " Mausklicks werden nicht erfasst.";
            if (NativeMethods.CaptureExclusionFailed)
                StatusLabel.Text += " Achtung: Fenster dieser App können in der Aufnahme erscheinen.";
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            StopAudio(0);
            LeaveRecording();
            StatusLabel.Text = $"Aufnahme konnte nicht starten: {ex.Message}";
        }
    }

    private async Task<bool> RunCountdownAsync(CaptureTarget target)
    {
        using var cts = new CancellationTokenSource();
        _countdownCts = cts;
        _hotkeys?.RegisterEscape();
        try
        {
            var area = target.DesktopRegion;
            var window = new CountdownWindow(area.X + area.Width / 2, area.Y + area.Height / 2);
            return await window.RunAsync(CountdownSeconds, cts.Token);
        }
        finally
        {
            _hotkeys?.Unregister(GlobalHotkeys.Escape);
            _countdownCts = null;
        }
    }

    /// <summary>Startet ffmpeg für den nächsten Abschnitt und kehrt nach dem ersten Bild zurück.</summary>
    private async Task StartSegmentAsync()
    {
        var path = _recordingSession!.SegmentPath(_segments.Count);
        var capture = new FfmpegCapture(_tool!, new CaptureRequest(_target!, _encoder, path, DrawMouse: _settings.DrawMouse));
        capture.Faulted += OnCaptureFaulted;
        try
        {
            await capture.StartAsync();
        }
        catch
        {
            await capture.DisposeAsync();
            throw;
        }
        _capture = capture;
        // Starb ffmpeg zwischen dem ersten Bild und hier, kam sein Fehlerereignis zu früh und wurde verworfen.
        if (capture.HasEnded)
        {
            _capture = null;
            await capture.DisposeAsync();
            throw new InvalidOperationException("ffmpeg wurde direkt nach dem Start beendet.");
        }
    }

    private async Task StopSegmentAsync()
    {
        var capture = _capture;
        if (capture is null)
            return;
        _capture = null;
        var path = _recordingSession!.SegmentPath(_segments.Count);
        try
        {
            await capture.StopAsync();
            _segments.Add(new RecordedSegment(path, capture.VideoZeroSeconds));
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            // Auch ein hart beendeter Abschnitt lässt sich beim Zusammenfügen meist noch retten.
            if (new FileInfo(path) is { Exists: true, Length: > 0 })
                _segments.Add(new RecordedSegment(path, capture.VideoZeroSeconds));
            throw;
        }
        finally
        {
            await capture.DisposeAsync();
        }
    }

    private async Task PauseAsync()
    {
        SetState(RecorderState.Pausing);
        _elapsed.Stop();
        try
        {
            await StopSegmentAsync();
            SetState(RecorderState.Paused);
            StatusLabel.Text = _recorders.Count > 0
                ? "Pausiert. Der Ton läuft weiter und wird beim Stopp herausgeschnitten."
                : "Pausiert.";
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            await FinishRecordingAsync(ex.Message);
        }
    }

    private async Task ResumeAsync()
    {
        SetState(RecorderState.Resuming);
        StatusLabel.Text = "Setze fort…";
        try
        {
            await StartSegmentAsync();
            _elapsed.Start();
            SetState(RecorderState.Recording);
            StatusLabel.Text = "Aufnahme läuft.";
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            await FinishRecordingAsync($"Fortsetzen fehlgeschlagen: {ex.Message}");
        }
    }

    /// <summary>Beendet die Aufnahme, fügt die Abschnitte zusammen und öffnet den Editor.</summary>
    private async Task FinishRecordingAsync(string? warning)
    {
        SetState(RecorderState.Stopping);
        StatusLabel.Text = "Beende Aufnahme…";
        _clock.Stop();
        _elapsed.Stop();
        _lastDuration = _elapsed.Elapsed;
        var session = _recordingSession!;
        // Ohne laufenden Abschnitt kam der Stopp aus der Pause, der Ton danach gehört nicht zur Aufnahme.
        var endedInPause = _capture is null;

        PendingMerge job;
        try
        {
            try
            {
                await StopSegmentAsync();
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException)
            {
                // Die übrigen Abschnitte sind gut, die Aufnahme wird trotzdem fertig.
                warning = warning is null ? ex.Message : $"{warning} {ex.Message}";
            }
            // Der Ton läuft etwas nach, damit das letzte Bild nicht ohne Ton bleibt.
            await Task.Delay(300);
            var tracks = StopAudio(_segments.FirstOrDefault()?.VideoZeroSeconds ?? 0);
            if (_segments.Count == 0)
                throw new InvalidOperationException(warning ?? "Es wurde kein Bild aufgenommen.");
            job = new PendingMerge(session, _segments.ToList(), tracks, (_clicks?.Stop() ?? []).ToList(), _target!.DesktopRegion, warning, endedInPause);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            StopAudio(0);
            LeaveRecording();
            StatusLabel.Text = ex.Message;
            return;
        }
        await CompleteMergeAsync(job);
    }

    /// <summary>Fügt zusammen und öffnet den Editor. Bei einem Fehler bleibt die Aufnahme über „Bearbeiten“ erreichbar.</summary>
    private async Task CompleteMergeAsync(PendingMerge job)
    {
        try
        {
            if (job.Segments.Count > 1)
                StatusLabel.Text = "Füge Abschnitte zusammen…";
            var merged = await SegmentMerger.MergeAsync(_tool!, job.Session, job.Segments, job.Tracks, job.EndedInPause);

            var problems = new List<string?> { job.Warning };
            problems.AddRange(merged.Tracks.Select(t => t.Error));
            try
            {
                job.Session.SaveAudioTracks(merged.Tracks);
                job.Session.SaveClicks(ClickOverlay.ToMaster(job.Clicks, merged.Timing, job.Region));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problems.Add($"Ton und Klicks ließen sich nicht speichern: {ex.Message}");
            }

            // Erst hier tauschen: Scheitert eine neue Aufnahme, bleibt die vorige Sitzung nutzbar und gesperrt.
            _lastSessionLock?.Dispose();
            _lastSessionLock = _recordingLock;
            _recordingLock = null;
            _pendingLock?.Dispose();
            _pendingLock = null;
            _pendingMerge = null;
            _lastSession = job.Session;
            _hasRecording = true;
            var hints = string.Join(" ", problems.OfType<string>());
            LeaveRecording();
            StatusLabel.Text = hints.Length > 0
                ? $"Aufnahme fertig ({TimeText.Clock(_lastDuration)}). Hinweis: {hints}"
                : $"Aufnahme fertig ({TimeText.Clock(_lastDuration)}).";
            OpenEditor();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            _pendingLock?.Dispose();
            _pendingLock = _recordingLock;
            _recordingLock = null;
            _pendingMerge = job;
            LeaveRecording();
            var reason = job.Warning is null ? ex.Message : $"{job.Warning} {ex.Message}";
            StatusLabel.Text = $"{reason} Die Aufnahme ist noch da: Speicher freigeben und auf „Bearbeiten“ klicken.";
        }
    }

    private async Task RetryMergeAsync(PendingMerge job)
    {
        _recordingLock = _pendingLock;
        _pendingLock = null;
        _pendingMerge = null;
        SetState(RecorderState.Stopping);
        await CompleteMergeAsync(job);
    }

    private void LeaveRecording()
    {
        _clicks?.Dispose();
        _clicks = null;
        _recordingLock?.Dispose();
        _recordingLock = null;
        _frame.SetRecordingStatus(null, false);
        _frame.SetRecording(false);
        SetState(RecorderState.Idle);
    }

    /// <summary>
    /// ffmpeg ist unerwartet beendet worden. Was bis dahin aufgenommen wurde, bleibt erhalten.
    /// BeginInvoke und nicht Invoke: Process löst Exited unter seiner eigenen Sperre aus, und Dispose wartet auf dieselbe.
    /// </summary>
    private void OnCaptureFaulted(string message) => Dispatcher.BeginInvoke(() =>
    {
        var capture = _capture;
        if (capture is null)
            return;
        _capture = null;

        var path = _recordingSession!.SegmentPath(_segments.Count);
        if (new FileInfo(path) is { Exists: true, Length: > 0 })
            _segments.Add(new RecordedSegment(path, capture.VideoZeroSeconds));
        _ = capture.DisposeAsync();
        _ = RunSafelyAsync(() => FinishRecordingAsync(message));
    });

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingMerge is { } job)
            _ = RunSafelyAsync(() => RetryMergeAsync(job));
        else
            OpenEditor();
    }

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
        editor.ExportRunningChanged += running =>
        {
            _exportRunning = running;
            UpdateControls();
        };
        editor.Closed += (_, _) =>
        {
            _editor = null;
            _exportRunning = false;
            _frame.Topmost = true;
            UpdateControls();
        };
        _editor = editor;
        // Der Rahmen liegt nur vor und während einer Aufnahme über allem.
        _frame.Topmost = false;
        editor.Show();
    }

    /// <summary>Später aufgerufen, weil Close innerhalb von Closing verboten ist. Während des Dialogs kann die Aufnahme enden.</summary>
    private void AskBeforeClosing()
    {
        if (_askingClose)
            return;
        _askingClose = true;
        // Ein Dialog bleibt mit seinem minimierten Besitzer verborgen, die App wirkte dann eingefroren.
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        var confirmed = new ConfirmCloseWindow(this).ShowDialog() == true;
        _askingClose = false;
        if (!confirmed)
            return;
        if (RecordingFlow.OnClose(_state) == CloseAction.Wait)
        {
            StatusLabel.Text = WaitBeforeCloseText;
            return;
        }
        _closeConfirmed = true;
        Close();
    }

    private async void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_closeConfirmed)
        {
            switch (RecordingFlow.OnClose(_state))
            {
                case CloseAction.Wait:
                    e.Cancel = true;
                    StatusLabel.Text = WaitBeforeCloseText;
                    return;
                case CloseAction.Ask:
                    e.Cancel = true;
                    _ = Dispatcher.BeginInvoke(AskBeforeClosing);
                    return;
            }
        }
        SavePosition();
        _countdownCts?.Cancel();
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
            StopAudio(0);
            await capture.DisposeAsync();
            // Der Abschnitt ist gestoppt, die Rückfrage ist beantwortet oder gar nicht nötig.
            _closeConfirmed = true;
            Close();
            return;
        }
        // Auch während einer Pause laufen die Tonspuren und der Maus-Hook noch.
        StopAudio(0);
        _clicks?.Dispose();
        _hotkeys?.Dispose();
        _frame.CloseForExit();
    }
}
