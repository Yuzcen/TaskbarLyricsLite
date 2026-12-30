using System.Drawing;
using System.Runtime.InteropServices;
using Interop.UIAutomationClient;

namespace TaskbarLyricsLite.UI;

public sealed class TaskbarLayoutInfo
{
    public IntPtr TaskbarHwnd { get; init; }
    public Rectangle TaskbarRect { get; init; }
    public Rectangle MonitorRect { get; init; }
    public Rectangle? GapRect { get; init; }
    internal bool PreferCenter { get; init; } = true;
    internal bool AutoAvoid { get; init; } = true;
    public double Scale { get; init; } = 1.0;
    public string Source { get; init; } = "";
    internal bool Incomplete { get; init; }
}

/// <summary>在主屏任务栏可见控件之间选取安全的歌词区域。失败不等于空白。</summary>
public static class TaskbarLayout
{
    private const string ModernThumbnailClass = "XamlExplorerHostIslandWindow";
    private const string ClassicThumbnailClass = "TaskListThumbnailWnd";
    private static IUIAutomation? _uia;
    private static IUIAutomationCondition? _frameCondition, _controlsCondition;
    private static IUIAutomationCacheRequest? _cache;
    private static bool _uiaErrorLogged;

    public static TaskbarLayoutInfo Detect() => Detect(null, true, true);

    // 只读比较，绝不改变系统窗口的层级。部分 Windows 版本不导出此入口。
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool GetWindowBand(IntPtr hwnd, out uint band);
    private static bool _bandUnavailable;

    internal static bool IsInSystemBand(IntPtr window)
    {
        if (_bandUnavailable || window == IntPtr.Zero) return false;
        try
        {
            // 默认桌面为 0/1。打开开始菜单或通知区域时，Explorer 可将任务栏提升到系统专用层。
            return GetWindowBand(window, out var band) && band > 1;
        }
        catch (EntryPointNotFoundException) { _bandUnavailable = true; return false; }
    }

    internal static bool IsPreviewVisible(IntPtr taskbar)
    {
        if (taskbar == IntPtr.Zero || Native.GetWindowThreadProcessId(taskbar, out var explorer) == 0)
            return false;

        // Windows 11 的缩略图可能显示在更高层的 XAML 宿主中，悬浮时不一定取得前台焦点。
        return ExplorerPopupVisible(ModernThumbnailClass, explorer) ||
               ExplorerPopupVisible(ClassicThumbnailClass, explorer);
    }

    private static bool ExplorerPopupVisible(string className, uint explorer)
    {
        for (var hwnd = Native.FindWindowEx(IntPtr.Zero, IntPtr.Zero, className, null);
             hwnd != IntPtr.Zero;
             hwnd = Native.FindWindowEx(IntPtr.Zero, hwnd, className, null))
        {
            if (Native.IsWindowVisible(hwnd) && !Native.IsIconic(hwnd) &&
                Native.GetWindowThreadProcessId(hwnd, out var owner) != 0 && owner == explorer) return true;
        }
        return false;
    }

    private static IntPtr VisibleOverflow()
    {
        var popup = Native.FindWindow("TopLevelWindowForOverflowXamlIsland", null);
        if (popup == IntPtr.Zero || !Native.IsWindowVisible(popup))
            popup = Native.FindWindow("NotifyIconOverflowWindow", null);
        return popup != IntPtr.Zero && Native.IsWindowVisible(popup) ? popup : IntPtr.Zero;
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Native.POINT point);

    // 折叠面板可能在拖动途中关闭，已经开始的拖动要等到松开鼠标才结束。
    internal static bool IsTrayDragActive(IntPtr taskbar, bool continuing = false)
    {
        if (taskbar == IntPtr.Zero || (GetAsyncKeyState(SystemInformation.MouseButtonsSwapped ? 2 : 1) & 0x8000) == 0)
            return false;
        if (continuing) return true;
        if (!GetCursorPos(out var pointer)) return false;

        bool ContainsPointer(IntPtr window) => window != IntPtr.Zero && Native.IsWindowVisible(window) &&
            Native.GetWindowRect(window, out var bounds) && bounds.ToRectangle().Contains(pointer.X, pointer.Y);

        return ContainsPointer(VisibleOverflow()) ||
               ContainsPointer(Native.FindWindowEx(taskbar, IntPtr.Zero, "TrayNotifyWnd", null));
    }

    internal static TaskbarLayoutInfo Detect(TaskbarLayoutInfo? previous, bool preferCenter, bool autoAvoid)
    {
        // UI Automation returns physical pixels. Force the same coordinate space for Win32 screen
        // geometry, even when reached through a callback or a diagnostic tool with a different context.
        var original = Native.SetThreadDpiAwarenessContext(Native.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        try { return DetectPhysical(previous, preferCenter, autoAvoid); }
        finally { if (original != IntPtr.Zero) Native.SetThreadDpiAwarenessContext(original); }
    }

    private static TaskbarLayoutInfo DetectPhysical(TaskbarLayoutInfo? previous, bool preferCenter, bool autoAvoid)
    {
        var hwnd = Native.FindWindow("Shell_TrayWnd", null);
        if (hwnd == IntPtr.Zero || !Native.IsWindowVisible(hwnd) ||
            !Native.GetWindowRect(hwnd, out var raw)) return new TaskbarLayoutInfo();
        var bar = raw.ToRectangle();
        var dpi = Native.GetDpiForWindow(hwnd);
        var scale = (dpi == 0 ? 96 : dpi) / 96d;
        var monitorRect = Rectangle.Empty;
        TaskbarLayoutInfo Result(string source, Rectangle? gap = null, bool incomplete = false) =>
            new() { TaskbarHwnd = hwnd, TaskbarRect = bar, MonitorRect = monitorRect, Scale = scale,
                GapRect = gap, Source = source, Incomplete = incomplete, PreferCenter = preferCenter, AutoAvoid = autoAvoid };

        var monitor = Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST);
        var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
        if (dpi == 0 || monitor == IntPtr.Zero || !Native.GetMonitorInfo(monitor, ref mi))
            return Result("等待屏幕尺寸", incomplete: true);
        monitorRect = mi.rcMonitor.ToRectangle();
        if (!TaskbarGap.IsExposed(bar, monitorRect, scale)) return Result("任务栏未展开");
        bar = Rectangle.Intersect(bar, monitorRect);
        bool GeometryStable()
        {
            // Do not apply rectangles from before a resolution/DPI transition to the new screen.
            var now = new Native.MONITORINFO { cbSize = mi.cbSize };
            return Native.GetDpiForWindow(hwnd) == dpi && Native.GetWindowRect(hwnd, out var latest) &&
                latest.ToRectangle() == raw.ToRectangle() && Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST) == monitor &&
                Native.GetMonitorInfo(monitor, ref now) && now.rcMonitor.ToRectangle() == monitorRect;
        }

        var minimum = (int)Math.Ceiling(140 * scale);
        if (!autoAvoid)
        {
            var fixedCenter = TaskbarGap.Resolve(bar, null, minimum, null, scale, true, null, null, true, false);
            return GeometryStable() ? Result(fixedCenter.Source, fixedCenter.Gap) : Result("等待屏幕尺寸");
        }

        var previousGap = previous?.TaskbarHwnd == hwnd && previous.TaskbarRect == bar && previous.MonitorRect == monitorRect &&
            previous.Scale == scale && previous.PreferCenter == preferCenter && previous.AutoAvoid == autoAvoid ? previous.GapRect : null;
        // 面板展开期间只复用同一任务栏、同一屏幕及 DPI 的测量，避免反复查询正在重排的 Explorer。
        if (previousGap.HasValue && (IsInSystemBand(hwnd) || IsPreviewVisible(hwnd) || IsTrayDragActive(hwnd)) &&
            GeometryStable()) return previous!;
        var tray = VisibleChildRect(hwnd, "TrayNotifyWnd", bar);
        List<Rectangle>? controls = null;
        try
        {
            if (TryReadControls(hwnd, bar, tray, out var occupied))
            {
                controls = occupied;
                _uiaErrorLogged = false;
            }
        }
        catch (TimeoutException) { throw; } // 交由调度器退避，避免立即重试
        catch (Exception ex)
        {
            if (!_uiaErrorLogged) { _uiaErrorLogged = true; Log.Warn($"任务栏 UIA 暂不可用 (0x{ex.HResult:X8}) {ex.Message}"); }
        }

        var modern = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
        var rebar = controls == null && !modern ? VisibleChildRect(hwnd, "ReBarWindow32", bar) : null;
        var measured = TaskbarGap.Resolve(bar, controls, minimum, previousGap, scale, modern, rebar, tray, preferCenter);
        return GeometryStable() ? Result(measured.Source, measured.Gap, measured.Incomplete) : Result("等待屏幕尺寸");
    }

    private static Rectangle? VisibleChildRect(IntPtr parent, string className, Rectangle bar)
    {
        var hwnd = Native.FindWindowEx(parent, IntPtr.Zero, className, null);
        if (hwnd == IntPtr.Zero || !Native.IsWindowVisible(hwnd) || !Native.GetWindowRect(hwnd, out var raw)) return null;
        var r = Rectangle.Intersect(bar, raw.ToRectangle());
        return r.Width > 0 && r.Height > 0 ? r : null;
    }

    private static bool TryReadControls(IntPtr hwnd, Rectangle bar, Rectangle? tray, out List<Rectangle> occupied)
    {
        occupied = new List<Rectangle>();
        _uia ??= new CUIAutomation8 { ConnectionTimeout = 500, TransactionTimeout = 500 };
        _frameCondition ??= _uia.CreateOrConditionFromArray(new[] {
            _uia.CreatePropertyCondition(UIA_PropertyIds.UIA_ClassNamePropertyId, "Windows.UI.Input.InputSite.WindowClass"),
            _uia.CreatePropertyCondition(UIA_PropertyIds.UIA_ClassNamePropertyId, "Taskbar.TaskbarFrameAutomationPeer"),
            _uia.CreatePropertyCondition(UIA_PropertyIds.UIA_AutomationIdPropertyId, "TaskbarFrame")
        });
        var root = _uia.ElementFromHandle(hwnd);
        var frame = root?.FindFirst(TreeScope.TreeScope_Children, _frameCondition) ??
                    root?.FindFirst(TreeScope.TreeScope_Descendants, _frameCondition);
        if (frame == null) return false;

        _controlsCondition ??= _uia.CreateOrConditionFromArray(new[] {
            UIA_ControlTypeIds.UIA_ButtonControlTypeId, UIA_ControlTypeIds.UIA_EditControlTypeId,
            UIA_ControlTypeIds.UIA_ComboBoxControlTypeId, UIA_ControlTypeIds.UIA_SplitButtonControlTypeId,
            UIA_ControlTypeIds.UIA_ListItemControlTypeId, UIA_ControlTypeIds.UIA_TabItemControlTypeId,
            UIA_ControlTypeIds.UIA_CheckBoxControlTypeId, UIA_ControlTypeIds.UIA_RadioButtonControlTypeId
        }.Select(id => _uia.CreatePropertyCondition(UIA_PropertyIds.UIA_ControlTypePropertyId, id)).ToArray());
        if (_cache == null)
        {
            var cache = _uia.CreateCacheRequest();
            cache.TreeScope = TreeScope.TreeScope_Element;
            cache.AutomationElementMode = AutomationElementMode.AutomationElementMode_None;
            cache.AddProperty(UIA_PropertyIds.UIA_BoundingRectanglePropertyId);
            cache.AddProperty(UIA_PropertyIds.UIA_IsOffscreenPropertyId);
            cache.AddProperty(UIA_PropertyIds.UIA_ClassNamePropertyId);
            _cache = cache;
        }

        // 同一次快照中获取坐标（不读取控件名称），避免切换窗口动画期间逐个跨进程读取不同帧。
        var elements = frame.FindAllBuildCache(TreeScope.TreeScope_Descendants, _controlsCondition, _cache);
        if (elements == null) return false;
        var hasTaskControl = false;
        Rectangle? trayControls = null;
        if (tray is { } trayRect) occupied.Add(trayRect); // 包含时钟、折叠区等未逐个暴露的控件
        for (int i = 0, n = elements.Length; i < n; i++)
        {
            var e = elements.GetElement(i);
            if (e == null) return false;
            if (e.CachedIsOffscreen != 0) continue;
            var b = e.CachedBoundingRectangle;
            var r = Rectangle.Intersect(bar, Rectangle.FromLTRB(b.left, b.top, b.right, b.bottom));
            if (r.Width <= 0 || r.Height <= 0) continue;
            occupied.Add(r);
            if ((e.CachedClassName ?? "").StartsWith("SystemTray.", StringComparison.Ordinal))
                trayControls = trayControls.HasValue ? Rectangle.Union(trayControls.Value, r) : r;
            else if (tray == null || !tray.Value.IntersectsWith(r)) hasTaskControl = true;
        }
        if (!tray.HasValue && trayControls is { } system)
        {
            // Native tray absent: reserve the whole edge containing the observed tray buttons.
            var atRight = system.Left + system.Width / 2 >= bar.Left + bar.Width / 2;
            occupied.Add(Rectangle.FromLTRB(atRight ? system.Left : bar.Left, bar.Top,
                atRight ? bar.Right : system.Right, bar.Bottom));
        }
        return hasTaskControl && (tray.HasValue || trayControls.HasValue);
    }

    /// <summary>前台窗口是否在任务栏所在显示器上全屏（用于全屏时自动隐藏歌词）。</summary>
    public static bool IsForegroundFullscreen(IntPtr taskbarHwnd) => IsFullscreenWindow(Native.GetForegroundWindow(), taskbarHwnd);

    internal static bool IsFullscreenWindow(IntPtr window, IntPtr taskbarHwnd)
    {
        if (window == IntPtr.Zero || window == taskbarHwnd || !Native.IsWindowVisible(window) ||
            Native.IsIconic(window)) return false;
        var className = Native.ClassNameOf(window);
        if (className is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;

        // 点击缩略图时，Explorer 可能短暂激活一个覆盖整个屏幕的预览宿主。
        if (className is (ModernThumbnailClass or ClassicThumbnailClass) && taskbarHwnd != IntPtr.Zero &&
            Native.GetWindowThreadProcessId(taskbarHwnd, out var explorer) != 0 &&
            Native.GetWindowThreadProcessId(window, out var owner) != 0 && owner == explorer) return false;

        // 开始菜单和搜索有时报告整个屏幕为窗口边界。仍要对普通桌面层的全屏应用生效。
        if (className is ("Windows.UI.Core.CoreWindow" or "Xaml_WindowedPopupClass" or
            "TopLevelWindowForOverflowXamlIsland" or "NotifyIconOverflowWindow") && IsInSystemBand(window)) return false;

        // Ordinary maximized windows can cover rcMonitor by their *invisible* borders, or when
        // auto-hide makes rcWork equal rcMonitor. A framed window is not a fullscreen presentation.
        var style = WindowNative.GetWindowLongPtr(window, Native.GWL_STYLE).ToInt64();
        if ((style & Native.WS_CAPTION) == Native.WS_CAPTION && (style & unchecked((uint)Native.WS_POPUP)) == 0) return false;

        var original = Native.SetThreadDpiAwarenessContext(Native.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        try
        {
            if (Native.DwmGetWindowAttribute(window, Native.DWMWA_EXTENDED_FRAME_BOUNDS,
                    out var rect, Marshal.SizeOf<Native.RECT>()) != 0 ||
                rect.Right <= rect.Left || rect.Bottom <= rect.Top)
            {
                if (!Native.GetWindowRect(window, out rect)) return false;
            }
            var r = rect.ToRectangle();
            if (r.Width <= 0 || r.Height <= 0) return false;
            var monitor = Native.MonitorFromWindow(taskbarHwnd != IntPtr.Zero ? taskbarHwnd : window, Native.MONITOR_DEFAULTTONEAREST);
            if (monitor == IntPtr.Zero || monitor != Native.MonitorFromWindow(window, Native.MONITOR_DEFAULTTONEAREST)) return false;
            var info = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
            if (!Native.GetMonitorInfo(monitor, ref info)) return false;
            var m = info.rcMonitor;
            return r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;
        }
        finally { if (original != IntPtr.Zero) Native.SetThreadDpiAwarenessContext(original); }
    }
}
