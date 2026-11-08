using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using GifCreator.Core.Capture;

namespace GifCreator.App.Interop;

/// <summary>Systemweite Tastenkürzel, die auch bei verdecktem Fenster wirken.</summary>
internal sealed partial class GlobalHotkeys : IDisposable
{
    public const int StartStop = 1, Pause = 2, Escape = 3;

    private const int WmHotkey = 0x0312;
    private const uint ModNoRepeat = 0x4000;
    private const uint VkEscape = 0x1B;

    private readonly nint _hwnd;
    private readonly HwndSource _source;
    private readonly Action<int> _pressed;

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnregisterHotKey(nint hwnd, int id);

    public GlobalHotkeys(Window window, Action<int> pressed)
    {
        _hwnd = new WindowInteropHelper(window).Handle;
        _source = HwndSource.FromHwnd(_hwnd)!;
        _pressed = pressed;
        _source.AddHook(Hook);
    }

    /// <summary>Gibt false zurück, wenn das Kürzel ungültig ist oder ein anderes Programm es belegt.</summary>
    public bool Register(int id, HotkeyBinding binding)
    {
        Unregister(id);
        return binding.IsValid && RegisterHotKey(_hwnd, id, (uint)binding.Modifiers | ModNoRepeat, (uint)binding.VirtualKey);
    }

    /// <summary>Esc gehört nur während des Countdowns der App, sonst bräuchten andere Programme die Taste.</summary>
    public bool RegisterEscape()
    {
        Unregister(Escape);
        return RegisterHotKey(_hwnd, Escape, ModNoRepeat, VkEscape);
    }

    public void Unregister(int id) => UnregisterHotKey(_hwnd, id);

    public void Dispose()
    {
        Unregister(StartStop);
        Unregister(Pause);
        Unregister(Escape);
        _source.RemoveHook(Hook);
    }

    private nint Hook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == WmHotkey)
        {
            _pressed((int)wParam);
            handled = true;
        }
        return 0;
    }
}
