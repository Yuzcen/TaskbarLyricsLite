namespace TaskbarLyricsLite.Smtc;

/// <summary>按单调时钟插值。进度条只有像素精度，平常的取整误差不应让歌词来回跳。</summary>
internal sealed class PlaybackClock
{
    private long _tick, _lastPixel = -1;
    private double _position, _rate;
    private long _duration;
    private bool _calibrated;
    internal long At(long now) => (long)Math.Round(Math.Min(_duration > 0 ? _duration : long.MaxValue,
        _position + Math.Max(0, now - _tick) * _rate));

    internal long Update(long now, bool playing, double rate, long duration, double? timeline, BarSample? bar,
        out bool jumped)
    {
        var predicted = At(now);
        _duration = duration;
        _position = predicted;
        _tick = now;
        _rate = playing ? rate : 0;
        if (timeline.HasValue)
        {
            _position = timeline.Value;
            _lastPixel = -1;
            _calibrated = true;
        }
        else if (bar is { } sample && (sample.PositionMs != _lastPixel || !playing))
        {
            var measured = sample.PositionMs + Math.Max(0, now - sample.Tick) * _rate;
            var error = measured - predicted;
            if (!_calibrated || !playing || Math.Abs(error) > Math.Max(450, 2 * sample.ResolutionMs))
                _position = measured;
            else if (Math.Abs(error) > sample.ResolutionMs)
                _position += error * 0.2;
            _calibrated = true;
            _lastPixel = sample.PositionMs;
        }
        _position = Math.Max(0, duration > 0 ? Math.Min(_position, duration) : _position);
        jumped = Math.Abs(_position - predicted) >= 850;
        return (long)Math.Round(_position);
    }
}
