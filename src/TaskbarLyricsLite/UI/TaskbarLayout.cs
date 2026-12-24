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
}

/// <summary>
/// 计算任务栏上的歌词可用区域：读取任务栏按钮（开始、任务视图、应用图标、托盘等）的矩形，
/// 找出其中最宽的空闲段。思路来自 Taskbar-Lyrics 的 UIAutomation 布局探测，并做了通用化：
/// 不再区分左对齐/居中，而是统一按“占用区间求补集”得到最大空隙。
/// </summary>
public static class TaskbarLayout
{
    private static IUIAutomation? _uia;
    private static bool _uiaErrorLogged;

    public static TaskbarLayoutInfo Detect()
    {
        var hwnd = Native.FindWindow("Shell_TrayWnd", null);
        if (hwnd == IntPtr.Zero || !Native.IsWindowVisible(hwnd)) return new TaskbarLayoutInfo();
        if (!Native.GetWindowRect(hwnd, out var tbRaw)) return new TaskbarLayoutInfo();

        var taskbar = tbRaw.ToRectangle();
        var dpi = 96u;
        try { dpi = Native.GetDpiForWindow(hwnd); } catch { /* ignore */ }
        if (dpi == 0) dpi = 96;
        var scale = dpi / 96.0;

        var info = new TaskbarLayoutInfo { TaskbarHwnd = hwnd, TaskbarRect = taskbar, Scale = scale };

        // 自动隐藏时收起的细条，或非横向任务栏：不显示
        if (taskbar.Height < (int)(22 * scale) || taskbar.Width < taskbar.Height * 3) return info;
        if (taskbar.Width <= 0 || taskbar.Height <= 0) return info;

        var minGap = (int)(140 * scale);
        Rectangle? gap = null;
        var source = "";

        try
        {
            gap = DetectGapUia(hwnd, taskbar, minGap);
            if (gap != null) source = "UIA";
        }
        catch (Exception ex)
        {
            if (!_uiaErrorLogged)
            {
                _uiaErrorLogged = true;
                Log.Warn("UIA 布局探测失败，改用窗口几何回退: " + ex.Message);
            }
        }

        if (gap == null)
        {
            gap = DetectGapFallback(hwnd, taskbar, scale, minGap);
            source = "回退";
        }

        if (gap == null) return info;
        return new TaskbarLayoutInfo
        {
            TaskbarHwnd = hwnd,
            TaskbarRect = taskbar,
            GapRect = gap,
            Scale = scale,
            Source = source,
        };
    }

    private static Rectangle? DetectGapUia(IntPtr hwnd, Rectangle taskbar, int minGap)
    {
        _uia ??= new CUIAutomation();
        var root = _uia.ElementFromHandle(hwnd);
        if (root == null) return null;

        // Win11 任务栏：TaskbarFrame 里是开始/任务视图/应用按钮，而托盘图标（SystemTray.*）
        // 是 InputSite 下与 TaskbarFrame 平级的子元素。所以要枚举整个 InputSite 的后代，
        // 否则空档右边界会一直延伸到屏幕边缘，把托盘区也盖住。
        IUIAutomationElement? frame;
        var byInputSite = _uia.CreatePropertyCondition(UIA_PropertyIds.UIA_ClassNamePropertyId, "Windows.UI.Input.InputSite.WindowClass");
        frame = root.FindFirst(TreeScope.TreeScope_Descendants, byInputSite);
        if (frame == null)
        {
            var byClass = _uia.CreatePropertyCondition(UIA_PropertyIds.UIA_ClassNamePropertyId, "Taskbar.TaskbarFrameAutomationPeer");
            frame = root.FindFirst(TreeScope.TreeScope_Descendants, byClass);
        }
        if (frame == null)
        {
            var byId = _uia.CreatePropertyCondition(UIA_PropertyIds.UIA_AutomationIdPropertyId, "TaskbarFrame");
            frame = root.FindFirst(TreeScope.TreeScope_Descendants, byId);
        }

        if (frame == null) return null;

        var condition = _uia.CreateTrueCondition();
        var elements = frame.FindAll(TreeScope.TreeScope_Descendants, condition);
        if (elements == null) return null;

        var intervals = new List<(int Left, int Right)>();
        var count = elements.Length;
        for (var i = 0; i < count; i++)
        {
            IUIAutomationElement? element;
            try { element = elements.GetElement(i); } catch { continue; }
            if (element == null) continue;

            try
            {
                var controlType = element.CurrentControlType;
                if (controlType != UIA_ControlTypeIds.UIA_ButtonControlTypeId &&
                    controlType != UIA_ControlTypeIds.UIA_EditControlTypeId &&
                    controlType != UIA_ControlTypeIds.UIA_ComboBoxControlTypeId)
                {
                    continue;
                }

                var r = element.CurrentBoundingRectangle;
                var left = Math.Max(taskbar.Left, r.left);
                var right = Math.Min(taskbar.Right, r.right);
                if (right - left < 2) continue;
                if (r.bottom <= taskbar.Top || r.top >= taskbar.Bottom) continue;
                if (r.right - r.left > taskbar.Width * 0.95) continue; // 忽略整行容器
                intervals.Add((left, right));
            }
            catch
            {
                // 元素在枚举过程中消失，忽略
            }
        }

        if (intervals.Count == 0) return null;
        intervals.Sort((a, b) => a.Left.CompareTo(b.Left));

        // 求占用区间的补集，取最宽的空闲段
        var bestLeft = 0;
        var bestWidth = 0;
        var cursor = taskbar.Left;
        foreach (var (left, right) in intervals)
        {
            if (left - cursor >= minGap && left - cursor > bestWidth)
            {
                bestLeft = cursor;
                bestWidth = left - cursor;
            }

            if (right > cursor) cursor = right;
        }

        if (taskbar.Right - cursor >= minGap && taskbar.Right - cursor > bestWidth)
        {
            bestLeft = cursor;
            bestWidth = taskbar.Right - cursor;
        }

        if (bestWidth <= 0) return null;
        return new Rectangle(bestLeft, taskbar.Top, bestWidth, taskbar.Height);
    }

    /// <summary>UIA 不可用时的回退：用托盘窗口与旧版工具栏窗口的矩形估算空档。</summary>
    private static Rectangle? DetectGapFallback(IntPtr hwnd, Rectangle taskbar, double scale, int minGap)
    {
        var tray = Native.FindWindowEx(hwnd, IntPtr.Zero, "TrayNotifyWnd", null);
        if (tray == IntPtr.Zero || !Native.GetWindowRect(tray, out var trayRaw)) return null;

        var trayRect = trayRaw.ToRectangle();
        var right = Math.Min(taskbar.Right, trayRect.Left);
        var left = taskbar.Left;

        // Win11 左对齐任务栏上，ReBarWindow32 的宽度恰好等于已占用按钮的宽度
        var rebar = Native.FindWindowEx(hwnd, IntPtr.Zero, "ReBarWindow32", null);
        if (rebar != IntPtr.Zero && Native.GetWindowRect(rebar, out var rebarRaw))
        {
            var rb = rebarRaw.ToRectangle();
            var startsNearLeft = rb.Left <= taskbar.Left + (int)(140 * scale);
            if (startsNearLeft && rb.Right > taskbar.Left && rb.Right < right - minGap)
                left = Math.Max(left, rb.Right);
        }

        if (right - left < minGap) return null;
        return new Rectangle(left, taskbar.Top, right - left, taskbar.Height);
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
