namespace TaskbarLyricsLite.UI;

/// <summary>Only watch geometry/structure events in the primary taskbar's own process and UI thread.</summary>
internal sealed class TaskbarLayoutSignals : IDisposable
{
    private readonly Action _invalidate;
    private readonly Native.WinEventDelegate _callback;
    private IntPtr _taskbar, _structureHook, _positionHook;

    internal TaskbarLayoutSignals(Action invalidate)
    {
        _invalidate = invalidate;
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
    }

    private void OnEvent(IntPtr hook, uint kind, IntPtr window, int obj, int child, uint thread, uint time)
    {
        // Out-of-context callbacks arrive on the installing message-loop thread. No UIA calls here.
        if (_taskbar != IntPtr.Zero && window != IntPtr.Zero &&
            (window == _taskbar || Native.IsChild(_taskbar, window))) _invalidate();
    }

    private void Detach()
    {
        _taskbar = IntPtr.Zero;
        if (_structureHook != IntPtr.Zero) Native.UnhookWinEvent(_structureHook);
        if (_positionHook != IntPtr.Zero) Native.UnhookWinEvent(_positionHook);
        _structureHook = _positionHook = IntPtr.Zero;
    }

    public void Dispose() => Detach();
}
