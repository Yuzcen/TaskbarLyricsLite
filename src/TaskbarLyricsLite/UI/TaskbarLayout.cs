using System.Drawing;
using System.Runtime.InteropServices;
using Interop.UIAutomationClient;

namespace TaskbarLyricsLite.UI;

public sealed class TaskbarLayoutInfo
{
    public IntPtr TaskbarHwnd { get; init; }
    public Rectangle TaskbarRect { get; init; }
    public Rectangle? GapRect { get; init; }
    public double Scale { get; init; } = 1.0;
    public string Source { get; init; } = "";
    internal bool Incomplete { get; init; }
}

/// <summary>在主屏任务栏可见控件之间选取安全的歌词区域。失败不等于空白。</summary>
public static class TaskbarLayout
{
    private static IUIAutomation? _uia;
    private static IUIAutomationCondition? _frameCondition, _controlsCondition;
    private static IUIAutomationCacheRequest? _cache;
    private static bool _uiaErrorLogged;

    public static TaskbarLayoutInfo Detect() => Detect(null);

    internal static TaskbarLayoutInfo Detect(TaskbarLayoutInfo? previous)
    {
        var hwnd = Native.FindWindow("Shell_TrayWnd", null);
        if (hwnd == IntPtr.Zero || !Native.IsWindowVisible(hwnd) ||
            !Native.GetWindowRect(hwnd, out var raw)) return new TaskbarLayoutInfo();
        var bar = raw.ToRectangle();
        var dpi = Native.GetDpiForWindow(hwnd);
        var scale = (dpi == 0 ? 96 : dpi) / 96d;
        TaskbarLayoutInfo Result(string source, Rectangle? gap = null, bool incomplete = false) =>
            new() { TaskbarHwnd = hwnd, TaskbarRect = bar, Scale = scale, GapRect = gap, Source = source, Incomplete = incomplete };

        var monitor = Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST);
        var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
        if (monitor == IntPtr.Zero || !Native.GetMonitorInfo(monitor, ref mi) ||
            !TaskbarGap.IsExposed(bar, mi.rcMonitor.ToRectangle(), scale))
            return Result("任务栏未展开");
        bar = Rectangle.Intersect(bar, mi.rcMonitor.ToRectangle());

        var minimum = (int)Math.Ceiling(140 * scale);
        var previousGap = previous?.TaskbarHwnd == hwnd && previous.TaskbarRect == bar &&
            previous.Scale == scale ? previous.GapRect : null;
        var tray = VisibleChildRect(hwnd, "TrayNotifyWnd", bar);
        List<Rectangle>? controls = null;
        try
        {
            if (TryReadControls(hwnd, bar, tray, out var occupied)) controls = occupied;
        }
        catch (Exception ex)
        {
            if (!_uiaErrorLogged) { _uiaErrorLogged = true; Log.Warn("任务栏 UIA 暂不可用: " + ex.Message); }
        }

        var modern = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
        var rebar = controls == null && !modern ? VisibleChildRect(hwnd, "ReBarWindow32", bar) : null;
        var measured = TaskbarGap.Resolve(bar, controls, minimum, previousGap, scale, modern, rebar, tray);
        return Result(measured.Source, measured.Gap, measured.Incomplete);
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
        _uia ??= new CUIAutomation();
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
    public static bool IsForegroundFullscreen(IntPtr taskbarHwnd)
    {
        var fg = Native.GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        if (taskbarHwnd != IntPtr.Zero && fg == taskbarHwnd) return false;

        var className = Native.ClassNameOf(fg);
        if (className is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;
        if (!Native.GetWindowRect(fg, out var fgRaw)) return false;
        var r = fgRaw.ToRectangle();
        if (r.Width <= 0 || r.Height <= 0) return false;

        var anchor = taskbarHwnd != IntPtr.Zero ? taskbarHwnd : fg;
        var monitor = Native.MonitorFromWindow(anchor, Native.MONITOR_DEFAULTTONEAREST);
        var fgMonitor = Native.MonitorFromWindow(fg, Native.MONITOR_DEFAULTTONEAREST);
        if (monitor == IntPtr.Zero || monitor != fgMonitor) return false;

        var info = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
        if (!Native.GetMonitorInfo(monitor, ref info)) return false;
        var m = info.rcMonitor;
        return r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;
    }
}
