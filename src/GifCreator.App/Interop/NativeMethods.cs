using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using GifCreator.Core.Capture;

// Nur aus System32 laden, damit eine neben die Exe gelegte DLL nicht zum Zug kommt.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace GifCreator.App.Interop;

internal static partial class NativeMethods
{
    private const uint WdaExcludeFromCapture = 0x11;
    private const uint SwpNoSize = 0x0001;
    private const uint MonitorDefaultToNull = 0;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint MonitorInfoFlagsPrimary = 1;
    private const uint MonitorDefaultToNearest = 2;
    private const int WmGetMinMaxInfo = 0x0024;
    private const int GwlExStyle = -20;
    private const nint WsExTransparent = 0x20;
    private const uint DwmwaExtendedFrameBounds = 9;
    private const uint DwmwaCloaked = 14;
    private const int SmXVirtualScreen = 76, SmYVirtualScreen = 77, SmCxVirtualScreen = 78, SmCyVirtualScreen = 79;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfoEx
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize;
    }

    private delegate bool MonitorEnumProc(nint monitor, nint hdc, nint rect, nint data);
    private delegate bool WindowEnumProc(nint hwnd, nint data);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(WindowEnumProc callback, nint data);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(nint hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(nint hwnd);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static partial nint GetWindowLongPtr(nint hwnd, int index);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetClassNameW")]
    private static extern int GetClassName(nint hwnd, char[] name, int maxCount);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out NativePoint point);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(nint hwnd, uint attribute, out Rect value, int size);

    [LibraryImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    private static partial int DwmGetWindowAttributeInt(nint hwnd, uint attribute, out int value, int size);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowDisplayAffinity(nint hwnd, uint affinity);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int cx, int cy, uint flags);

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromWindow(nint hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(nint hdc, nint clip, MonitorEnumProc callback, nint data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfoEx info);

    /// <summary>Mindestens ein eigenes Fenster ließ sich nicht von der Aufnahme ausschließen.</summary>
    public static bool CaptureExclusionFailed { get; private set; }

    /// <summary>Hält ein eigenes Fenster aus jeder Bildschirmaufnahme heraus.</summary>
    public static void ExcludeFromCapture(Window window)
    {
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        if (!SetWindowDisplayAffinity(hwnd, WdaExcludeFromCapture))
            CaptureExclusionFailed = true;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(nint hwnd, out Rect rect);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromPoint(NativePoint point, uint flags);

    /// <summary>
    /// Holt ein Fenster zurück, dessen gespeicherte Position auf keinem Monitor mehr liegt. Geprüft wird am
    /// fertigen Fenster, denn nur dort sind die Einheiten klar: WPF rechnet in DIP, die Monitore in Pixeln.
    /// </summary>
    public static void MoveOntoPrimaryIfOffScreen(Window window)
    {
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        if (!GetWindowRect(hwnd, out var r) || MonitorFromPoint(new NativePoint { X = r.Left, Y = r.Top }, MonitorDefaultToNull) != 0)
            return;
        var primary = PrimaryMonitorBounds();
        SetWindowPos(hwnd, 0, primary.X + 100, primary.Y + 100, 0, 0, SwpNoZOrder | SwpNoActivate | SwpNoSize);
    }

    public static double DpiScale(Window window)
    {
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        return GetDpiForWindow(hwnd) / 96.0;
    }

    /// <summary>Setzt Position und Größe in physischen Pixeln.</summary>
    public static void MoveWindowPixels(Window window, int x, int y, int width, int height)
    {
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        SetWindowPos(hwnd, 0, x, y, width, height, SwpNoZOrder | SwpNoActivate);
    }

    /// <summary>
    /// Hebt die Größengrenzen von Windows auf. Ohne das kann ein Rahmen um einen ganzen Monitor
    /// oder um ein sehr schmales Fenster nicht die nötige Größe bekommen.
    /// </summary>
    public static void AllowAnyWindowSize(Window window)
    {
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        HwndSource.FromHwnd(hwnd)!.AddHook((nint _, int message, nint _, nint lParam, ref bool handled) =>
        {
            if (message == WmGetMinMaxInfo)
            {
                var info = Marshal.PtrToStructure<MinMaxInfo>(lParam);
                info.MinTrackSize = new NativePoint { X = 1, Y = 1 };
                info.MaxTrackSize = new NativePoint { X = short.MaxValue, Y = short.MaxValue };
                Marshal.StructureToPtr(info, lParam, false);
                handled = true;
            }
            return 0;
        });
    }

    /// <summary>Mausposition in physischen Desktop-Pixeln.</summary>
    public static (int X, int Y) CursorPosition()
    {
        GetCursorPos(out var point);
        return (point.X, point.Y);
    }

    /// <summary>Der gesamte Desktop über alle Monitore in physischen Pixeln.</summary>
    public static PixelRect VirtualScreen() => new(
        GetSystemMetrics(SmXVirtualScreen),
        GetSystemMetrics(SmYVirtualScreen),
        GetSystemMetrics(SmCxVirtualScreen),
        GetSystemMetrics(SmCyVirtualScreen));

    /// <summary>
    /// Sichtbare Fenster fremder Prozesse, oberstes zuerst. Die Grenzen kommen von DWM, weil das normale
    /// Fensterrechteck unter Windows 11 einen unsichtbaren Rand von rund 7 Pixeln enthält.
    /// </summary>
    public static List<WindowCandidate> VisibleForeignWindows()
    {
        uint ownProcess = (uint)Environment.ProcessId;
        var windows = new List<WindowCandidate>();
        var className = new char[64];
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out uint process);
            if (process == ownProcess || !IsWindowVisible(hwnd) || IsIconic(hwnd))
                return true;
            if ((GetWindowLongPtr(hwnd, GwlExStyle) & WsExTransparent) != 0)
                return true;
            if (DwmGetWindowAttributeInt(hwnd, DwmwaCloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;
            if (DwmGetWindowAttribute(hwnd, DwmwaExtendedFrameBounds, out var r, Marshal.SizeOf<Rect>()) != 0)
                return true;
            if (r.Right <= r.Left || r.Bottom <= r.Top)
                return true;

            int length = GetClassName(hwnd, className, className.Length);
            windows.Add(new WindowCandidate(
                new string(className, 0, Math.Max(0, length)),
                new PixelRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top)));
            return true;
        }, 0);
        return windows;
    }

    /// <summary>Grenzen des Monitors, auf dem der größte Teil des Fensters liegt, in physischen Pixeln.</summary>
    public static PixelRect MonitorBoundsOf(Window window)
    {
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        var info = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>(), DeviceName = "" };
        return GetMonitorInfo(monitor, ref info)
            ? new PixelRect(info.Monitor.Left, info.Monitor.Top, info.Monitor.Right - info.Monitor.Left, info.Monitor.Bottom - info.Monitor.Top)
            : default;
    }

    /// <summary>Grenzen des Hauptmonitors in physischen Pixeln.</summary>
    public static PixelRect PrimaryMonitorBounds()
    {
        PixelRect primary = default;
        EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
        {
            var info = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>(), DeviceName = "" };
            if (GetMonitorInfo(monitor, ref info) && (info.Flags & MonitorInfoFlagsPrimary) != 0)
                primary = new PixelRect(info.Monitor.Left, info.Monitor.Top, info.Monitor.Right - info.Monitor.Left, info.Monitor.Bottom - info.Monitor.Top);
            return true;
        }, 0);
        return primary;
    }
}
