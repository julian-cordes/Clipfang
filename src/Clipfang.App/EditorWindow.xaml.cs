using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Clipfang.App.Interop;
using Clipfang.Core;
using Clipfang.Core.Audio;
using Clipfang.Core.Export;
using Microsoft.Win32;

namespace Clipfang.App;

/// <summary>Vorschau, Schnitt und Export einer Aufnahme.</summary>
public partial class EditorWindow : Window
{
    private sealed record Option<T>(string Label, T Value);

    private static readonly int[] FpsValues = [10, 12, 15, 20, 25, 30];
    private static readonly int?[] WidthValues = [null, 1280, 960, 640, 480, 320];

    private readonly FfmpegTool _tool;
    private readonly RecordingSession _session;
    private readonly AppSettings _settings;
    private readonly IReadOnlyList<AudioTrackInfo> _tracks;
    private readonly IReadOnlyList<MarkedClick> _clicks;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly DispatcherTimer _playTimer = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private readonly DispatcherTimer _estimateTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };

    private MediaInfo? _media;
    private bool _previewReady;
    private bool _playing;
    private bool _syncing;
    private bool _canClose;
    private string? _lastExport;
    private CancellationTokenSource? _estimateCts;
    private CancellationTokenSource? _exportCts;
    private Task _prepareTask = Task.CompletedTask;
    private Task _estimateTask = Task.CompletedTask;
    private Task _exportTask = Task.CompletedTask;
    private Task? _shutdown;

    /// <summary>Ein Export läuft oder ist beendet. Solange er läuft, darf keine neue Aufnahme starten.</summary>
    public event Action<bool>? ExportRunningChanged;

    public EditorWindow(FfmpegTool tool, RecordingSession session, AppSettings settings)
    {
        _tool = tool;
        _session = session;
        _settings = settings;
        _tracks = session.LoadAudioTracks().Where(t => t.Frames > 0).ToList();
        _clicks = session.LoadClicks();
        InitializeComponent();
        ShowActivated = !AppPaths.NoActivate;

        SourceInitialized += (_, _) => NativeMethods.ExcludeFromCapture(this);
        Loaded += (_, _) => _prepareTask = PrepareAsync();
        Closing += OnClosing;
        _playTimer.Tick += (_, _) => OnPlayTick();
        _estimateTimer.Tick += (_, _) => StartEstimate();
        FillChoices();
    }

    private void FillChoices()
    {
        FormatBox.ItemsSource = new[] { new Option<ExportFormat>("GIF", ExportFormat.Gif), new Option<ExportFormat>("MP4", ExportFormat.Mp4) };
        FpsBox.ItemsSource = FpsValues.Select(v => new Option<int>(v.ToString(), v)).ToArray();
        WidthBox.ItemsSource = WidthValues.Select(v => new Option<int?>(v is null ? "Original" : $"{v} px", v)).ToArray();
        QualityBox.ItemsSource = new[]
        {
            new Option<ExportQuality>("Hoch", ExportQuality.High),
            new Option<ExportQuality>("Mittel", ExportQuality.Medium),
            new Option<ExportQuality>("Niedrig", ExportQuality.Low),
        };

        Select(FormatBox, _settings.ExportFormat);
        Select(WidthBox, _settings.ExportMaxWidth);
        Select(QualityBox, _settings.ExportQuality);
        LoopCheck.IsChecked = _settings.GifLoop;
        MarkClicksCheck.IsChecked = _settings.MarkClicks;
        MarkClicksCheck.Visibility = _clicks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SetupAudio();
        ApplyFormatDefaults();

        // Erst nach dem Setzen verbinden, sonst schriebe schon das Laden die Einstellungen zurück.
        FormatBox.SelectionChanged += Format_Changed;
        FpsBox.SelectionChanged += Choice_Changed;
        WidthBox.SelectionChanged += Choice_Changed;
        QualityBox.SelectionChanged += Choice_Changed;
        LoopCheck.Checked += Choice_Changed;
        LoopCheck.Unchecked += Choice_Changed;
        MarkClicksCheck.Checked += Choice_Changed;
        MarkClicksCheck.Unchecked += Choice_Changed;
    }

    private bool HasTrack(string name) => _tracks.Any(t => t.Name == name);

    private void SetupAudio()
    {
        AudioPanel.Visibility = _tracks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SystemVolumeRow.Visibility = HasTrack("system") ? Visibility.Visible : Visibility.Collapsed;
        MicVolumeRow.Visibility = HasTrack("mic") ? Visibility.Visible : Visibility.Collapsed;
        SystemVolumeSlider.Value = _settings.SystemVolumePercent;
        MicVolumeSlider.Value = _settings.MicVolumePercent;
        OffsetSlider.Value = _settings.AudioShiftMs;
        UpdateAudioLabels();

        PreviewAudioCheck.Visibility = _tracks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        PreviewAudioCheck.IsChecked = _settings.PreviewAudio;
        Preview.IsMuted = !_settings.PreviewAudio;
        PreviewAudioCheck.Checked += PreviewAudio_Changed;
        PreviewAudioCheck.Unchecked += PreviewAudio_Changed;

        SystemVolumeSlider.ValueChanged += Audio_Changed;
        MicVolumeSlider.ValueChanged += Audio_Changed;
        OffsetSlider.ValueChanged += Audio_Changed;
    }

    private void UpdateAudioLabels()
    {
        SystemVolumeLabel.Text = $"{SystemVolumeSlider.Value:0} %";
        MicVolumeLabel.Text = $"{MicVolumeSlider.Value:0} %";
        OffsetLabel.Text = $"{OffsetSlider.Value:+0;-0;0} ms";
    }

    private void Audio_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        UpdateAudioLabels();
        _settings.SystemVolumePercent = (int)SystemVolumeSlider.Value;
        _settings.MicVolumePercent = (int)MicVolumeSlider.Value;
        _settings.AudioShiftMs = (int)OffsetSlider.Value;
        _settings.Save();
        ScheduleEstimate();
    }

    private void PreviewAudio_Changed(object sender, RoutedEventArgs e)
    {
        var on = PreviewAudioCheck.IsChecked == true;
        Preview.IsMuted = !on;
        _settings.PreviewAudio = on;
        _settings.Save();
    }

    private AudioSource SourceFor(AudioTrackInfo track, double volume) =>
        new(Path.Combine(_session.Directory, track.FileName), track.StartSeconds, volume);

    /// <summary>Tonspuren für den Export; eine Spur mit 0 % entfällt ganz.</summary>
    private AudioMix? CurrentAudio()
    {
        if (Selected<ExportFormat>(FormatBox) != ExportFormat.Mp4)
            return null;
        var sources = _tracks
            .Select(t => SourceFor(t, (t.Name == "system" ? SystemVolumeSlider.Value : MicVolumeSlider.Value) / 100))
            .Where(s => s.Volume > 0)
            .ToList();
        return sources.Count > 0 ? new AudioMix(sources, OffsetSlider.Value / 1000, _media!.Duration) : null;
    }

    /// <summary>Die Vorschau wird nur einmal erzeugt und enthält deshalb den Originalton ohne Regler-Einstellungen.</summary>
    private AudioMix? ProxyAudio(double duration) =>
        _tracks.Count > 0 ? new AudioMix(_tracks.Select(t => SourceFor(t, 1)).ToList(), 0, duration) : null;

    /// <summary>Ein unbekannter Wert aus den Einstellungen fällt auf den ersten Eintrag zurück.</summary>
    private static void Select<T>(ComboBox box, T value)
    {
        var items = (Option<T>[])box.ItemsSource;
        box.SelectedItem = items.FirstOrDefault(o => EqualityComparer<T>.Default.Equals(o.Value, value)) ?? items[0];
    }

    private static T Selected<T>(ComboBox box) => ((Option<T>)box.SelectedItem).Value;

    /// <summary>Bildrate und Endlos gibt es nur beim GIF, MP4 übernimmt die Bildrate des Masters.</summary>
    private void ApplyFormatDefaults()
    {
        var gif = Selected<ExportFormat>(FormatBox) == ExportFormat.Gif;
        _syncing = true;
        Select(FpsBox, _settings.GifFps);
        _syncing = false;
        FpsLabel.Visibility = FpsBox.Visibility = gif ? Visibility.Visible : Visibility.Collapsed;
        LoopCheck.IsEnabled = gif;
        AudioPanel.IsEnabled = !gif;
        var problems = string.Join(" ", _tracks.Select(t => t.Error).OfType<string>());
        AudioHint.Text = gif && _tracks.Count > 0 ? "GIF hat keinen Ton. Für Ton MP4 wählen." : problems;
        AudioHint.Visibility = AudioHint.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Format_Changed(object sender, SelectionChangedEventArgs e)
    {
        ApplyFormatDefaults();
        Choice_Changed(sender, e);
    }

    private void Choice_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncing)
            return;
        var choice = CurrentChoice();
        _settings.ExportFormat = choice.Format;
        if (choice.Format == ExportFormat.Gif)
            _settings.GifFps = choice.Fps;
        _settings.ExportMaxWidth = choice.MaxWidth;
        _settings.ExportQuality = choice.Quality;
        _settings.GifLoop = LoopCheck.IsChecked == true;
        _settings.MarkClicks = MarkClicksCheck.IsChecked == true;
        _settings.Save();
        ScheduleEstimate();
    }

    private ExportChoice CurrentChoice() => new(
        Selected<ExportFormat>(FormatBox),
        Selected<int>(FpsBox),
        Selected<int?>(WidthBox),
        Selected<ExportQuality>(QualityBox),
        LoopCheck.IsChecked == true);

    private ExportOptions CurrentOptions(string outputPath) =>
        CurrentChoice().ToOptions(_session.MasterPath, outputPath, StartSlider.Value, EndSlider.Value, _media!.Duration, CurrentAudio(),
            MarkClicksCheck.IsChecked == true ? new ClickMarks(_clicks, _media.Width, _media.Height) : null);

    private async Task PrepareAsync()
    {
        try
        {
            var media = await MediaProbe.ReadAsync(_tool, _session.MasterPath, _lifetime.Token);
            _media = media;
            SetupSliders(media.Duration);
            EditPanel.IsEnabled = ExportButton.IsEnabled = true;
            ScheduleEstimate();

            if (!File.Exists(_session.ProxyPath))
            {
                StatusLabel.Text = "Vorschau wird erstellt…";
                var (width, height) = ExportCommand.ProxySize(media.Width, media.Height);
                var progress = new Progress<TimeSpan>(done =>
                    StatusLabel.Text = $"Vorschau wird erstellt… {Math.Min(100, done.TotalSeconds / media.Duration * 100):0} %");
                var proxy = new ProxyOptions(_session.MasterPath, _session.ProxyPath, width, height) { Audio = ProxyAudio(media.Duration) };
                await Exporter.RunAsync(_tool, proxy, progress, _lifetime.Token);
            }

            Preview.Source = new Uri(_session.ProxyPath);
            Preview.Pause();
            StatusLabel.Text = $"Aufnahme: {media.Width} × {media.Height}, {Format(media.Duration)}.";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            StatusLabel.Text = ex.Message;
        }
    }

    private void SetupSliders(double duration)
    {
        _syncing = true;
        foreach (var slider in new[] { StartSlider, EndSlider, PositionSlider })
        {
            slider.Minimum = 0;
            slider.Maximum = duration;
            slider.TickFrequency = TrimRange.Frame;
            slider.SmallChange = TrimRange.Frame;
            slider.LargeChange = 1;
        }
        StartSlider.Value = 0;
        EndSlider.Value = duration;
        _syncing = false;

        StartSlider.ValueChanged += StartSlider_ValueChanged;
        EndSlider.ValueChanged += EndSlider_ValueChanged;
        PositionSlider.ValueChanged += PositionSlider_ValueChanged;
        UpdateTrimLabels();
    }

    private void StartSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing)
            return;
        var value = TrimRange.ClampStart(e.NewValue, EndSlider.Value);
        SetSlider(StartSlider, value);
        OnTrimChanged(value);
    }

    private void EndSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing)
            return;
        var value = TrimRange.ClampEnd(e.NewValue, StartSlider.Value, _media!.Duration);
        SetSlider(EndSlider, value);
        OnTrimChanged(value);
    }

    private void SetSlider(Slider slider, double value)
    {
        _syncing = true;
        slider.Value = value;
        _syncing = false;
    }

    private void OnTrimChanged(double seekTo)
    {
        UpdateTrimLabels();
        PausePreview();
        Seek(seekTo);
        ScheduleEstimate();
    }

    private void UpdateTrimLabels()
    {
        StartLabel.Text = Format(StartSlider.Value);
        EndLabel.Text = Format(EndSlider.Value);
    }

    private void PositionSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing)
            return;
        PausePreview();
        Seek(e.NewValue);
    }

    private void Seek(double seconds)
    {
        PositionLabel.Text = Format(seconds);
        if (_previewReady)
            Preview.Position = TimeSpan.FromSeconds(seconds);
        if (!PositionSlider.IsMouseCaptureWithin)
            SetSlider(PositionSlider, seconds);
    }

    private void Preview_MediaOpened(object sender, RoutedEventArgs e)
    {
        _previewReady = true;
        PlayButton.IsEnabled = PositionSlider.IsEnabled = true;
        Seek(StartSlider.Value);
    }

    private void Preview_MediaFailed(object? sender, ExceptionRoutedEventArgs e) =>
        StatusLabel.Text = "Die Vorschau lässt sich nicht abspielen. Schnitt und Export funktionieren trotzdem.";

    /// <summary>Spielt in einer Schleife innerhalb der Schnittgrenzen.</summary>
    private void Preview_MediaEnded(object sender, RoutedEventArgs e)
    {
        if (!_playing)
            return;
        Seek(StartSlider.Value);
        Preview.Play();
    }

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        if (_playing)
        {
            PausePreview();
            return;
        }
        var position = Preview.Position.TotalSeconds;
        if (position < StartSlider.Value || position >= EndSlider.Value - TrimRange.Frame)
            Seek(StartSlider.Value);
        Preview.Play();
        _playing = true;
        PlayButton.Content = "❚❚";
        _playTimer.Start();
    }

    private void PausePreview()
    {
        if (!_playing)
            return;
        Preview.Pause();
        _playing = false;
        PlayButton.Content = "▶";
        _playTimer.Stop();
    }

    private void OnPlayTick()
    {
        var position = Preview.Position.TotalSeconds;
        if (position >= EndSlider.Value)
        {
            Seek(StartSlider.Value);
            return;
        }
        PositionLabel.Text = Format(position);
        if (!PositionSlider.IsMouseCaptureWithin)
            SetSlider(PositionSlider, position);
    }

    private void ScheduleEstimate()
    {
        if (_media is null || _exportCts is not null)
            return;
        _estimateCts?.Cancel();
        EstimateLabel.Text = "Größe wird geschätzt…";
        _estimateTimer.Stop();
        _estimateTimer.Start();
    }

    private void StartEstimate()
    {
        _estimateTimer.Stop();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _estimateCts = cts;
        var placeholder = Path.Combine(_session.EstimateDirectory, "export" + CurrentChoice().Extension);
        _estimateTask = EstimateAsync(_estimateTask, CurrentOptions(placeholder), cts);
    }

    /// <summary>Wartet auf die vorige Schätzung, weil beide denselben Probenordner benutzen.</summary>
    private async Task EstimateAsync(Task previous, ExportOptions options, CancellationTokenSource cts)
    {
        try
        {
            await previous;
            var bytes = await SizeEstimator.EstimateAsync(_tool, options, _media!.Duration, _session.EstimateDirectory, cts.Token);
            EstimateLabel.Text = $"Geschätzte Größe: ca. {FormatSize(bytes)}";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            EstimateLabel.Text = "Die Größe ließ sich nicht schätzen.";
        }
        finally
        {
            if (ReferenceEquals(_estimateCts, cts))
                _estimateCts = null;
            cts.Dispose();
        }
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_media is null || AskTarget(CurrentChoice()) is not { } path)
            return;
        _exportTask = ExportAsync(CurrentOptions(path));
    }

    private string? AskTarget(ExportChoice choice)
    {
        var folder = AppPaths.ExportFolder;
        Directory.CreateDirectory(folder);
        var dialog = new SaveFileDialog
        {
            Filter = choice.Format == ExportFormat.Gif ? "GIF-Datei|*.gif" : "MP4-Video|*.mp4",
            DefaultExt = choice.Extension,
            FileName = $"Aufnahme {DateTime.Now:yyyy-MM-dd HH-mm-ss}{choice.Extension}",
            InitialDirectory = folder,
            // Sonst wandert der Arbeitsordner des Prozesses in den gewählten Ordner.
            RestoreDirectory = true,
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private async Task ExportAsync(ExportOptions options)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _exportCts = cts;
        _estimateTimer.Stop();
        _estimateCts?.Cancel();
        PausePreview();
        SetExporting(true);

        // GIF: Der Palettendurchgang meldet keinen Fortschritt, bis zum zweiten Durchgang läuft der Balken unbestimmt.
        ExportProgress.IsIndeterminate = true;
        ExportProgress.Value = 0;
        ProgressLabel.Text = options is GifOptions ? "Farbpalette wird berechnet…" : "Export startet…";
        var total = options.OutputDuration(_media!.Duration);
        var progress = new Progress<TimeSpan>(done =>
        {
            if (done <= TimeSpan.Zero)
                return;
            var percent = Math.Min(100, done.TotalSeconds / total * 100);
            ExportProgress.IsIndeterminate = false;
            ExportProgress.Value = percent;
            ProgressLabel.Text = $"{percent:0} %";
        });

        try
        {
            StatusLabel.Text = "Exportiere…";
            await Exporter.RunAsync(_tool, options, progress, cts.Token);
            _lastExport = options.OutputPath;
            _session.MarkExported();
            ShowFileButton.Visibility = Visibility.Visible;
            var saved = $"{Path.GetFileName(options.OutputPath)} ({FormatSize(new FileInfo(options.OutputPath).Length)})";
            StatusLabel.Text = $"Gespeichert: {saved}";
            ShowDoneBanner(saved);
        }
        catch (OperationCanceledException)
        {
            StatusLabel.Text = "Export abgebrochen.";
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            StatusLabel.Text = ex.Message;
        }
        finally
        {
            _exportCts = null;
            cts.Dispose();
            SetExporting(false);
            // Der Export hat eine laufende Schätzung abgebrochen.
            if (!_lifetime.IsCancellationRequested)
                ScheduleEstimate();
        }
    }

    private void SetExporting(bool exporting)
    {
        EditPanel.IsEnabled = ExportButton.IsEnabled = !exporting;
        ProgressArea.Visibility = exporting ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.Visibility = exporting ? Visibility.Visible : Visibility.Collapsed;
        if (exporting)
        {
            ShowFileButton.Visibility = Visibility.Collapsed;
            HideDoneBanner();
        }
        ExportRunningChanged?.Invoke(exporting);
    }

    /// <summary>Blendet die Erfolgsmeldung über der Vorschau ein und nach einigen Sekunden wieder aus.</summary>
    private void ShowDoneBanner(string file)
    {
        DoneFileLabel.Text = file;
        DoneBanner.Visibility = Visibility.Visible;
        var fade = new DoubleAnimationUsingKeyFrames();
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(150))));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(4))));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(4.6))));
        fade.Completed += (_, _) => { if (DoneBanner.Opacity == 0) DoneBanner.Visibility = Visibility.Collapsed; };
        DoneBanner.BeginAnimation(OpacityProperty, fade);
    }

    private void HideDoneBanner()
    {
        DoneBanner.BeginAnimation(OpacityProperty, null);
        DoneBanner.Visibility = Visibility.Collapsed;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => _exportCts?.Cancel();

    private void ShowFile_Click(object sender, RoutedEventArgs e)
    {
        if (_lastExport is not null)
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"/select,\"{_lastExport}\"") { UseShellExecute = true });
    }

    /// <summary>Bricht alle laufenden ffmpeg-Prozesse ab und schließt erst danach, damit keine halben Dateien bleiben.</summary>
    public Task CloseAndWaitAsync() => _shutdown ??= ShutdownAsync();

    private async Task ShutdownAsync()
    {
        // Close() ist innerhalb von Closing verboten, und ohne laufende Arbeit endet das Warten unten sofort.
        await Task.Yield();
        _estimateTimer.Stop();
        _playTimer.Stop();
        _lifetime.Cancel();
        try
        {
            await Task.WhenAll(_prepareTask, _estimateTask, _exportTask);
        }
        catch (Exception ex)
        {
            // Das Fenster muss trotzdem schließen, sonst bliebe es für immer offen.
            ErrorLog.Write(ex);
        }
        // Sonst bleibt proxy.mp4 gesperrt.
        Preview.Stop();
        Preview.Close();
        Preview.Source = null;
        _canClose = true;
        Close();
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_canClose)
            return;
        e.Cancel = true;
        _ = CloseAndWaitAsync();
    }

    private static string Format(double seconds) => TimeText.Precise(TimeSpan.FromSeconds(seconds));

    private static string FormatSize(long bytes) =>
        bytes >= 1024 * 1024 ? $"{bytes / 1024.0 / 1024.0:0.0} MB" : $"{bytes / 1024.0:0} KB";
}
