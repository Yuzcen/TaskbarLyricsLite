using System.Diagnostics;
using System.Text.RegularExpressions;
using Windows.Media.Control;

namespace TaskbarLyricsLite.Smtc;

/// <summary>一次 SMTC 轮询得到的播放快照。</summary>
public sealed class PlaybackSnapshot
{
    public bool WaitingForPlayer { get; init; }
    public bool HasSession { get; init; }
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";
    public string SourceApp { get; init; } = "";
    public bool Jumped { get; init; }
    public string ProgressSource { get; init; } = "估算";
    public bool Playing { get; init; }
    public long DurationMs { get; init; }
    public long PositionMs { get; init; }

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
    private long _nextProcessCheck;
    private bool _playerAbsent;

    private string _lastTrackKey = "";
    private readonly NetEaseProgress _progress = new();
    private PlaybackClock _clock = new();
    private QueueTrack _queueTrack;
    private long _changedAt, _lastRaw = -1, _lastBarTick, _lastTimelineTick;
    private DateTimeOffset _lastTimestamp;
    private string _source = "";
    internal long MatchedDurationMs { get; set; }
    internal long CurrentPosition => _clock.At(Environment.TickCount64);

    internal async Task<byte[]?> ReadCoverAsync(string key, CancellationToken token)
    {
        var session = _currentSession;
        if (session == null || key != _lastTrackKey) return null;
        var props = await session.TryGetMediaPropertiesAsync().AsTask(token);
        if (props?.Thumbnail == null || TrackIdentity(props).Key != key) return null;
        using var input = await props.Thumbnail.OpenReadAsync().AsTask(token);
        if (input.Size is 0 or > TrackCover.MaxBytes) return null;
        var data = new byte[(int)input.Size];
        using var stream = input.AsStreamForRead();
        await stream.ReadExactlyAsync(data, token).ConfigureAwait(false);
        return data;
    }

    private static (string Title, string Artist, string Album, string Key) TrackIdentity(
        GlobalSystemMediaTransportControlsSessionMediaProperties props)
    {
        var title = (props.Title ?? "").Trim();
        var artist = (props.Artist ?? "").Trim();
        if (artist.Length == 0) artist = (props.AlbumArtist ?? "").Trim();
        var album = (props.AlbumTitle ?? "").Trim();
        return (title, artist, album, $"{title}\u001f{artist}\u001f{album}");
    }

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
        if (string.IsNullOrWhiteSpace(appId)) return false;
        return string.Equals(appId, "cloudmusic.exe", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(appId, "NetEase.CloudMusic", StringComparison.OrdinalIgnoreCase) ||
            (appId.StartsWith("NetEase.CloudMusic_", StringComparison.OrdinalIgnoreCase) && appId.Contains('!'));
    }

    internal static bool IsRunningInSession(string processName)
    {
        using var self = Process.GetCurrentProcess();
        var session = self.SessionId;
        var players = Process.GetProcessesByName(processName);
        try
        {
            return players.Any(player => player.SessionId == session);
        }
        finally
        {
            foreach (var player in players) player.Dispose();
        }
    }

    public async Task<PlaybackSnapshot> PollAsync(bool readProgressBar = true)
    {
        // 播放暂停或 SMTC 暂时不可用时，不能据此断定播放器已经退出。
        if (Environment.TickCount64 >= _nextProcessCheck)
        {
            try { _playerAbsent = !await Task.Run(() => IsRunningInSession("cloudmusic")); }
            catch (Exception ex)
            {
                _playerAbsent = false;
                LogOnce("检查网易云音乐进程失败: " + ex.Message);
            }
            _nextProcessCheck = Environment.TickCount64 + 1000;
        }
        if (_playerAbsent)
        {
            _currentSession = null;
            _lastTrackKey = "";
            return new PlaybackSnapshot { WaitingForPlayer = true };
        }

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

        foreach (var session in sessions)
        {
            string appId;
            bool isPlaying;
            try
            {
                appId = session.SourceAppUserModelId ?? "";
                if (!IsNetEaseApp(appId)) continue;
                isPlaying = session.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            }
            catch
            {
                continue;
            }

            double score = (isPlaying ? 10 : 0) + (ReferenceEquals(session, _currentSession) ? 3 : 0);
            if (score > bestScore)
            {
                bestScore = score;
                best = session;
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

        var (title, artist, album, trackKey) = TrackIdentity(props);
        if (title.Length == 0 && artist.Length == 0) return new PlaybackSnapshot();

        double rate = 1;
        var playbackStatus = GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed;
        try
        {
            var info = best.GetPlaybackInfo();
            if (info != null)
            {
                playbackStatus = info.PlaybackStatus;
                if (info.PlaybackRate is double speed && speed is > 0 and <= 4) rate = speed;
            }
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
                rawPosMs = timeline.Position.TotalMilliseconds - start;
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

        if (trackKey != _lastTrackKey)
        {
            var queue = await Task.Run(() => NetEaseProgress.ReadQueue(title, artist, album));
            _lastTrackKey = trackKey;
            _changedAt = Environment.TickCount64;
            _clock = new PlaybackClock();
            _progress.Reset();
            _lastRaw = -1;
            _lastTimestamp = default;
            _lastBarTick = _lastTimelineTick = 0;
            _source = "";
            MatchedDurationMs = 0;
            _queueTrack = queue;
        }
        if (songIdHint == 0) songIdHint = _queueTrack.Id;
        if (durationMs <= 0) durationMs = _queueTrack.DurationMs > 0 ? _queueTrack.DurationMs : MatchedDurationMs;
        var duration = (long)Math.Round(durationMs);
        var now = Environment.TickCount64;
        double? timelinePosition = null;
        if (reliable && ((long)rawPosMs != _lastRaw || lastUpdated != _lastTimestamp))
        {
            var age = (DateTimeOffset.UtcNow - lastUpdated).TotalMilliseconds;
            if (rawPosMs > 0 || _lastRaw > 0)
            {
                timelinePosition = rawPosMs + (playing && age is >= 0 and < 30000 ? age * rate : 0);
                _lastTimelineTick = now;
            }
            _lastRaw = (long)rawPosMs;
            _lastTimestamp = lastUpdated;
        }

        // 切换时等客户端先重绘进度条，避免读到上一首的末尾。
        var hasTimeline = _lastTimelineTick > 0 && now - _lastTimelineTick < 3000;
        var bar = readProgressBar && !hasTimeline && now - _changedAt >= 400
            ? await _progress.PollAsync(now, duration, playing) : null;
        now = Environment.TickCount64;
        if (bar.HasValue) _lastBarTick = now;
        var position = _clock.Update(now, playing, rate, duration, timelinePosition, bar, out var jumped);
        var source = hasTimeline ? "SMTC 时间轴" :
            _lastBarTick > 0 && now - _lastBarTick < 3500 ? "网易云进度条" : "估算";
        if (_source != source || jumped)
        {
            _source = source;
            Log.Info($"[同步] 来源={source} 位置={position}ms 时长={duration}ms 播放={playing} 跳转={jumped}");
        }

        return new PlaybackSnapshot
        {
            HasSession = true,
            Title = title,
            Artist = artist,
            Album = album,
            SourceApp = appIdStr,
            Jumped = jumped,
            Playing = playing,
            DurationMs = duration,
            PositionMs = position,
            ProgressSource = source,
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
