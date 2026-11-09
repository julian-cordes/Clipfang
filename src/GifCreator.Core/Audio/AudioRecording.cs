using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace GifCreator.Core.Audio;

public sealed record AudioDevice(string Id, string Name);

/// <summary>Eine Tonspur: aufnehmen vom Systemton (Loopback) oder Mikrofon. DeviceId null heißt Standardgerät.</summary>
public sealed record AudioSourceRequest(string Name, bool Loopback, string? DeviceId, string Path);

/// <summary>Ergebnis einer Tonspur. StartSeconds ist die Lage des ersten Tonframes auf der Zeitachse des Masters.</summary>
public sealed record AudioTrackInfo(string Name, string FileName, double StartSeconds, int SampleRate, long Frames, double? MeasuredRate, long GapFrames, string? Error);

public static class AudioFailure
{
    /// <summary>AUDCLNT_E_DEVICE_INVALIDATED: Das Gerät wurde abgezogen oder deaktiviert.</summary>
    public const int DeviceInvalidated = unchecked((int)0x88890004);

    public static string Describe(string track, int hresult, string message, double seconds)
    {
        var label = track == "system" ? "Systemton" : "Mikrofon";
        return hresult == DeviceInvalidated
            ? $"{label}: Das Audiogerät wurde getrennt, der Ton endet bei {TimeText.Clock(TimeSpan.FromSeconds(seconds))}."
            : $"{label}: {message}";
    }
}

[SupportedOSPlatform("windows")]
public static class AudioDevices
{
    public static IReadOnlyList<AudioDevice> Enumerate(bool loopback)
    {
        using var enumerator = new MMDeviceEnumerator();
        var flow = loopback ? DataFlow.Render : DataFlow.Capture;
        return enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active)
            .Select(d => new AudioDevice(d.ID, d.FriendlyName))
            .ToList();
    }
}

/// <summary>
/// Nimmt eine Tonspur in eine WAV-Datei auf. Eigene Schleife statt WasapiCapture, weil nur GetBuffer
/// pro Paket Geräteposition und Systemzeit liefert. Alle COM-Objekte leben im Aufnahme-Thread.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WasapiTrackRecorder(AudioSourceRequest request)
{
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Thread? _thread;
    private AudioTimeline? _timeline;
    private volatile bool _stop;
    private volatile string? _error;
    private float _peak;
    private int _sampleRate;

    public string Name => request.Name;

    /// <summary>Höchster Pegel seit dem letzten Abruf, 0 bis 1.</summary>
    public float TakePeak() => Interlocked.Exchange(ref _peak, 0);

    /// <summary>Kehrt zurück, sobald das Gerät läuft. Ein Gerätefehler kommt hier als Ausnahme an.</summary>
    public Task StartAsync()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = $"Ton {request.Name}" };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
        return _started.Task;
    }

    public AudioTrackInfo Stop(double videoZeroSeconds)
    {
        _stop = true;
        _thread?.Join(TimeSpan.FromSeconds(5));
        var timeline = _timeline;
        var zero = timeline?.ZeroSeconds;
        return new AudioTrackInfo(
            request.Name,
            Path.GetFileName(request.Path),
            zero is { } z ? z - videoZeroSeconds : 0,
            _sampleRate,
            timeline?.Frames ?? 0,
            timeline?.MeasuredRate,
            timeline?.GapFrames ?? 0,
            _error ?? (zero is null ? "Keine gültigen Zeitstempel vom Gerät." : null));
    }

    private void Run()
    {
        WaveFileWriter? writer = null;
        WasapiPlayer? keepAlive = null;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = Resolve(enumerator);
            using var client = device.CreateAudioClient();
            var format = client.MixFormat;
            _sampleRate = format.SampleRate;

            if (request.Loopback)
                keepAlive = StartSilence(device);

            var flags = request.Loopback ? AudioClientStreamFlags.Loopback : AudioClientStreamFlags.None;
            client.Initialize(AudioClientShareMode.Shared, flags, 2_000_000, 0, format, Guid.Empty);
            var capture = client.AudioCaptureClient;
            writer = new WaveFileWriter(request.Path, format);
            _timeline = new AudioTimeline(format.SampleRate);
            client.Start();
            _started.TrySetResult();

            Loop(capture, writer, format, _timeline);
            client.Stop();
            // Noch innerhalb des using: Der Player braucht beim Aufräumen sein Gerät.
            keepAlive?.Dispose();
            keepAlive = null;
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException or InvalidCastException)
        {
            _error = AudioFailure.Describe(request.Name, e.HResult, e.Message, _timeline is { } t && _sampleRate > 0 ? t.Frames / (double)_sampleRate : 0);
            _started.TrySetException(new InvalidOperationException($"Tonaufnahme ({request.Name}) konnte nicht starten: {e.Message}", e));
        }
        finally
        {
            writer?.Dispose();
            keepAlive?.Dispose();
        }
    }

    private MMDevice Resolve(MMDeviceEnumerator enumerator)
    {
        if (request.DeviceId is { Length: > 0 } id)
        {
            try { return enumerator.GetDevice(id); }
            catch (COMException) { /* Gerät nicht mehr da: Standardgerät nehmen. */ }
        }
        return enumerator.GetDefaultAudioEndpoint(request.Loopback ? DataFlow.Render : DataFlow.Capture, Role.Multimedia);
    }

    /// <summary>Ohne laufende Ausgabe liefert Loopback keine Daten, die Tonspur würde sonst zu kurz.</summary>
    private static WasapiPlayer StartSilence(MMDevice device)
    {
        using var client = device.CreateAudioClient();
        var output = new WasapiPlayerBuilder().WithDevice(device).WithSharedMode().WithEventSync().WithLatency(20).Build();
        output.Init(new SilenceProvider(client.MixFormat));
        output.Play();
        return output;
    }

    private void Loop(AudioCaptureClient capture, WaveFileWriter writer, WaveFormat format, AudioTimeline timeline)
    {
        var buffer = new byte[format.AverageBytesPerSecond];
        var align = format.BlockAlign;
        var isFloat = format.BitsPerSample == 32;

        while (!_stop)
        {
            Thread.Sleep(5);
            while (capture.GetNextPacketSize() > 0)
            {
                var data = capture.GetBuffer(out var frames, out var flags, out var devicePosition, out var qpc);
                var gap = timeline.Advance(frames, devicePosition, qpc, flags.HasFlag(AudioClientBufferFlags.TimestampError));
                WriteZeros(writer, buffer, gap * align);

                var bytes = frames * align;
                if (flags.HasFlag(AudioClientBufferFlags.Silent))
                {
                    WriteZeros(writer, buffer, bytes);
                }
                else
                {
                    if (buffer.Length < bytes)
                        buffer = new byte[bytes];
                    Marshal.Copy(data, buffer, 0, bytes);
                    writer.Write(buffer, 0, bytes);
                    if (isFloat)
                        UpdatePeak(buffer.AsSpan(0, bytes));
                }
                capture.ReleaseBuffer(frames);
            }
        }
    }

    private static void WriteZeros(WaveFileWriter writer, byte[] buffer, long bytes)
    {
        Array.Clear(buffer);
        while (bytes > 0)
        {
            var count = (int)Math.Min(bytes, buffer.Length);
            writer.Write(buffer, 0, count);
            bytes -= count;
        }
    }

    private void UpdatePeak(ReadOnlySpan<byte> pcm)
    {
        var max = 0f;
        foreach (var sample in MemoryMarshal.Cast<byte, float>(pcm))
            max = Math.Max(max, Math.Abs(sample));
        if (max > Volatile.Read(ref _peak))
            Volatile.Write(ref _peak, Math.Min(1f, max));
    }
}
