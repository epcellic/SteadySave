using System.ComponentModel;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace CtrlSSaveAssistant;

// GDI+ draws directly into the premultiplied DIB that Windows composites onto the desktop.
internal sealed class LayeredSurface : IDisposable
{
    private readonly nint _dc;
    private readonly nint _dib;
    private readonly nint _previous;
    internal Bitmap Pixels { get; }

    internal LayeredSurface(Size size)
    {
        _dc = CreateCompatibleDC(0);
        if (_dc == 0) throw new Win32Exception();
        try
        {
            var info = new BitmapInfo { HeaderSize = 40, Width = size.Width, Height = -size.Height, Planes = 1, Bits = 32 };
            _dib = CreateDIBSection(_dc, in info, 0, out var bits, 0, 0);
            if (_dib == 0) throw new Win32Exception();
            _previous = SelectObject(_dc, _dib);
            if (_previous == 0 || _previous == -1) throw new Win32Exception();
            Pixels = new Bitmap(size.Width, size.Height, size.Width * 4, PixelFormat.Format32bppPArgb, bits);
        }
        catch
        {
            ReleaseHandles();
            throw;
        }
    }

    internal bool Present(nint window, Point position, Size size, byte opacity)
    {
        var source = Point.Empty;
        var blend = new BlendFunction { ConstantAlpha = opacity, AlphaFormat = 1 };
        return UpdateLayeredWindow(window, 0, in position, in size, _dc, in source, 0, in blend, 2);
    }

    private void ReleaseHandles()
    {
        if (_previous != 0 && _previous != -1) SelectObject(_dc, _previous);
        if (_dib != 0) DeleteObject(_dib);
        DeleteDC(_dc);
    }

    public void Dispose()
    {
        Pixels.Dispose();
        ReleaseHandles();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public uint HeaderSize;
        public int Width, Height;
        public ushort Planes, Bits;
        public uint Compression, ImageSize;
        public int HorizontalResolution, VerticalResolution;
        public uint UsedColors, ImportantColors, ColorTable;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct BlendFunction { public byte Operation, Flags, ConstantAlpha, AlphaFormat; }

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint CreateDIBSection(nint dc, in BitmapInfo info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(nint dc);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UpdateLayeredWindow(nint window, nint destinationDC, in Point destination,
        in Size size, nint sourceDC, in Point source, uint colorKey, in BlendFunction blend, uint flags);
}
