using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using GifCreator.Core.Capture;

namespace GifCreator.App.Interop;

internal static partial class NativeMethods
{
    private const uint WdaExcludeFromCapture = 0x11;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint MonitorInfoFlagsPrimary = 1;
    private const uint MonitorDefaultToNearest = 2;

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

    private delegate bool MonitorEnumProc(nint monitor, nint hdc, nint rect, nint data);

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

    /// <summary>Hält ein eigenes Fenster aus jeder Bildschirmaufnahme heraus.</summary>
    public static void ExcludeFromCapture(Window window)
    {
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        SetWindowDisplayAffinity(hwnd, WdaExcludeFromCapture);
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
