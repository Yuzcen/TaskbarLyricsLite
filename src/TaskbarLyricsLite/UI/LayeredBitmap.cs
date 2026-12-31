using System.Runtime.InteropServices;

namespace TaskbarLyricsLite.UI;

/// <summary>每个绘制线程独占一份从上到下排列的预乘 BGRA 位图。</summary>
internal sealed class LayeredBitmap : IDisposable
{
    private IntPtr _dc, _bitmap, _old;
    private int _width, _height;
    internal IntPtr Bits { get; private set; }

    internal bool Ensure(int width, int height)
    {
        if (Bits != IntPtr.Zero && width == _width && height == _height) return true;
        Dispose();
        _dc = Native.CreateCompatibleDC(IntPtr.Zero);
        if (_dc == IntPtr.Zero) return false;
        var info = new Native.BITMAPINFO
        {
            bmiHeader = new()
            {
                biSize = Marshal.SizeOf<Native.BITMAPINFOHEADER>(),
                biWidth = width, biHeight = -height, biPlanes = 1, biBitCount = 32,
                biSizeImage = checked(width * height * 4)
            }
        };
        _bitmap = Native.CreateDIBSection(_dc, ref info, 0, out var pixels, IntPtr.Zero, 0);
        if (_bitmap != IntPtr.Zero && pixels != IntPtr.Zero)
        {
            _old = Native.SelectObject(_dc, _bitmap);
            if (_old != IntPtr.Zero)
            {
                Bits = pixels;
                _width = width;
                _height = height;
                return true;
            }
        }
        Dispose();
        return false;
    }

    internal bool Present(IntPtr hwnd)
    {
        var size = new Native.SIZE { Cx = _width, Cy = _height };
        var origin = new Native.POINT();
        var blend = new Native.BLENDFUNCTION
        {
            BlendOp = Native.AC_SRC_OVER, SourceConstantAlpha = 255, AlphaFormat = Native.AC_SRC_ALPHA
        };
        return Native.UpdateLayeredWindow(hwnd, IntPtr.Zero, IntPtr.Zero, ref size, _dc, ref origin, 0, ref blend, Native.ULW_ALPHA);
    }

    public void Dispose()
    {
        if (_old != IntPtr.Zero) Native.SelectObject(_dc, _old);
        if (_bitmap != IntPtr.Zero) Native.DeleteObject(_bitmap);
        if (_dc != IntPtr.Zero) Native.DeleteDC(_dc);
        _dc = _bitmap = _old = Bits = IntPtr.Zero;
    }
}
