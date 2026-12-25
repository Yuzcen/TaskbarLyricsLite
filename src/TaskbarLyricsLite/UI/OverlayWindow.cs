using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace TaskbarLyricsLite.UI;

/// <summary>
/// 任务栏歌词覆盖层：一个不激活、不接收鼠标、逐像素透明的置顶分层窗口（WS_EX_LAYERED + UpdateLayeredWindow）。
/// 只有歌词内容在变化或需要滚动时才跑计时器，静止时零刷新。
/// </summary>
public sealed class OverlayWindow : IDisposable
{
    private const string ClassName = "TaskbarLyricsLiteOverlay";
    private const double AnimDurationMs = 260;

    private static WindowNative.WndProc? s_wndProc;
    private static OverlayWindow? s_current;
    private static bool s_classRegistered;

    /// <summary>再次启动程序时，由第二个实例发消息请求打开设置窗口。</summary>
    public event Action? ShowSettingsRequested;
    internal event Action? LayoutEnvironmentChanged;

    private IntPtr _hwnd;
    private readonly System.Windows.Forms.Timer _timer;
    private AppSettings _settings;
    private OverlayStyle? _style;
    private Rectangle _bounds;
    private float _scale = 1f;
    private Bitmap? _bitmap;
    private Graphics? _graphics;
    private IntPtr _dibDc;
    private IntPtr _dibBitmap;
    private IntPtr _dibOld;
    private IntPtr _dibBits;
    private int _dibW;
    private int _dibH;
    private byte[]? _rowBuffer;
    private bool _visible;
    private bool _suppressed;
    private bool _hasContent;
    private bool _animating;
    private bool _disposed;
    private string _curPrimary = "", _curSecondary = "", _prevPrimary = "", _prevSecondary = "";
    private long _animStartTick;
    private long _contentSetTick;
    private int _direction = 1;
    private bool _updateErrorLogged;
    private IntPtr _cachedTaskbar;

    public OverlayWindow(AppSettings settings)
    {
        _settings = settings;
        _timer = new System.Windows.Forms.Timer { Interval = 15 };
        _timer.Tick += (_, _) => OnTick();
        EnsureWindow();
    }

    private static long NowMs() => Environment.TickCount64;

    private static IntPtr StaticWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case Native.WM_MOUSEACTIVATE: return new IntPtr(Native.MA_NOACTIVATE);
            case Native.WM_NCHITTEST: return new IntPtr(Native.HTTRANSPARENT);
            case 0x0014: return new IntPtr(1); // WM_ERASEBKGND
            case WindowNative.WM_DESTROY:
                // 宿主任务栏被销毁（例如 explorer 重启）时系统会连带销毁从属窗口，这里复位以便稍后重建
                s_current?.OnWindowDestroyed();
                return IntPtr.Zero;
            case Native.WM_DPICHANGED:
                // The suggested rectangle describes this popup, not the current taskbar gap.
                // Let the measured taskbar layout recompute both the new coordinates and font size.
                s_current?.LayoutEnvironmentChanged?.Invoke();
                return IntPtr.Zero;
            case Native.WM_DISPLAYCHANGE:
            case Native.WM_SETTINGCHANGE:
                s_current?.LayoutEnvironmentChanged?.Invoke();
                break;
            case Native.WM_APP_SHOW_SETTINGS:
                s_current?.ShowSettingsRequested?.Invoke();
                return IntPtr.Zero;
        }

        return WindowNative.DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private void EnsureWindow()
    {
        if (_hwnd != IntPtr.Zero) return;
        try
        {
            if (!s_classRegistered)
            {
                s_wndProc = StaticWndProc;
                var wc = new WindowNative.WNDCLASSEX
                {
                    cbSize = Marshal.SizeOf<WindowNative.WNDCLASSEX>(),
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(s_wndProc),
                    hInstance = WindowNative.GetModuleHandle(null),
                    lpszClassName = ClassName,
                };
                var atom = WindowNative.RegisterClassEx(ref wc);
                if (atom == 0)
                {
                    var err = Marshal.GetLastWin32Error();
                    if (err != 1410) // ERROR_CLASS_ALREADY_EXISTS
                    {
                        Log.Error($"注册覆盖层窗口类失败: Win32 错误 {err}");
                        return;
                    }
                }

                s_classRegistered = true;
            }

            const int exStyle = Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW |
                                Native.WS_EX_NOACTIVATE | Native.WS_EX_TOPMOST;
            _hwnd = WindowNative.CreateWindowEx(
                exStyle, ClassName, "TaskbarLyricsLiteOverlay", Native.WS_POPUP,
                0, 0, 16, 16, IntPtr.Zero, IntPtr.Zero, WindowNative.GetModuleHandle(null), IntPtr.Zero);
            if (_hwnd == IntPtr.Zero)
                Log.Error("创建覆盖层窗口失败: Win32 错误 " + Marshal.GetLastWin32Error());
            else
            {
                s_current = this;
                AttachOwner();
            }
        }
        catch (Exception ex)
        {
            Log.Error("初始化覆盖层窗口异常", ex);
        }
    }

    public bool IsVisible => _visible;

    private bool ShouldShow => _hwnd != IntPtr.Zero && _hasContent && !_suppressed && _bounds.Width > 0 && _bounds.Height > 0;

    public void ApplySettings(AppSettings settings)
    {
        _settings = settings;
        if (_disposed) return;
        RebuildStyle();
        if (ShouldShow) RenderFrame();
        UpdateTimer();
    }

    private void RebuildStyle()
    {
        var old = _style;
        _style = OverlayStyle.Create(_settings, _scale > 0 ? _scale : 1f);
        old?.Dispose();
    }

    internal void SetLayout(TaskbarLayoutInfo layout)
    {
        if (_disposed) return;
        // A new Shell_TrayWnd can appear at the exact same screen rectangle as the old one.
        if (_cachedTaskbar != layout.TaskbarHwnd)
        {
            _cachedTaskbar = layout.TaskbarHwnd;
            if (_cachedTaskbar != IntPtr.Zero) AttachOwner();
        }
        SetBounds(layout.GapRect ?? Rectangle.Empty, (float)layout.Scale);
    }

    public void SetBounds(Rectangle bounds, float scale)
    {
        if (_disposed) return;
        if (scale <= 0) scale = 1f;
        var boundsChanged = _bounds != bounds;
        var scaleChanged = Math.Abs(_scale - scale) > 0.001f;
        if (!boundsChanged && !scaleChanged && _hwnd != IntPtr.Zero && _style != null &&
            (ShouldShow ? _visible && Native.IsWindowVisible(_hwnd) &&
                Native.GetWindowRect(_hwnd, out var current) && current.ToRectangle() == bounds
                : !_visible && !Native.IsWindowVisible(_hwnd))) return;

        _bounds = bounds;
        _scale = scale;
        if (scaleChanged || _style == null) RebuildStyle();
        ApplyVisibility();
    }

    public void SetContent(string primary, string secondary, bool animate)
    {
        if (_disposed) return;
        primary ??= "";
        secondary ??= "";

        if (!_hasContent)
        {
            _curPrimary = primary;
            _curSecondary = secondary;
            _hasContent = true;
            _animating = false;
            _contentSetTick = NowMs();
            ApplyVisibility();
            return;
        }

        if (_curPrimary == primary && _curSecondary == secondary) return;

        _prevPrimary = _curPrimary;
        _prevSecondary = _curSecondary;
        _curPrimary = primary;
        _curSecondary = secondary;
        _contentSetTick = NowMs();

        if (animate && _settings.Animate && ShouldShow && _style != null)
        {
            _direction = -_direction;
            _animStartTick = NowMs();
            _animating = true;
            RenderFrame();
            UpdateTimer();
        }
        else
        {
            _animating = false;
            if (ShouldShow) RenderFrame();
            UpdateTimer();
        }
    }

    public void Clear()
    {
        if (_disposed) return;
        _hasContent = false;
        _animating = false;
        _prevPrimary = _prevSecondary = _curPrimary = _curSecondary = "";
        ApplyVisibility();
    }

    public void SetSuppressed(bool suppressed)
    {
        if (_disposed || _suppressed == suppressed) return;
        _suppressed = suppressed;
        ApplyVisibility();
    }

    /// <summary>重新把覆盖层提到置顶窗口的最上层（任务栏被点击后可能盖住歌词）。</summary>
    public void ReassertTopmost()
    {
        if (_disposed || !_visible || _hwnd == IntPtr.Zero) return;
        const uint flags = Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER;
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0, flags);
        // HWND_TOP also orders an already-topmost window within its topmost band.
        Native.SetWindowPos(_hwnd, Native.HWND_TOP, 0, 0, 0, 0, flags);
    }

    /// <summary>
    /// 把覆盖层设为 Shell_TrayWnd 的从属窗口（只设 owner，不是 WS_CHILD）：系统保证从属窗口始终在宿主之上，
    /// 点击任务栏时任务栏就不会临时升到歌词上面，从根源上避免“闪一下才回来”。
    /// </summary>
    private void AttachOwner()
    {
        if (_hwnd == IntPtr.Zero) return;
        var taskbar = _cachedTaskbar;
        if (taskbar == IntPtr.Zero || !Native.IsWindow(taskbar))
        {
            taskbar = Native.FindWindow("Shell_TrayWnd", null);
            _cachedTaskbar = taskbar;
        }

        if (taskbar == IntPtr.Zero) return;
        if (WindowNative.GetWindowLongPtr(_hwnd, WindowNative.GWLP_HWNDPARENT) == taskbar) return;
        WindowNative.SetWindowLongPtr(_hwnd, WindowNative.GWLP_HWNDPARENT, taskbar);
    }

    private void OnWindowDestroyed()
    {
        _hwnd = IntPtr.Zero;
        _visible = false;
        _cachedTaskbar = IntPtr.Zero;
        _animating = false;
    }

    /// <summary>
    /// 维持覆盖层与任务栏的关系：窗口若因任务栏宿主销毁被连带关闭则重建并重新挂靠；
    /// 任务栏真的压到覆盖层上方时再补一次置顶（兜底，不抢焦点、不影响开始菜单/托盘弹窗）。
    /// </summary>
    public void EnsureAboveTaskbar() => EnsureAboveTaskbar(Native.GetForegroundWindow());

    internal void EnsureAboveTaskbar(IntPtr foreground)
    {
        if (_disposed) return;
        if (_hwnd == IntPtr.Zero)
        {
            EnsureWindow();
            if (_hwnd == IntPtr.Zero) return;
        }

        AttachOwner();
        // A native hide/owner transition does not modify our cached _visible flag.
        // Reconcile actual visibility even if lyrics and layout haven't changed.
        if (!ShouldShow)
        {
            if (_visible || Native.IsWindowVisible(_hwnd)) ApplyVisibility();
            return;
        }
        if (!_visible || !Native.IsWindowVisible(_hwnd))
        {
            ApplyVisibility();
            if (!_visible) return;
        }

        if ((WindowNative.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64() & Native.WS_EX_TOPMOST) == 0)
        {
            ReassertTopmost();
            return;
        }

        var taskbar = _cachedTaskbar;
        // Protect real shell dropdowns/menus: only an overlapping foreground application
        // (or the taskbar owner itself) can trigger a Z-order correction.
        bool appOverlaps = foreground != IntPtr.Zero && foreground != _hwnd && foreground != taskbar &&
            Native.IsWindowVisible(foreground) && !Native.IsIconic(foreground) &&
            !IsShellPopup(foreground, taskbar) && Native.GetWindowRect(foreground, out var appRect) &&
            appRect.ToRectangle().IntersectsWith(_bounds);
        for (var h = Native.GetWindow(_hwnd, Native.GW_HWNDPREV); h != IntPtr.Zero; h = Native.GetWindow(h, Native.GW_HWNDPREV))
        {
            if (h != taskbar && (!appOverlaps || h != foreground)) continue;
            ReassertTopmost();
            return;
        }
    }

    private static bool IsShellPopup(IntPtr window, IntPtr taskbar)
    {
        var name = Native.ClassNameOf(window);
        if (name is "#32768" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "TaskListThumbnailWnd" or
            "NotifyIconOverflowWindow" or "TopLevelWindowForOverflowXamlIsland" or "Windows.UI.Core.CoreWindow" or
            "Xaml_WindowedPopupClass" or "Progman" or "WorkerW") return true;
        if (taskbar == IntPtr.Zero) return false;
        for (var owner = Native.GetWindow(window, 4 /* GW_OWNER */); owner != IntPtr.Zero; owner = Native.GetWindow(owner, 4))
            if (owner == taskbar) return true;
        return false;
    }

    private void ApplyVisibility()
    {
        if (_hwnd == IntPtr.Zero)
        {
            UpdateTimer();
            return;
        }

        if (ShouldShow)
        {
            Native.SetWindowPos(
                _hwnd, Native.HWND_TOPMOST, _bounds.X, _bounds.Y, _bounds.Width, _bounds.Height,
                Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER | Native.SWP_SHOWWINDOW);
            _visible = Native.IsWindowVisible(_hwnd);
            if (_visible) RenderFrame();
        }
        else if (_visible || Native.IsWindowVisible(_hwnd))
        {
            Native.ShowWindow(_hwnd, Native.SW_HIDE);
            _visible = false;
        }

        UpdateTimer();
    }

    private void EnsureBuffers(int width, int height)
    {
        if (_graphics != null && _bitmap != null && _bitmap.Width == width && _bitmap.Height == height)
        {
            EnsureDib(width, height);
            return;
        }
        _graphics?.Dispose();
        _bitmap?.Dispose();
        _bitmap = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        _bitmap.SetResolution(96f, 96f); // pixels map directly to the UpdateLayeredWindow DIB
        _graphics = Graphics.FromImage(_bitmap);
        _graphics.PageUnit = GraphicsUnit.Pixel;
        _graphics.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceOver;
        _graphics.CompositingQuality = System.Drawing.Drawing2D.CompositingQuality.HighSpeed;
        EnsureDib(width, height);
    }

    /// <summary>
    /// UpdateLayeredWindow 需要一个带 alpha 的 32bpp 设备无关位图。
    /// 不能直接把 GDI+ 位图的 GetHdc() 交给它（不同版本下 alpha 可能被丢弃导致窗口全透明），
    /// 所以单独创建 top-down DIB Section，再把预乘 BGRA 像素逐行拷进去。
    /// </summary>
    private void EnsureDib(int width, int height)
    {
        if (_dibDc != IntPtr.Zero && _dibW == width && _dibH == height) return;
        ReleaseDib();

        _dibDc = Native.CreateCompatibleDC(IntPtr.Zero);
        if (_dibDc == IntPtr.Zero)
        {
            Log.Warn("CreateCompatibleDC 失败: Win32 错误 " + Marshal.GetLastWin32Error());
            return;
        }

        var bmi = new Native.BITMAPINFO
        {
            bmiHeader = new Native.BITMAPINFOHEADER
            {
                biSize = Marshal.SizeOf<Native.BITMAPINFOHEADER>(),
                biWidth = width,
                biHeight = -height, // top-down
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0, // BI_RGB
                biSizeImage = width * height * 4,
            },
        };
        _dibBitmap = Native.CreateDIBSection(_dibDc, ref bmi, 0, out _dibBits, IntPtr.Zero, 0);
        if (_dibBitmap == IntPtr.Zero || _dibBits == IntPtr.Zero)
        {
            Log.Warn("CreateDIBSection 失败: Win32 错误 " + Marshal.GetLastWin32Error());
            ReleaseDib();
            return;
        }

        _dibOld = Native.SelectObject(_dibDc, _dibBitmap);
        _dibW = width;
        _dibH = height;
        _rowBuffer = new byte[width * 4];
    }

    private void ReleaseDib()
    {
        if (_dibDc != IntPtr.Zero)
        {
            if (_dibOld != IntPtr.Zero) Native.SelectObject(_dibDc, _dibOld);
            if (_dibBitmap != IntPtr.Zero) Native.DeleteObject(_dibBitmap);
            Native.DeleteDC(_dibDc);
        }

        _dibDc = _dibBitmap = _dibOld = _dibBits = IntPtr.Zero;
        _dibW = _dibH = 0;
        _rowBuffer = null;
    }

    private bool NeedsMarquee()
    {
        if (_style == null || _graphics == null || !_hasContent) return false;
        return OverlayRenderer.HasOverflow(_graphics, _style, _bounds.Width, _curPrimary, _curSecondary);
    }

    private void UpdateTimer()
    {
        if (_disposed) return;
        var need = _visible && _hasContent && _hwnd != IntPtr.Zero && (_animating || NeedsMarquee());
        if (need)
        {
            if (!_timer.Enabled) _timer.Start();
        }
        else if (_timer.Enabled)
        {
            _timer.Stop();
        }
    }

    private void OnTick()
    {
        if (_disposed) return;
        if (!_visible || !_hasContent)
        {
            UpdateTimer();
            return;
        }

        if (_animating)
        {
            if (NowMs() - _animStartTick >= AnimDurationMs)
            {
                _animating = false;
                RenderFrame();
                UpdateTimer();
            }
            else
            {
                RenderFrame();
            }

            return;
        }

        if (NeedsMarquee()) RenderFrame();
        else UpdateTimer();
    }

    private void RenderFrame()
    {
        if (_disposed || _hwnd == IntPtr.Zero || _style == null || !_hasContent) return;
        var width = _bounds.Width;
        var height = _bounds.Height;
        if (width <= 0 || height <= 0) return;

        EnsureBuffers(width, height);
        var g = _graphics!;
        g.Clear(Color.Transparent);

        var now = NowMs();
        float prevOpacity = 0f, curOpacity = 1f, prevOffset = 0f, curOffset = 0f;
        if (_animating)
        {
            var progress = Math.Clamp((now - _animStartTick) / AnimDurationMs, 0, 1);
            var eased = 1.0 - Math.Pow(1.0 - progress, 3);
            prevOpacity = (float)(1.0 - eased);
            curOpacity = (float)eased;
            var slide = _style.SlideDip * _style.Scale;
            prevOffset = (float)(-_direction * slide * eased);
            curOffset = (float)(_direction * slide * (1.0 - eased));
        }

        var frame = new OverlayFrame
        {
            PrevPrimary = _prevPrimary,
            PrevSecondary = _prevSecondary,
            CurPrimary = _curPrimary,
            CurSecondary = _curSecondary,
            PrevOpacity = prevOpacity,
            CurOpacity = curOpacity,
            PrevOffsetX = prevOffset,
            CurOffsetX = curOffset,
            CurAgeSec = Math.Max(0, (now - _contentSetTick) / 1000.0),
        };

        OverlayRenderer.Draw(g, width, height, _style, frame);
        PushToScreen(width, height);

        var dump = Environment.GetEnvironmentVariable("TLL_DUMP");
        if (!string.IsNullOrEmpty(dump))
        {
            try { _bitmap?.Save(dump, ImageFormat.Png); } catch { /* 调试用途，忽略 */ }
        }
    }

    private void PushToScreen(int width, int height)
    {
        if (_bitmap == null || _dibDc == IntPtr.Zero || _dibBits == IntPtr.Zero || _rowBuffer == null) return;

        // 把 GDI+ 渲染出的预乘 BGRA 位图拷入 DIB Section
        var data = _bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        try
        {
            var rowBytes = width * 4;
            if (_rowBuffer.Length < rowBytes) _rowBuffer = new byte[rowBytes];
            for (var y = 0; y < height; y++)
            {
                var src = IntPtr.Add(data.Scan0, y * data.Stride);
                Marshal.Copy(src, _rowBuffer, 0, rowBytes);
                Marshal.Copy(_rowBuffer, 0, IntPtr.Add(_dibBits, y * rowBytes), rowBytes);
            }
        }
        finally
        {
            _bitmap.UnlockBits(data);
        }

        var size = new Native.SIZE { Cx = width, Cy = height };
        var src2 = new Native.POINT { X = 0, Y = 0 };
        var blend = new Native.BLENDFUNCTION
        {
            BlendOp = Native.AC_SRC_OVER,
            BlendFlags = 0,
            SourceConstantAlpha = 255,
            AlphaFormat = Native.AC_SRC_ALPHA,
        };

        if (!Native.UpdateLayeredWindow(_hwnd, IntPtr.Zero, IntPtr.Zero, ref size, _dibDc, ref src2, 0, ref blend, Native.ULW_ALPHA))
        {
            if (!_updateErrorLogged)
            {
                _updateErrorLogged = true;
                Log.Warn("UpdateLayeredWindow 失败: Win32 错误 " + Marshal.GetLastWin32Error());
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (ReferenceEquals(s_current, this)) s_current = null;
        try
        {
            _timer.Stop();
            _timer.Dispose();
        }
        catch
        {
            // ignore
        }

        if (_hwnd != IntPtr.Zero)
        {
            WindowNative.DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }

        ReleaseDib();
        _graphics?.Dispose();
        _bitmap?.Dispose();
        _style?.Dispose();
        _graphics = null;
        _bitmap = null;
        _style = null;
    }
}
