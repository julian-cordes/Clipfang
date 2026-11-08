namespace GifCreator.Core.Audio;

/// <summary>
/// Hält die Tondatei auf der Zeitachse des Geräts und merkt sich Anker aus (Systemuhr, Geräteposition).
/// WASAPI liefert beide pro Paket; QPC kommt in 100-ns-Einheiten.
/// </summary>
public sealed class AudioTimeline(int sampleRate)
{
    private const double QpcUnitsPerSecond = 10_000_000.0;
    private const long MaxGapSeconds = 60;

    private long? _origin;
    private long _position;
    private (long Qpc, long Position)? _first;
    private (long Qpc, long Position)? _last;

    public long GapFrames { get; private set; }

    /// <summary>Bereits geschriebene Länge in Frames, einschließlich eingefügter Stille.</summary>
    public long Frames => _position;

    /// <summary>Zeitpunkt des ersten Frames auf der Systemuhr in Sekunden, oder null ohne gültigen Zeitstempel.</summary>
    public double? ZeroSeconds => _first is { } a ? a.Qpc / QpcUnitsPerSecond - a.Position / (double)sampleRate : null;

    /// <summary>Tatsächliche Abtastrate gegenüber der Systemuhr, oder null bei zu kurzer Messung.</summary>
    public double? MeasuredRate
    {
        get
        {
            if (_first is not { } a || _last is not { } b || b.Qpc - a.Qpc < QpcUnitsPerSecond)
                return null;
            return (b.Position - a.Position) / ((b.Qpc - a.Qpc) / QpcUnitsPerSecond);
        }
    }

    /// <summary>Verbucht ein Paket und gibt zurück, wie viele Frames Stille davor einzufügen sind.</summary>
    public long Advance(int frames, long devicePosition, long qpc, bool timestampError)
    {
        _origin ??= devicePosition;
        var expected = devicePosition - _origin.Value;
        var gap = Math.Max(0, expected - _position);
        if (gap > MaxGapSeconds * sampleRate)
        {
            // Ein so großer Sprung ist ein Gerätefehler. Die Stille dafür füllte nur die Platte.
            _origin += gap;
            gap = 0;
        }
        GapFrames += gap;
        _position += gap;

        if (!timestampError && qpc > 0)
        {
            _first ??= (qpc, _position);
            _last = (qpc, _position);
        }

        _position += frames;
        return gap;
    }
}
