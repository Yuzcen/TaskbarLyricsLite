namespace TaskbarLyricsLite.UI;

/// <summary>任务栏几何变化合并测量，桌面顶层窗口重排单独处理。</summary>
internal sealed class TaskbarLayoutSignals : IDisposable
{
    private readonly Action _invalidate;
    private readonly Action _desktopReordered;
    private readonly IntPtr _desktop = Native.GetDesktopWindow();
    private readonly Native.WinEventDelegate _callback;
    private IntPtr _taskbar, _structureHook, _positionHook, _orderHook;

    internal TaskbarLayoutSignals(Action invalidate, Action desktopReordered)
    {
        _invalidate = invalidate;
        _desktopReordered = desktopReordered;
        _callback = OnEvent;
    }

    internal void Track(IntPtr taskbar)
    {
        if (_taskbar == taskbar) return;
        Detach();
        if (taskbar == IntPtr.Zero) return;
        var thread = Native.GetWindowThreadProcessId(taskbar, out var process);
        if (thread == 0 || process == 0) return;
        _taskbar = taskbar;
        const uint flags = Native.WINEVENT_OUTOFCONTEXT | Native.WINEVENT_SKIPOWNPROCESS;
        _structureHook = Native.SetWinEventHook(Native.EVENT_OBJECT_CREATE, Native.EVENT_OBJECT_REORDER,
            IntPtr.Zero, _callback, process, thread, flags);
        _positionHook = Native.SetWinEventHook(Native.EVENT_OBJECT_LOCATIONCHANGE, Native.EVENT_OBJECT_LOCATIONCHANGE,
            IntPtr.Zero, _callback, process, thread, flags);
        // 顶层窗口顺序改变时，事件目标是桌面，触发线程也可能不属于任务栏。
        _orderHook = Native.SetWinEventHook(Native.EVENT_OBJECT_REORDER, Native.EVENT_OBJECT_REORDER,
            IntPtr.Zero, _callback, 0, 0, flags);
    }

    private void OnEvent(IntPtr hook, uint kind, IntPtr window, int obj, int child, uint thread, uint time)
    {
        // Out-of-context callbacks arrive on the installing message-loop thread. No UIA calls here.
        if (_taskbar == IntPtr.Zero || window == IntPtr.Zero) return;
        if (hook == _orderHook)
        {
            OnReorder(window, obj);
            return;
        }
        if (window == _taskbar || Native.IsChild(_taskbar, window)) _invalidate();
    }

    internal void OnReorder(IntPtr window, int obj)
    {
        if (window == _desktop && obj == Native.OBJID_CLIENT) _desktopReordered();
    }

    private void Detach()
    {
        _taskbar = IntPtr.Zero;
        if (_structureHook != IntPtr.Zero) Native.UnhookWinEvent(_structureHook);
        if (_positionHook != IntPtr.Zero) Native.UnhookWinEvent(_positionHook);
        if (_orderHook != IntPtr.Zero) Native.UnhookWinEvent(_orderHook);
        _structureHook = _positionHook = _orderHook = IntPtr.Zero;
    }

    public void Dispose() => Detach();
}
