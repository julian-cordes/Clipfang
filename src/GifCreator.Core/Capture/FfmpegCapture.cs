using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace GifCreator.Core.Capture;

public interface ICaptureSource : IAsyncDisposable
{
    /// <summary>Wird ausgelöst, wenn die Aufnahme ohne Stopp-Befehl endet.</summary>
    event Action<string>? Faulted;

    /// <summary>Kehrt zurück, sobald das erste Bild angekommen ist.</summary>
    Task StartAsync(CancellationToken ct = default);

    Task StopAsync();
}

/// <summary>Nimmt über einen ffmpeg-Prozess mit ddagrab auf.</summary>
public sealed partial class FfmpegCapture(FfmpegTool tool, CaptureRequest request) : ICaptureSource
{
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(10);

    // „No such filter“ nennt als einzige Zeile, was fehlt.
    private static readonly string[] ErrorMarkers = ["rror", "ailed", "No such", "not found", "Invalid", "Unknown"];

    private readonly TaskCompletionSource _firstFrame = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Queue<string> _errorTail = new();
    private Process? _process;
    private volatile bool _stopping;
    private long _frames;
    private double _videoZero = double.MaxValue;

    public event Action<string>? Faulted;

    public long SourceFrames => Interlocked.Read(ref _frames);

    public bool HasEnded => _process is { HasExited: true };

    /// <summary>Zeitpunkt des ersten Bildes auf der Systemuhr (QPC, in Sekunden).</summary>
    public double VideoZeroSeconds => Volatile.Read(ref _videoZero);

    public async Task StartAsync(CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(tool.FfmpegPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in CaptureCommand.Build(request))
            psi.ArgumentList.Add(arg);

        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        process.ErrorDataReceived += (_, e) => OnErrorLine(e.Data);
        process.Exited += (_, _) => OnExited(process);
        try
        {
            process.Start();
        }
        catch
        {
            process.Dispose();
            throw;
        }
        // Erst nach dem Start setzen, HasExited wirft bei einem nie gestarteten Prozess.
        _process = process;
        ChildProcessJob.Shared.Add(process);
        process.BeginErrorReadLine();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(StartTimeout);
        try
        {
            await _firstFrame.Task.WaitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            Kill();
            if (ct.IsCancellationRequested)
                throw;
            throw new InvalidOperationException($"ffmpeg hat nach {StartTimeout.TotalSeconds:0} s kein Bild geliefert. {ErrorSummary()}");
        }
    }

    public async Task StopAsync()
    {
        var process = _process;
        if (process is null || _stopping)
            return;
        _stopping = true;

        if (!process.HasExited)
        {
            try
            {
                await process.StandardInput.WriteAsync('q');
                await process.StandardInput.FlushAsync();
            }
            catch (IOException)
            {
                // Der Prozess hat die Pipe schon geschlossen und endet gerade.
            }

            using var timeout = new CancellationTokenSource(StopTimeout);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                Kill();
                // Sonst ist die Datei beim Zusammenfügen womöglich noch gesperrt.
                process.WaitForExit(3000);
                throw new InvalidOperationException("ffmpeg hat die Aufnahme nicht rechtzeitig beendet. Der letzte Abschnitt kann unvollständig sein.");
            }
        }

        var info = new FileInfo(request.OutputPath);
        if (!info.Exists || info.Length == 0)
            throw new InvalidOperationException($"ffmpeg hat keine Aufnahme geschrieben. {ErrorSummary()}");
    }

    public async ValueTask DisposeAsync()
    {
        if (_process is { HasExited: false })
        {
            try { await StopAsync(); }
            catch (InvalidOperationException) { }
        }
        _process?.Dispose();
    }

    private void OnErrorLine(string? line)
    {
        if (line is null)
            return;
        double now = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

        var match = PtsTime().Match(line);
        if (match.Success)
        {
            double pts = double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            // Kleinster Wert aus Ankunft minus Zeitstempel: am wenigsten von Verzögerungen in der Pipe verfälscht.
            if (now - pts < Volatile.Read(ref _videoZero))
                Volatile.Write(ref _videoZero, now - pts);
            Interlocked.Increment(ref _frames);
            _firstFrame.TrySetResult();
            return;
        }

        lock (_errorTail)
        {
            _errorTail.Enqueue(line);
            if (_errorTail.Count > 12)
                _errorTail.Dequeue();
        }
    }

    private void OnExited(Process process)
    {
        // Das Ende des Prozesses kann vor seinen letzten Fehlerzeilen ankommen.
        try { process.WaitForExit(); }
        catch (InvalidOperationException) { }

        var message = $"ffmpeg wurde unerwartet beendet. {ErrorSummary()}";
        _firstFrame.TrySetException(new InvalidOperationException(message));
        if (!_stopping)
            Faulted?.Invoke(message);
    }

    private string ErrorSummary()
    {
        lock (_errorTail)
        {
            var relevant = _errorTail.Where(l => ErrorMarkers.Any(m => l.Contains(m, StringComparison.Ordinal))).TakeLast(3).ToList();
            return string.Join(" ", relevant.Count > 0 ? relevant : _errorTail.TakeLast(2));
        }
    }

    private void Kill()
    {
        try { _process?.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
    }

    [GeneratedRegex(@"pts_time:([\d.]+)")]
    private static partial Regex PtsTime();
}
