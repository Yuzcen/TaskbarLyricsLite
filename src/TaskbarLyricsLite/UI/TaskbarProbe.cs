namespace TaskbarLyricsLite.UI;

/// <summary>由界面线程调度。UIA 在 MTA 线程池执行，同时最多保留一个跨进程查询。</summary>
internal sealed class TaskbarProbe
{
    private Task? _expired;
    private bool _busy;
    private long _retryAfter;

    internal async Task<TaskbarLayoutInfo?> MeasureAsync(Func<TaskbarLayoutInfo> measure, int timeoutMs = 1500)
    {
        // WaitAsync 超时不能取消已进入 COM 的调用。等它真正结束才允许再次探测。
        if (_busy || _expired is { IsCompleted: false } || Environment.TickCount64 < _retryAfter) return null;
        _ = _expired?.Exception; // 观察已超时任务的迟到异常，丢弃旧结果
        _expired = null;
        _busy = true;
        var work = Task.Run(measure);
        try
        {
            return await work.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs));
        }
        catch (TimeoutException)
        {
            _expired = work;
            _retryAfter = Environment.TickCount64 + 5000;
            throw;
        }
        finally { _busy = false; }
    }
}
