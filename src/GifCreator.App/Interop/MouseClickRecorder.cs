using System.Diagnostics;
using System.Runtime.InteropServices;
using GifCreator.Core.Export;

namespace GifCreator.App.Interop;

/// <summary>
/// Merkt sich Mausklicks während der Aufnahme. Der Hook läuft in einem eigenen Thread, weil Windows
/// jede Mausbewegung des Systems durch ihn schickt und ein beschäftigter UI-Thread sie sonst bremsen würde.
/// </summary>
internal sealed class MouseClickRecorder : IDisposable
{
    private const int WhMouseLl = 14;
    private const int WmLButtonDown = 0x0201, WmRButtonDown = 0x0204, WmQuit = 0x0012;

    private delegate nint HookProc(int code, nint wParam, nint lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetWindowsHookExW(int id, HookProc proc, nint module, uint threadId);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(nint hook);

    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessageW(out NativeMessage message, nint hwnd, uint min, uint max);

    [DllImport("user32.dll")]
    private static extern bool PostThreadMessageW(uint threadId, int message, nint wParam, nint lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(NativePoint point);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string? name);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMessage
    {
        public nint Hwnd;
        public uint Message;
        public nint WParam, LParam;
        public uint Time;
        public int X, Y;
    }

    private readonly List<RawClick> _clicks = [];
    private readonly ManualResetEventSlim _ready = new();
    // Das Feld hält den Delegaten am Leben, solange Windows ihn aufrufen kann.
    private readonly HookProc _proc;
    private Thread? _thread;
    private uint _threadId;
    private volatile bool _hooked;

    public MouseClickRecorder() => _proc = OnMouse;

    /// <summary>Gibt false zurück, wenn sich der Hook nicht setzen ließ. Die Aufnahme läuft dann ohne Klicks.</summary>
    public bool Start()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "Maus-Hook" };
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(2));
        return _hooked;
    }

    public IReadOnlyList<RawClick> Stop()
    {
        if (_thread is not null)
        {
            PostThreadMessageW(_threadId, WmQuit, 0, 0);
            _thread.Join(TimeSpan.FromSeconds(2));
            _thread = null;
        }
        lock (_clicks)
            return _clicks.ToList();
    }

    public void Dispose() => Stop();

    private void Run()
    {
        _threadId = GetCurrentThreadId();
        var hook = SetWindowsHookExW(WhMouseLl, _proc, GetModuleHandleW(null), 0);
        _hooked = hook != 0;
        _ready.Set();
        if (hook == 0)
            return;
        while (GetMessageW(out _, 0, 0, 0) > 0) { }
        UnhookWindowsHookEx(hook);
    }

    private nint OnMouse(int code, nint wParam, nint lParam)
    {
        if (code >= 0 && (int)wParam is WmLButtonDown or WmRButtonDown)
        {
            var now = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
            var point = new NativePoint { X = Marshal.ReadInt32(lParam, 0), Y = Marshal.ReadInt32(lParam, 4) };
            // Eigene Fenster sind nicht im Bild, ein Ring läge dort über einem unsichtbaren Knopf.
            GetWindowThreadProcessId(WindowFromPoint(point), out var owner);
            if (owner != Environment.ProcessId)
            {
                lock (_clicks)
                    _clicks.Add(new RawClick(now, point.X, point.Y, (int)wParam == WmRButtonDown));
            }
        }
        return CallNextHookEx(0, code, wParam, lParam);
    }
}
