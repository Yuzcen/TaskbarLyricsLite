using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace TaskbarLyricsLite.UI;

/// <summary>
/// 歌词优先绘制到任务栏子窗口，子窗口未就绪时使用不激活、不接收鼠标的独立覆盖层。
/// 只有歌词内容在变化或需要滚动时才跑计时器，静止时零刷新。
/// </summary>
public sealed class OverlayWindow : IDisposable
{
    private const string ClassName = "TaskbarLyricsLiteOverlay";
    private const double AnimDurationMs = 260;
    private const int TaskbarPresentationChanged = 0x8000 + 55;
    private const int SurfaceRetryMs = 500;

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
    private Bitmap? _cover;

    // 图像由覆盖层接管，仅在 UI 线程替换、绘制和释放。
    internal void SetCover(Bitmap? cover)
    {
        if (_disposed) { cover?.Dispose(); return; }
        if (ReferenceEquals(cover, _cover)) return;
        _cover?.Dispose();
        _cover = cover;
        if (ShouldShow) RenderFrame();
        UpdateTimer();
    }
    private Graphics? _graphics;
    private readonly LayeredBitmap _dib = new();
    private readonly TaskbarSurface _surface;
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
    private TaskbarLayoutInfo _layout = new();
    private long _nextSurfaceRetry;

    public OverlayWindow(AppSettings settings)
    {
        _settings = settings;
        _surface = new TaskbarSurface(() =>
        {
            var hwnd = Volatile.Read(ref _hwnd);
            if (hwnd != IntPtr.Zero) Native.PostMessage(hwnd, TaskbarPresentationChanged, IntPtr.Zero, IntPtr.Zero);
        });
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
            case TaskbarPresentationChanged:
                s_current?.ReconcilePresentation();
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
                // 在悬浮任务栏缩略图触发桌面速览时继续合成歌词。
                var excludeFromPeek = 1;
                var hr = Native.DwmSetWindowAttribute(_hwnd, Native.DWMWA_EXCLUDED_FROM_PEEK, ref excludeFromPeek, sizeof(int));
                if (hr < 0) Log.Warn($"无法将歌词层排除在桌面速览淡出之外: HRESULT 0x{hr:X8}");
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
        var previousParent = SurfaceParent;
        _layout = layout;
        SetBounds(layout.GapRect ?? Rectangle.Empty, (float)layout.Scale);
        if (_visible && previousParent != SurfaceParent) PublishSurface();
    }

    private IntPtr SurfaceParent => !_layout.MonitorRect.IsEmpty && _layout.TaskbarRect.Contains(_bounds)
        ? _layout.TaskbarHwnd : IntPtr.Zero;

    private void PublishSurface()
    {
        var parent = SurfaceParent;
        _surface.Submit(parent, _bounds, parent != IntPtr.Zero ? _dib.Bits : IntPtr.Zero);
        _nextSurfaceRetry = NowMs() + SurfaceRetryMs;
    }

    public void SetBounds(Rectangle bounds, float scale)
    {
        if (_disposed) return;
        if (scale <= 0) scale = 1f;
        var boundsChanged = _bounds != bounds;
        var scaleChanged = Math.Abs(_scale - scale) > 0.001f;
        if (!boundsChanged && !scaleChanged && _hwnd != IntPtr.Zero && _style != null &&
            (ShouldShow ? _visible && (_surface.IsPresenting(SurfaceParent, bounds) ||
                Native.IsWindowVisible(_hwnd) && Native.GetWindowRect(_hwnd, out var current) && current.ToRectangle() == bounds)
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
        if (_disposed || !_visible || !Native.IsWindowVisible(_hwnd) ||
            TaskbarLayout.IsPreviewVisible(_layout.TaskbarHwnd)) return;
        const uint flags = Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER;
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0, flags);
        // HWND_TOP also orders an already-topmost window within its topmost band.
        Native.SetWindowPos(_hwnd, Native.HWND_TOP, 0, 0, 0, 0, flags);
    }

    private void OnWindowDestroyed()
    {
        _hwnd = IntPtr.Zero;
        _visible = false;
        _surface.Submit(IntPtr.Zero, default, IntPtr.Zero);
        _animating = false;
    }

    /// <summary>
    /// 任务栏压到独立覆盖层上方时补一次置顶，不抢焦点。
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

        if (!ShouldShow)
        {
            if (_visible || Native.IsWindowVisible(_hwnd)) ApplyVisibility();
            return;
        }
        if (!_visible) ApplyVisibility();
        if (ReconcilePresentation()) return;
        if (SurfaceParent != IntPtr.Zero && NowMs() >= _nextSurfaceRetry) PublishSurface();

        var taskbar = _layout.TaskbarHwnd;
        if (PopupCoversLyrics(foreground, taskbar)) return;
        if ((WindowNative.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64() & Native.WS_EX_TOPMOST) == 0)
        {
            ReassertTopmost();
            return;
        }

        bool appOverlaps = foreground != IntPtr.Zero && foreground != _hwnd && foreground != taskbar &&
            Native.IsWindowVisible(foreground) && !Native.IsIconic(foreground) &&
            Native.GetWindowRect(foreground, out var appRect) &&
            appRect.ToRectangle().IntersectsWith(_bounds);
        if (IsBelow(taskbar, appOverlaps ? foreground : IntPtr.Zero)) ReassertTopmost();
    }

    // Explorer 可能在前台通知之后才抬高任务栏。只修正实际遮挡，避免与其它置顶程序争抢层级。
    internal void OnDesktopReordered(IntPtr foreground)
    {
        var taskbar = _layout.TaskbarHwnd;
        if (_disposed || !_visible || !ShouldShow || taskbar == IntPtr.Zero) return;
        if (ReconcilePresentation() || !IsBelow(taskbar, IntPtr.Zero) || PopupCoversLyrics(foreground, taskbar)) return;
        ReassertTopmost();
    }

    private bool PopupCoversLyrics(IntPtr foreground, IntPtr taskbar) =>
        foreground != IntPtr.Zero && foreground != taskbar && IsShellPopup(foreground, taskbar) &&
        Native.IsWindowVisible(foreground) && Native.GetWindowRect(foreground, out var rect) &&
        rect.ToRectangle().IntersectsWith(_bounds);

    private bool IsBelow(IntPtr taskbar, IntPtr app)
    {
        for (var h = Native.GetWindow(_hwnd, Native.GW_HWNDPREV); h != IntPtr.Zero; h = Native.GetWindow(h, Native.GW_HWNDPREV))
            if (h == taskbar || h == app) return true;
        return false;
    }

    private static bool IsShellPopup(IntPtr window, IntPtr taskbar)
    {
        var name = Native.ClassNameOf(window);
        if (name is "#32768" or "Shell_SecondaryTrayWnd" or "TaskListThumbnailWnd" or
            "NotifyIconOverflowWindow" or "TopLevelWindowForOverflowXamlIsland" or "Windows.UI.Core.CoreWindow" or
            "Xaml_WindowedPopupClass") return true;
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
            _visible = true;
            RenderFrame();
        }
        else if (_visible || Native.IsWindowVisible(_hwnd))
        {
            HideFallback();
            _visible = false;
            _surface.Submit(IntPtr.Zero, default, IntPtr.Zero);
        }

        UpdateTimer();
    }

    private void HideFallback()
    {
        if (Native.IsWindowVisible(_hwnd)) Native.ShowWindow(_hwnd, Native.SW_HIDE);
    }

    // 等栏内窗口已经提交可见帧后再撤下独立覆盖层。
    private bool ReconcilePresentation(bool newFrame = false)
    {
        if (_disposed || !_visible || !ShouldShow) return false;
        if (_surface.IsPresenting(SurfaceParent, _bounds))
        {
            HideFallback();
            return true;
        }

        var shown = Native.IsWindowVisible(_hwnd);
        if (_dib.Bits != IntPtr.Zero && (newFrame || !shown) && !_dib.Present(_hwnd) && !_updateErrorLogged)
        {
            _updateErrorLogged = true;
            Log.Warn("UpdateLayeredWindow 失败: Win32 错误 " + Marshal.GetLastWin32Error());
        }
        if (!shown || !Native.GetWindowRect(_hwnd, out var current) || current.ToRectangle() != _bounds)
        {
            var ordering = TaskbarLayout.IsPreviewVisible(_layout.TaskbarHwnd) ? Native.SWP_NOZORDER : 0;
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, _bounds.X, _bounds.Y, _bounds.Width, _bounds.Height,
                Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER | Native.SWP_SHOWWINDOW | ordering);
        }
        return false;
    }

    private void EnsureBuffers(int width, int height)
    {
        if (_graphics != null && _bitmap != null && _bitmap.Width == width && _bitmap.Height == height) return;
        _graphics?.Dispose();
        _bitmap?.Dispose();
        _bitmap = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        _bitmap.SetResolution(96f, 96f); // pixels map directly to the UpdateLayeredWindow DIB
        _graphics = Graphics.FromImage(_bitmap);
        _graphics.PageUnit = GraphicsUnit.Pixel;
        _graphics.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceOver;
        _graphics.CompositingQuality = System.Drawing.Drawing2D.CompositingQuality.HighSpeed;
    }

    private bool NeedsMarquee()
    {
        if (_style == null || _graphics == null || !_hasContent) return false;
        return _bounds.Width > 0 && _bounds.Height > 0 &&
            OverlayRenderer.Measure(_graphics, _bounds.Width, _bounds.Height, _style,
                _curPrimary, _curSecondary, _cover != null).Overflow;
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
            Cover = _cover,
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
        if (_bitmap == null || !_dib.Ensure(width, height))
        {
            if (!_updateErrorLogged) Log.Warn("无法创建歌词位图");
            _updateErrorLogged = true;
            return;
        }

        // 把 GDI+ 渲染出的预乘 BGRA 位图拷入 DIB Section
        var data = _bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        try
        {
            var rowBytes = width * 4;
            if (_rowBuffer == null || _rowBuffer.Length < rowBytes) _rowBuffer = new byte[rowBytes];
            for (var y = 0; y < height; y++)
            {
                var src = IntPtr.Add(data.Scan0, y * data.Stride);
                Marshal.Copy(src, _rowBuffer, 0, rowBytes);
                Marshal.Copy(_rowBuffer, 0, IntPtr.Add(_dib.Bits, y * rowBytes), rowBytes);
            }
        }
        finally
        {
            _bitmap.UnlockBits(data);
        }

        PublishSurface();
        ReconcilePresentation(newFrame: true);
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

        _surface.Dispose();
        _dib.Dispose();
        _graphics?.Dispose();
        _bitmap?.Dispose();
        _style?.Dispose();
        _cover?.Dispose();
        _cover = null;
        _graphics = null;
        _bitmap = null;
        _style = null;
    }
}
