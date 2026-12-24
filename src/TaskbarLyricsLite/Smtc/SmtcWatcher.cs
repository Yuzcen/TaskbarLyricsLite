using System.Text.RegularExpressions;
using Windows.Media.Control;

namespace TaskbarLyricsLite.Smtc;

/// <summary>一次 SMTC 轮询得到的播放快照。</summary>
public sealed class PlaybackSnapshot
{
    public bool HasSession { get; init; }
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";
    public string SourceApp { get; init; } = "";
    public bool IsNetEase { get; init; }
    public bool Playing { get; init; }
    public long DurationMs { get; init; }
    public long PositionMs { get; init; }

    /// <summary>true 表示位置来自播放器上报的时间轴；false 表示播放器未上报进度，由本程序按播放时长估算。</summary>
    public bool TimelineReliable { get; init; }

    public long SongIdHint { get; init; }

    public string TrackKey => $"{Title}\u001f{Artist}\u001f{Album}";
}

/// <summary>
/// 通过 Windows SMTC（GlobalSystemMediaTransportControlsSessionManager）读取正在播放的媒体信息。
/// 只监听，不向播放器发送任何控制命令。必须在 UI 线程（带同步上下文）调用 <see cref="PollAsync"/>。
/// </summary>
public sealed class SmtcWatcher
{
    private static readonly Regex NcmIdRegex = new(@"NCM-(\d{1,20})", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _currentSession;
    private bool _managerErrorLogged;

    private string _lastTrackKey = "";
    private long _lastPollTick;
    private double _estimateMs;
    private double _lastRawPosMs;
    private long _stuckSinceTick;
    private bool _timelineStuck;
    private string _timelineLoggedKey = "";

    public AppSettings Settings { get; set; } = new();

    private async Task<GlobalSystemMediaTransportControlsSessionManager?> GetManagerAsync()
    {
        if (_manager != null) return _manager;
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        }
        catch (Exception ex)
        {
            if (!_managerErrorLogged)
            {
                _managerErrorLogged = true;
                Log.Warn("无法获取 SMTC 会话管理器: " + ex.Message);
            }
        }

        return _manager;
    }

    public static bool IsNetEaseApp(string appId)
    {
        if (string.IsNullOrEmpty(appId)) return false;
        var id = appId.ToLowerInvariant();
        return id.Contains("cloudmusic") || id.Contains("netease") || id.Contains("ncm") || id.Contains("网易云");
    }

    public async Task<PlaybackSnapshot> PollAsync()
    {
        var now = Environment.TickCount64;
        var manager = await GetManagerAsync();
        if (manager == null) return new PlaybackSnapshot();

        IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions;
        try
        {
            sessions = manager.GetSessions();
        }
        catch (Exception ex)
        {
            LogOnce("枚举 SMTC 会话失败: " + ex.Message);
            return new PlaybackSnapshot();
        }

        GlobalSystemMediaTransportControlsSession? best = null;
        var bestScore = double.NegativeInfinity;
        var bestNetEase = false;

        foreach (var session in sessions)
        {
            string appId;
            bool netEase;
            bool isPlaying;
            try
            {
                appId = session.SourceAppUserModelId ?? "";
                netEase = IsNetEaseApp(appId);
                if (!netEase && !Settings.IncludeOtherPlayers) continue;
                isPlaying = session.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            }
            catch
            {
                continue;
            }

            double score = (isPlaying ? 10 : 0) + (netEase ? 5 : 0) + (ReferenceEquals(session, _currentSession) ? 3 : 0);
            if (score > bestScore)
            {
                bestScore = score;
                best = session;
                bestNetEase = netEase;
            }
        }

        if (best == null)
        {
            _currentSession = null;
            _lastTrackKey = "";
            return new PlaybackSnapshot();
        }

        _currentSession = best;

        GlobalSystemMediaTransportControlsSessionMediaProperties? props;
        try
        {
            props = await best.TryGetMediaPropertiesAsync();
        }
        catch (Exception ex)
        {
            LogOnce("读取媒体信息失败: " + ex.Message);
            return new PlaybackSnapshot();
        }

        if (props == null) return new PlaybackSnapshot();

        var title = (props.Title ?? "").Trim();
        var artist = (props.Artist ?? "").Trim();
        if (artist.Length == 0) artist = (props.AlbumArtist ?? "").Trim();
        var album = (props.AlbumTitle ?? "").Trim();
        if (title.Length == 0 && artist.Length == 0) return new PlaybackSnapshot();

        var playbackStatus = GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed;
        try
        {
            var info = best.GetPlaybackInfo();
            if (info != null) playbackStatus = info.PlaybackStatus;
        }
        catch
        {
            // 保持 Closed
        }

        var playing = playbackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        var validStatus = playbackStatus is GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing
            or GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused;
        if (!validStatus) return new PlaybackSnapshot();

        // 时间轴
        var reliable = false;
        double rawPosMs = 0, durationMs = 0;
        DateTimeOffset lastUpdated = default;
        try
        {
            var timeline = best.GetTimelineProperties();
            if (timeline != null)
            {
                var start = timeline.StartTime.TotalMilliseconds;
                var end = timeline.EndTime.TotalMilliseconds;
                durationMs = end > start ? end - start : end;
                if (durationMs < 0 || durationMs > 24 * 3600 * 1000.0) durationMs = 0;
                rawPosMs = timeline.Position.TotalMilliseconds;
                lastUpdated = timeline.LastUpdatedTime;
                reliable = durationMs >= 5000 && rawPosMs >= -500 && (durationMs <= 0 || rawPosMs <= durationMs + 3000);
            }
        }
        catch
        {
            reliable = false;
        }

        var appIdStr = "";
        try { appIdStr = best.SourceAppUserModelId ?? ""; } catch { }

        // 解析可选的歌曲 ID 提示（InfLink-rs 等会写入 NCM-{id}）
        long songIdHint = 0;
        try
        {
            var genres = props.Genres;
            if (genres != null)
            {
                foreach (var g in genres)
                {
                    var m = NcmIdRegex.Match(g ?? "");
                    if (m.Success && long.TryParse(m.Groups[1].Value, out var id) && id > 0)
                    {
                        songIdHint = id;
                        break;
                    }
                }
            }
        }
        catch
        {
            // 忽略
        }

        var trackKey = $"{title}\u001f{artist}\u001f{album}";
        var trackChanged = trackKey != _lastTrackKey;
        var dt = 0.0;
        if (trackChanged)
        {
            _lastTrackKey = trackKey;
            _lastPollTick = now;
            _estimateMs = 0;
            _lastRawPosMs = rawPosMs;
            _stuckSinceTick = 0;
            _timelineStuck = false;
            _timelineLoggedKey = "";
        }
        else
        {
            dt = Math.Clamp(now - _lastPollTick, 0, 500);
            _lastPollTick = now;
        }

        // 判断时间轴是否“活着”：位置在变化，或 LastUpdatedTime 是新的
        var nowDt = DateTimeOffset.Now;
        if (reliable && playing)
        {
            var freshUpdated = lastUpdated.Year > 2000 && Math.Abs((nowDt - lastUpdated).TotalSeconds) <= 3.0;
            var moved = Math.Abs(rawPosMs - _lastRawPosMs) >= 1.0;
            if (freshUpdated || moved)
            {
                _stuckSinceTick = 0;
                _timelineStuck = false;
            }
            else
            {
                if (_stuckSinceTick == 0) _stuckSinceTick = now;
                else if (now - _stuckSinceTick >= 2500) _timelineStuck = true;
            }

            _lastRawPosMs = rawPosMs;
        }
        else
        {
            _stuckSinceTick = 0;
            // 暂停时保留卡住判断；切歌后已重置
        }

        var useTimeline = reliable && !_timelineStuck;
        double positionMs;
        if (useTimeline)
        {
            positionMs = rawPosMs;
            if (playing)
            {
                if (lastUpdated.Year > 2000 && Math.Abs((nowDt - lastUpdated).TotalSeconds) <= 30)
                    positionMs += (nowDt - lastUpdated).TotalMilliseconds;
                else
                    positionMs += dt;
            }

            if (positionMs < 0) positionMs = 0;
            if (durationMs > 0 && positionMs > durationMs) positionMs = durationMs;
            _estimateMs = positionMs;
        }
        else
        {
            if (playing) _estimateMs += dt;
            if (durationMs > 0) _estimateMs = Math.Min(_estimateMs, durationMs);
            if (_estimateMs < 0) _estimateMs = 0;
            positionMs = _estimateMs;
        }

        if (_timelineLoggedKey != trackKey)
        {
            _timelineLoggedKey = trackKey;
            var mode = useTimeline ? "SMTC 时间轴" : reliable ? "时间轴卡住，改用估算" : "播放器未提供进度，使用估算";
            Log.Info($"[SMTC] {appIdStr} | {title} - {artist} | 状态={playbackStatus} 时长={durationMs / 1000:F0}s " +
                     $"原始位置={rawPosMs / 1000:F1}s 进度来源={mode}");
        }

        return new PlaybackSnapshot
        {
            HasSession = true,
            Title = title,
            Artist = artist,
            Album = album,
            SourceApp = appIdStr,
            IsNetEase = bestNetEase,
            Playing = playing,
            DurationMs = (long)Math.Round(durationMs),
            PositionMs = (long)Math.Round(positionMs),
            TimelineReliable = useTimeline,
            SongIdHint = songIdHint,
        };
    }

    private string _lastLogMessage = "";
    private long _lastLogTick;

    private void LogOnce(string message)
    {
        var now = Environment.TickCount64;
        if (message == _lastLogMessage && now - _lastLogTick < 60_000) return;
        _lastLogMessage = message;
        _lastLogTick = now;
        Log.Warn(message);
    }
}
