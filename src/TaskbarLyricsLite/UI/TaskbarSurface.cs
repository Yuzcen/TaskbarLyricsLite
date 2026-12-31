using System.Buffers;
using System.Drawing;
using System.Runtime.InteropServices;

namespace TaskbarLyricsLite.UI;

/// <summary>
/// 在任务栏内绘制歌词，使歌词随任务栏一起改变层级。子窗口所属线程可能与 Explorer
/// 共享输入队列，因此只处理自己的窗口消息与位图，不调用 UIA，也不等待主线程。
/// </summary>
internal sealed class TaskbarSurface : IDisposable
{
    private sealed record Frame(IntPtr Parent, Rectangle Bounds, byte[]? Pixels)
    {
        internal void Release()
        {
            if (Pixels != null) ArrayPool<byte>.Shared.Return(Pixels);
        }
    }

    private sealed record Presentation(IntPtr Parent, IntPtr Child, Rectangle Bounds);

    private const int ApplyFrame = 0x8000 + 54;
    private readonly Action? _presentationChanged;
    private Presentation? _presented;
    private volatile bool _stopping;
    private IntPtr _dispatcher;
    private Frame? _latest;
    private bool _started;
    private IntPtr _requestedParent;
    private bool _requestedVisible;

    internal TaskbarSurface(Action? presentationChanged = null) => _presentationChanged = presentationChanged;

    internal bool IsPresenting(IntPtr parent, Rectangle bounds)
    {
        var presented = Volatile.Read(ref _presented);
        return presented != null && presented.Parent == parent && presented.Bounds == bounds &&
            Native.IsWindowVisible(presented.Child) && Native.GetWindowRect(presented.Child, out var current) &&
            current.ToRectangle() == bounds;
    }

    private void SetPresentation(IntPtr parent = default, IntPtr child = default, Rectangle bounds = default)
    {
        var presented = Volatile.Read(ref _presented);
        if (child == IntPtr.Zero ? presented == null :
            presented != null && presented.Child == child && presented.Parent == parent && presented.Bounds == bounds) return;
        Volatile.Write(ref _presented, child == IntPtr.Zero ? null : new Presentation(parent, child, bounds));
        _presentationChanged?.Invoke();
    }

    // 仅由主线程发布。最多保留一帧，Explorer 暂时繁忙时也不会堆积。
    internal void Submit(IntPtr parent, Rectangle bounds, IntPtr pixels)
    {
        if (_stopping || (pixels == IntPtr.Zero && !_requestedVisible && _requestedParent == parent)) return;
        _requestedParent = parent;
        _requestedVisible = pixels != IntPtr.Zero;
        byte[]? copy = null;
        if (_requestedVisible)
        {
            var length = checked(bounds.Width * bounds.Height * 4);
            copy = ArrayPool<byte>.Shared.Rent(length);
            Marshal.Copy(pixels, copy, 0, length);
        }
        var old = Interlocked.Exchange(ref _latest, new Frame(parent, bounds, copy));
        old?.Release();
        if (!_started)
        {
            _started = true;
            new Thread(Run) { Name = "TaskbarLyricsLite.Surface", IsBackground = true }.Start();
        }
        else if (old == null) Wake();
    }

    private void Wake()
    {
        var hwnd = Volatile.Read(ref _dispatcher);
        if (hwnd != IntPtr.Zero) Native.PostMessage(hwnd, ApplyFrame, IntPtr.Zero, IntPtr.Zero);
    }

    private void Run()
    {
        try
        {
            Native.SetThreadDpiAwarenessContext(Native.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
            using var pump = new Pump(this);
            Volatile.Write(ref _dispatcher, pump.Handle);
            Wake();
            Application.Run();
        }
        finally
        {
            Volatile.Write(ref _dispatcher, IntPtr.Zero);
            Interlocked.Exchange(ref _latest, null)?.Release();
        }
    }

    public void Dispose()
    {
        _stopping = true;
        Wake();
    }

    private sealed class Pump : NativeWindow, IDisposable
    {
        private readonly TaskbarSurface _source;
        private IntPtr _child, _parent;
        private readonly LayeredBitmap _surface = new();

        internal Pump(TaskbarSurface source)
        {
            _source = source;
            CreateHandle(new CreateParams { Parent = new IntPtr(-3) /* HWND_MESSAGE */ });
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg != ApplyFrame) { base.WndProc(ref m); return; }
            if (_source._stopping) { Application.ExitThread(); return; }
            var frame = Interlocked.Exchange(ref _source._latest, null);
            if (frame == null) return;
            try { Display(frame); }
            finally { frame.Release(); }
        }

        private void Display(Frame frame)
        {
            if (_parent != frame.Parent || !Native.IsWindow(_child)) Detach();
            if (frame.Parent == IntPtr.Zero || !Native.IsWindow(frame.Parent)) return;
            if (_child == IntPtr.Zero)
            {
                const int child = 0x40000000, disabled = 0x08000000, noParentNotify = 4;
                _child = WindowNative.CreateWindowEx(Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT |
                    Native.WS_EX_NOACTIVATE | noParentNotify, "STATIC", "TaskbarLyricsLiteSurface",
                    child | disabled, 0, 0, 1, 1, frame.Parent, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                if (_child == IntPtr.Zero) return;
                _parent = frame.Parent;
            }

            var r = frame.Bounds;
            var origin = new Native.POINT { X = r.Left, Y = r.Top };
            if (frame.Pixels == null || !Native.IsWindowVisible(_parent) ||
                !Native.GetWindowRect(_parent, out var bar) || !bar.ToRectangle().Contains(r) ||
                !ScreenToClient(_parent, ref origin) || !_surface.Ensure(r.Width, r.Height))
            {
                Hide();
                return;
            }

            Marshal.Copy(frame.Pixels, 0, _surface.Bits, checked(r.Width * r.Height * 4));
            var placed = Native.IsWindowVisible(_child) && Native.GetWindowRect(_child, out var current) &&
                current.ToRectangle() == r && Native.GetWindow(_child, Native.GW_HWNDPREV) == IntPtr.Zero;
            if (!_surface.Present(_child) || (!placed && !Native.SetWindowPos(_child, Native.HWND_TOP,
                origin.X, origin.Y, r.Width, r.Height, Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER | Native.SWP_SHOWWINDOW)))
            {
                Hide();
                return;
            }
            _source.SetPresentation(_parent, _child, r);
        }

        [DllImport("user32.dll")]
        private static extern bool ScreenToClient(IntPtr hwnd, ref Native.POINT point);

        private void Detach()
        {
            if (_child != IntPtr.Zero) WindowNative.DestroyWindow(_child);
            _child = _parent = IntPtr.Zero;
            _source.SetPresentation();
        }

        private void Hide()
        {
            if (Native.IsWindowVisible(_child)) Native.ShowWindow(_child, Native.SW_HIDE);
            _source.SetPresentation();
        }

        public void Dispose()
        {
            Detach();
            _surface.Dispose();
            DestroyHandle();
        }
    }
}
