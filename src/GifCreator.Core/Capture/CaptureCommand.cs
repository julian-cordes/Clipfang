using System.Globalization;

namespace GifCreator.Core.Capture;

public enum MasterEncoder { Nvenc, Amf, X264 }

public sealed record CaptureRequest(
    CaptureTarget Target,
    MasterEncoder Encoder,
    string OutputPath,
    int Fps = Export.TrimRange.MasterFps,
    bool DrawMouse = true);

public static class CaptureCommand
{
    /// <summary>
    /// Benennt die Farbumrechnung, die tatsächlich stattfindet: Der Weg von BGRA nach YUV rechnet nach BT.601.
    /// Ohne Angabe nehmen Player bei HD oft BT.709 an und zeigen die Farben verschoben.
    /// </summary>
    public static readonly IReadOnlyList<string> ColorTags =
        ["-colorspace", "smpte170m", "-color_range", "tv", "-color_primaries", "bt709", "-color_trc", "bt709"];

    /// <summary>AMF kennt kein 4:4:4, alle anderen Encoder bekommen das farbtreuere Format.</summary>
    public static string PixelFormat(MasterEncoder encoder) =>
        encoder == MasterEncoder.Amf ? "yuv420p" : "yuv444p";

    public static IReadOnlyList<string> EncoderArgs(MasterEncoder encoder) => encoder switch
    {
        MasterEncoder.Nvenc => ["-c:v", "h264_nvenc", "-preset", "p1", "-tune", "lossless", "-profile:v", "high444p", "-g", "60"],
        MasterEncoder.Amf => ["-c:v", "h264_amf", "-quality", "speed", "-rc", "cqp", "-qp_i", "16", "-qp_p", "16", "-g", "60"],
        _ => ["-c:v", "libx264", "-preset", "ultrafast", "-qp", "0", "-g", "60"],
    };

    public static List<string> Build(CaptureRequest request)
    {
        var region = request.Target.MonitorRelative;
        var output = request.Target.Output;
        var fps = request.Fps.ToString(CultureInfo.InvariantCulture);
        var source = FormattableString.Invariant(
            $"ddagrab=output_idx={output.OutputIndex}:framerate={fps}:video_size={region.Width}x{region.Height}:offset_x={region.X}:offset_y={region.Y}:draw_mouse={(request.DrawMouse ? 1 : 0)}");

        // showinfo liefert die Zeitstempel für die Synchronisation mit dem Ton.
        // Der fps-Filter bringt die schwankenden Quell-Frames auf ein festes Raster.
        var graph = $"{source},showinfo,hwdownload,format=bgra,fps={fps},format={PixelFormat(request.Encoder)}[v]";

        var args = new List<string> { "-hide_banner", "-nostats", "-y", "-loglevel", "info" };
        if (output.AdapterIndex != 0)
        {
            // ddagrab zählt Outputs je Adapter, deshalb muss der richtige Adapter vorgegeben werden.
            args.AddRange(["-init_hw_device", FormattableString.Invariant($"d3d11va=d:{output.AdapterIndex}"), "-filter_hw_device", "d"]);
        }
        args.AddRange(["-filter_complex", graph, "-map", "[v]"]);
        args.AddRange(EncoderArgs(request.Encoder));
        args.AddRange(ColorTags);
        // Der Muxer hielte sonst bis zu 5 s im Speicher, bei ruhigem Bild stünde nach einem Absturz nichts auf der Platte.
        args.AddRange(["-flush_packets", "1", "-cluster_time_limit", "1000"]);
        args.Add(request.OutputPath);
        return args;
    }
}
