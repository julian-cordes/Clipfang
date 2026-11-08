using System.Diagnostics;

namespace GifCreator.Core.Capture;

public static class EncoderProbe
{
    private static readonly MasterEncoder[] Order = [MasterEncoder.Nvenc, MasterEncoder.Amf, MasterEncoder.X264];

    /// <summary>
    /// Ermittelt per kurzer Testkodierung den ersten Encoder, der diese Größe verarbeitet.
    /// Die Encoder-Liste von ffmpeg reicht nicht: NVENC steht darin, lehnt aber kleine Bereiche ab.
    /// </summary>
    public static async Task<MasterEncoder> FindAsync(FfmpegTool tool, int width, int height, CancellationToken ct = default)
    {
        foreach (var encoder in Order)
        {
            if (encoder == MasterEncoder.X264)
                break;
            if (await WorksAsync(tool, encoder, width, height, ct))
                return encoder;
        }
        return MasterEncoder.X264;
    }

    public static async Task<bool> WorksAsync(FfmpegTool tool, MasterEncoder encoder, int width, int height, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(tool.FfmpegPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        foreach (var arg in new[] { "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", FormattableString.Invariant($"color=black:s={width}x{height}:r=30:d=0.2"), "-pix_fmt", CaptureCommand.PixelFormat(encoder) })
            psi.ArgumentList.Add(arg);
        foreach (var arg in CaptureCommand.EncoderArgs(encoder))
            psi.ArgumentList.Add(arg);
        foreach (var arg in new[] { "-f", "null", "-" })
            psi.ArgumentList.Add(arg);

        using var process = Process.Start(psi)!;
        ChildProcessJob.Shared.Add(process);
        var drainErr = process.StandardError.ReadToEndAsync(ct);
        var drainOut = process.StandardOutput.ReadToEndAsync(ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            await Task.WhenAll(drainErr, drainOut);
            return process.ExitCode == 0;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            process.Kill(entireProcessTree: true);
            return false;
        }
    }
}
