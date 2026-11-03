using GifCreator.Core.Capture;
using Vortice.DXGI;

namespace GifCreator.App.Interop;

/// <summary>
/// Liest die Monitore so, wie ddagrab sie zählt: pro Adapter über DXGI.
/// Feste Indizes wären falsch, Windows und ffmpeg-Filter zählen Monitore unterschiedlich.
/// </summary>
internal static class DxgiOutputs
{
    public static List<DisplayOutput> Enumerate()
    {
        var result = new List<DisplayOutput>();
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();

        for (uint a = 0; factory.EnumAdapters1(a, out var adapter).Success; a++)
        {
            using (adapter)
            {
                for (uint o = 0; adapter.EnumOutputs(o, out var output).Success; o++)
                {
                    using (output)
                    {
                        var d = output.Description;
                        if (!d.AttachedToDesktop)
                            continue;
                        var c = d.DesktopCoordinates;
                        result.Add(new DisplayOutput((int)a, (int)o, d.DeviceName, new PixelRect(c.Left, c.Top, c.Right - c.Left, c.Bottom - c.Top)));
                    }
                }
            }
        }
        return result;
    }
}
