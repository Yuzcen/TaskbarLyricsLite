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
    private readonly LayeredBitmap _dib = new();
    private readonly TaskbarSurface _surface = new();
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
    private bool _mirroring;
    private bool _trayDragging;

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
        var changed = _layout.TaskbarHwnd != layout.TaskbarHwnd;
        _layout = layout;
        if (changed) _trayDragging = false;
        SetBounds(layout.GapRect ?? Rectangle.Empty, (float)layout.Scale);
        UpdateSurface(Native.GetForegroundWindow(), ReadTrayDragState(), changed);
    }

    private bool ReadTrayDragState() => _trayDragging = TaskbarLayout.IsTrayDragActive(_layout.TaskbarHwnd, _trayDragging);

    // 托盘拖动或缩略图显示时，如果任务栏盖住独立歌词层，由栏内副本接手。
    internal void UpdateSurface(IntPtr foreground, bool trayDragging, bool changed = false)
    {
        if (!_visible || !ShouldShow) return;
        var taskbar = _layout.TaskbarHwnd;
        var raised = TaskbarLayout.IsInSystemBand(taskbar);
        var shellInteraction = trayDragging || TaskbarLayout.IsPreviewVisible(taskbar);
        var covered = !raised && (_mirroring || shellInteraction) && IsBelow(taskbar, IntPtr.Zero);
        var mirror = raised || (shellInteraction && (covered || _mirroring));
        if (!mirror && _mirroring && covered)
        {
            // 先恢复独立歌词层，等它回到任务栏上方再撤下副本。
            if (!PopupCoversLyrics(foreground, taskbar)) ReassertTopmost();
            mirror = IsBelow(taskbar, IntPtr.Zero);
        }
        if (changed || mirror != _mirroring)
        {
            _mirroring = mirror;
            PublishSurface();
            if (!mirror && !changed) LayoutEnvironmentChanged?.Invoke();
        }
    }

    private void PublishSurface()
    {
        var parent = _layout.TaskbarHwnd;
        if (_layout.MonitorRect.IsEmpty || !_layout.TaskbarRect.Contains(_bounds)) parent = IntPtr.Zero;
        _surface.Submit(parent, _bounds, parent != IntPtr.Zero && _mirroring ? _dib.Bits : IntPtr.Zero);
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
        if (_disposed || !_visible || _hwnd == IntPtr.Zero ||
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
        _mirroring = false;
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

        UpdateSurface(foreground, ReadTrayDragState());
        // A native hide does not modify our cached _visible flag.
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

        var taskbar = _layout.TaskbarHwnd;
        if (_mirroring || PopupCoversLyrics(foreground, taskbar)) return;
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
        UpdateSurface(foreground, ReadTrayDragState());
        if (_mirroring || !IsBelow(taskbar, IntPtr.Zero) || PopupCoversLyrics(foreground, taskbar)) return;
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
            // A resized or restored overlay may update its bounds during a taskbar
            // preview, but must leave the shell's window order alone.
            var ordering = _mirroring || TaskbarLayout.IsPreviewVisible(_layout.TaskbarHwnd) ? Native.SWP_NOZORDER : 0;
            Native.SetWindowPos(
                _hwnd, Native.HWND_TOPMOST, _bounds.X, _bounds.Y, _bounds.Width, _bounds.Height,
                Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER | Native.SWP_SHOWWINDOW | ordering);
            _visible = Native.IsWindowVisible(_hwnd);
            if (_visible) RenderFrame();
        }
        else if (_visible || Native.IsWindowVisible(_hwnd))
        {
            Native.ShowWindow(_hwnd, Native.SW_HIDE);
            _visible = false;
            _mirroring = false;
            _surface.Submit(IntPtr.Zero, default, IntPtr.Zero);
        }

        UpdateTimer();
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
        if (!_dib.Present(_hwnd))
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

        _surface.Dispose();
        _dib.Dispose();
        _graphics?.Dispose();
        _bitmap?.Dispose();
        _style?.Dispose();
        _graphics = null;
        _bitmap = null;
        _style = null;
    }
}
