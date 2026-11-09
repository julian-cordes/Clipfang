using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using NAudio.CoreAudioApi;
using NAudio.Wave;

// Spike: Wie gut lassen sich ddagrab (ffmpeg) und WASAPI-Loopback (NAudio) ueber QPC synchronisieren?
// Aufruf: avsync <name> <blitze> <abstandMs> <arbeitsverzeichnis>
static class P
{
    static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
    static readonly List<double> Triggers = new();

    sealed class BeepProvider : ISampleProvider
    {
        readonly int _ch; readonly int _rate; int _left; long _pos;
        public WaveFormat WaveFormat { get; }
        public BeepProvider(int rate, int ch) { _rate = rate; _ch = ch; WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(rate, ch); }
        public void Trigger() => Volatile.Write(ref _left, _rate / 10);
        public int Read(Span<float> b)
        {
            for (int i = 0; i < b.Length / _ch; i++)
            {
                float s = 0;
                if (_left > 0) { s = 0.15f * MathF.Sin(2 * MathF.PI * 1000 * _pos++ / _rate); _left--; }
                for (int c = 0; c < _ch; c++) b[i * _ch + c] = s;
            }
            return b.Length;
        }
    }

    [STAThread]
    static void Main(string[] a)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        string name = a[0]; int flashes = int.Parse(a[1]); int gap = int.Parse(a[2]); string dir = a[3];
        Directory.SetCurrentDirectory(dir);

        var form = new Form { FormBorderStyle = FormBorderStyle.None, BackColor = Color.Black, TopMost = true, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Bounds = flashes == 0 ? new Rectangle(0, 0, 1, 1) : new Rectangle(200, 200, 320, 240) };
        form.Shown += async (_, _) => { await Run(form, name, flashes, gap); form.Close(); };
        Application.Run(form);
    }

    static async Task Run(Form form, string name, int flashes, int gap)
    {
        using var en = new MMDeviceEnumerator();
        var dev = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        var mix = dev.AudioClient.MixFormat;

        // Stiller Strom, der auch den Piepton liefert: haelt den Loopback am Laufen.
        var beep = new BeepProvider(mix.SampleRate, mix.Channels);
        using var outp = new WasapiPlayerBuilder().WithDevice(dev).WithSharedMode().WithEventSync().WithLatency(20).Build();
        outp.Init(beep.ToWaveProvider());
        outp.Play();

        // Loopback: Null-Zeitpunkt = kleinster Wert aus (Ankunft - bisher gelesene Dauer)
        var cap = new WasapiLoopbackCapture(dev);
        var writer = new WaveFileWriter(name + ".wav", cap.WaveFormat);
        long frames = 0; double audioZero = double.MaxValue; double audioFirst = 0;
        int bpf = cap.WaveFormat.BlockAlign, rate = cap.WaveFormat.SampleRate;
        cap.DataAvailable += (_, e) =>
        {
            double t = Now;
            if (frames == 0) audioFirst = t;
            writer.Write(e.Buffer, 0, e.BytesRecorded);
            frames += e.BytesRecorded / bpf;
            double z = t - frames / (double)rate;
            if (z < audioZero) audioZero = z;
        };

        // Video: Null-Zeitpunkt = kleinster Wert aus (Ankunft der showinfo-Zeile - pts_time)
        var psi = new ProcessStartInfo("ffmpeg")
        {
            Arguments = $"-hide_banner -y -loglevel info -filter_complex \"ddagrab=output_idx=0:framerate=30:video_size=320x240:offset_x=200:offset_y=200,showinfo,hwdownload,format=bgra,fps=30,format=yuv444p[v]\" -map \"[v]\" -c:v h264_nvenc -preset p1 -tune lossless -profile:v high444p {name}.mkv",
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardError = true, WorkingDirectory = Directory.GetCurrentDirectory()
        };
        var rx = new Regex(@"pts_time:([\d.]+)", RegexOptions.Compiled);
        double videoZero = double.MaxValue, videoFirst = 0; int vframes = 0;
        var ff = new Process { StartInfo = psi };
        ff.ErrorDataReceived += (_, e) =>
        {
            if (e.Data == null) return;
            double t = Now;
            var m = rx.Match(e.Data);
            if (!m.Success) return;
            double pts = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            if (vframes++ == 0) videoFirst = t;
            if (t - pts < videoZero) videoZero = t - pts;
        };

        cap.StartRecording();
        ff.Start(); ff.BeginErrorReadLine();
        while (vframes < 15) await Task.Delay(20);

        if (flashes == 0)
        {
            // Realer Fall: Ein Player spielt einen Clip mit synchronem Blitz und Piepton ab.
            var pl = Process.Start(new ProcessStartInfo("ffplay") { Arguments = $"-hide_banner -loglevel error -autoexit -noborder -alwaysontop -left 200 -top 200 -x 320 -y 240 \"{Environment.GetEnvironmentVariable("AV_CLIP")}\"", UseShellExecute = false, CreateNoWindow = true });
            await Task.Run(() => pl.WaitForExit());
        }

        for (int i = 0; i < flashes; i++)
        {
            await Task.Delay(gap);
            form.BackColor = Color.White; form.Refresh(); Triggers.Add(Now); beep.Trigger();
            await Task.Delay(200);
            form.BackColor = Color.Black; form.Refresh();
        }
        await Task.Delay(1000);

        ff.StandardInput.Write('q'); ff.StandardInput.Flush();
        ff.WaitForExit(5000);
        cap.StopRecording(); await Task.Delay(200);
        writer.Dispose(); cap.Dispose(); outp.Stop();

        Analyse(name, videoZero, audioZero, videoFirst, audioFirst, vframes);
    }

    static void Analyse(string name, double videoZero, double audioZero, double videoFirst, double audioFirst, int vframes)
    {
        // Bild: steigende Flanke der Helligkeit
        var psi = new ProcessStartInfo("ffprobe") { Arguments = $"-v error -f lavfi -i \"movie={name}.mkv,signalstats\" -show_entries frame=pts_time:frame_tags=lavfi.signalstats.YAVG -of csv=p=0", UseShellExecute = false, RedirectStandardOutput = true, WorkingDirectory = Directory.GetCurrentDirectory() };
        var p = Process.Start(psi);
        var vEdges = new List<double>(); bool hi = false; double vDur = 0;
        string l;
        while ((l = p.StandardOutput.ReadLine()) != null)
        {
            var c = l.Split(',', StringSplitOptions.RemoveEmptyEntries);
            if (c.Length < 2) continue;
            double t = double.Parse(c[0], CultureInfo.InvariantCulture), y = double.Parse(c[1], CultureInfo.InvariantCulture);
            vDur = t;
            bool h = y > 128;
            if (h && !hi) vEdges.Add(t);
            hi = h;
        }
        p.WaitForExit();

        // Ton: steigende Flanke des Pieptons, mit Sperrzeit gegen Mehrfachtreffer
        var aEdges = new List<double>(); double aDur;
        using (var r = new AudioFileReader(name + ".wav"))
        {
            aDur = r.TotalTime.TotalSeconds;
            var buf = new float[r.WaveFormat.SampleRate * r.WaveFormat.Channels];
            long n = 0; double last = -10; int rd; int ch = r.WaveFormat.Channels; double sr = r.WaveFormat.SampleRate;
            while ((rd = r.Read(buf.AsSpan())) > 0)
            {
                for (int i = 0; i < rd; i += ch, n++)
                {
                    if (Math.Abs(buf[i]) > 0.01f && n / sr - last > 0.5) { aEdges.Add(n / sr); last = n / sr; }
                    if (Math.Abs(buf[i]) > 0.01f) last = n / sr;
                }
            }
        }

        Console.WriteLine($"[{name}] Videodauer={vDur:F3}s Tondauer={aDur:F3}s Bildflanken={vEdges.Count} Tonflanken={aEdges.Count}");
        Console.WriteLine($"  Startabstand Ton-zu-Video (geschaetzt): {(videoZero - audioZero) * 1000:F1} ms; erste Zeile vs. Null: Video {(videoFirst - videoZero) * 1000:F1} ms, Ton {(audioFirst - audioZero) * 1000:F1} ms");
        var ds = new List<double>();
        foreach (var v in vEdges)
        {
            double vq = videoZero + v;
            double best = double.MaxValue, bd = 0;
            foreach (var at in aEdges) { double d = vq - (audioZero + at); if (Math.Abs(d) < best) { best = Math.Abs(d); bd = d; } }
            if (best < 0.5) { ds.Add(bd * 1000); Console.WriteLine($"  Blitz bei {v:F3}s: Bild minus Ton = {bd * 1000:F1} ms"); }
        }
        if (ds.Count > 0) Console.WriteLine($"  Mittel={ds.Average():F1} ms  Spanne={ds.Min():F1}..{ds.Max():F1} ms  Paare={ds.Count}");
        var vw = new List<double>(); var aw = new List<double>();
        foreach (var t in Triggers)
        {
            var vs = vEdges.Select(v => videoZero + v - t).Where(d => Math.Abs(d) < 0.5).ToList();
            var az = aEdges.Select(x => audioZero + x - t).Where(d => Math.Abs(d) < 0.5).ToList();
            if (vs.Count > 0) vw.Add(vs[0] * 1000);
            if (az.Count > 0) aw.Add(az[0] * 1000);
            Console.WriteLine($"  Ausloesung: Bildweg={(vs.Count > 0 ? (vs[0] * 1000).ToString("F1") : "-")} ms  Tonweg={(az.Count > 0 ? (az[0] * 1000).ToString("F1") : "-")} ms");
        }
        if (vw.Count > 0 && aw.Count > 0) Console.WriteLine($"  Bildweg Mittel={vw.Average():F1} ms  Tonweg Mittel={aw.Average():F1} ms");
    }
}
