using System.Diagnostics;
using System.Drawing;
using TaskbarLyricsLite.Lyrics;
using TaskbarLyricsLite.Smtc;
using TaskbarLyricsLite.UI;

namespace TaskbarLyricsLite;

/// <summary>托盘 + 轮询 + 歌词加载 + 覆盖层更新的总调度。</summary>
public sealed class TrayApp : ApplicationContext
{
    private const int AnimHeaderIndex = -2;
    private const string WaitingMessage = "等待网易云音乐启动";

    private readonly bool _demoMode;
    private readonly bool _allowIsolatedOverlay;
    private AppSettings _settings;
    private AppSettings _committedSettings;
    private readonly OverlayWindow _overlay;
    private readonly SmtcWatcher _watcher = new();
    private readonly LyricsService _lyrics = new();

    private readonly System.Windows.Forms.Timer _pollTimer = new() { Interval = 200 };
    private readonly System.Windows.Forms.Timer _lineTimer = new() { Interval = 40 };
    private readonly System.Windows.Forms.Timer _updateTimer = new();
    private CancellationTokenSource? _autoCheck;
    private string? _lastOfferedTag;
    private const int DailyInterval = 24 * 60 * 60 * 1000;
    private const int FastLayoutMs = 120, IdleLayoutMs = 800;
    private readonly System.Windows.Forms.Timer _layoutTimer = new() { Interval = IdleLayoutMs };
    private readonly TaskbarLayoutSignals _layoutSignals;
    private readonly System.Windows.Forms.Timer _zTimer = new() { Interval = 200 };

    private NotifyIcon _trayIcon = null!;
    private ContextMenuStrip _menu = null!;
    private IntPtr _foregroundHook;
    private Native.WinEventDelegate? _foregroundHookProc;
    private readonly ToolStripMenuItem _miShow = new("显示歌词");
    private readonly ToolStripMenuItem _miAutoStart = new("开机自启");
    private readonly ToolStripMenuItem _miNowPlaying = new("未在播放") { Enabled = false };
    private SettingsForm? _settingsForm;
    private WebSettingsForm? _webSettingsForm;
    private SettingsEditSession? _editSession;
    private bool _runtimeFailed;

    private TaskbarLayoutInfo _layout = new();
    private readonly TaskbarProbe _probe = new();
    private bool _retryIncomplete;
    private int _layoutGeneration;
    private PlaybackSnapshot _snapshot = new();
    private long _emptySinceTick;
    private string _trackKey = "";
    private bool _hasTrack;
    private bool _waitingForPlayer;
    private TrackQuery? _query;
    private LyricDocument? _doc;
    private List<LyricLine> _displayLines = new();
    private bool _infoMode;
    private int _currentIndex = AnimHeaderIndex;
    private string _shownPrimary = "", _shownSecondary = "";
    private CancellationTokenSource? _loadCts;
    private long _loadGeneration;
    private bool _polling;
    private bool _fullscreenHidden;
    private string _lastPollError = "";
    private long _lastPollErrorTick;

    // 演示模式（--demo）
    private readonly List<LyricLine> _demoLines = new();
    private int _demoIndex = -1;
    private long _demoNextTick;

    public TrayApp(bool demoMode, bool showSettings = false, bool nativeSettings = false, bool isolatedOverlay = false)
    {
        _demoMode = demoMode;
        _allowIsolatedOverlay = isolatedOverlay;
        _runtimeFailed = nativeSettings;
        _settings = SettingsStore.Load();
        if (!File.Exists(AppPaths.SettingsFile)) SettingsStore.Save(_settings);
        _committedSettings = _settings.Clone();

        _overlay = new OverlayWindow(_settings);
        _overlay.ShowSettingsRequested += ShowSettings;
        _overlay.LayoutEnvironmentChanged += RequestLayoutRefresh;
        _layoutSignals = new TaskbarLayoutSignals(RequestLayoutRefresh,
            () => _overlay.OnDesktopReordered(Native.GetForegroundWindow()));

        if (!_demoMode && !AppPaths.IsIsolated) AutoStart.Apply(_settings.AutoStart);

        BuildTray();
        Log.Info($"启动 Taskbar Lyrics Lite | 配置={AppPaths.SettingsFile} | 演示模式={_demoMode}");

        if (_demoMode) SetupDemo();

        _pollTimer.Tick += async (_, _) => await PollTickAsync();
        _lineTimer.Tick += (_, _) => UpdateContentForPosition(_watcher.CurrentPosition, animate: true);
        _layoutTimer.Tick += async (_, _) => await RefreshLayoutAsync();
        _zTimer.Tick += (_, _) => OnTopmostTick();
        _pollTimer.Start();
        _layoutTimer.Start();
        _zTimer.Start();
        RequestLayoutRefresh(); // 在 WinForms 消息循环启动后再异步测量

        // 前台窗口切换（例如点到任务栏）时立刻检查一次 z 序，不等定时器轮询，避免歌词被任务栏盖住闪一下。
        _foregroundHookProc = (_, _, _, _, _, _, _) =>
        {
            RefreshForegroundVisibility();
            _overlay.EnsureAboveTaskbar();
            RequestLayoutRefresh();
        };
        _foregroundHook = Native.SetWinEventHook(
            Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero, _foregroundHookProc, 0, 0,
            Native.WINEVENT_OUTOFCONTEXT | Native.WINEVENT_SKIPOWNPROCESS);
        _updateTimer.Tick += async (_, _) => await CheckAutomaticallyAsync();
        ScheduleUpdateCheck();
        if (showSettings) ShowSettings();
    }

    // ---------------------------------------------------------------- 托盘

    private static Icon LoadAppIcon()
    {
        var stream = typeof(TrayApp).Assembly.GetManifestResourceStream("TaskbarLyricsLite.app.ico");
        return stream != null ? new Icon(stream) : SystemIcons.Application;
    }

    private void BuildTray()
    {
        _menu = new ContextMenuStrip
        {
            ShowImageMargin = true,
            Font = new Font("Microsoft YaHei UI", 9.5f),
            Renderer = new DarkMenuRenderer(),
            ForeColor = Color.FromArgb(240, 240, 245),
            BackColor = Color.FromArgb(35, 35, 42),
        };

        _miNowPlaying.ForeColor = Color.FromArgb(150, 150, 168);
        _miNowPlaying.Font = new Font(_menu.Font, FontStyle.Regular);

        var miSettings = new ToolStripMenuItem("设置...") { Font = new Font(_menu.Font, FontStyle.Bold) };
        miSettings.Click += (_, _) => ShowSettings();

        var miLogs = new ToolStripMenuItem("打开日志文件夹");
        miLogs.Click += (_, _) => OpenLogs();

        var miExit = new ToolStripMenuItem("退出");
        miExit.Click += (_, _) => ExitApplication();

        _miShow.Click += (_, _) =>
        {
            var enabled = !_settings.ShowLyrics;
            ApplyTrayEdit(s => s.ShowLyrics = enabled);
        };
        _miAutoStart.Click += (_, _) =>
        {
            var enabled = !_committedSettings.AutoStart;
            ApplyTrayEdit(s => s.AutoStart = enabled);
        };

        _menu.Items.Add(_miNowPlaying);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_miShow);
        _menu.Items.Add(_miAutoStart);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(miSettings);
        _menu.Items.Add(miLogs);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(miExit);

        _trayIcon = new NotifyIcon
        {
            Icon = LoadAppIcon(),
            Text = "任务栏歌词 Lite",
            Visible = true,
            ContextMenuStrip = _menu,
        };
        _trayIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) ShowSettings();
        };

        UpdateMenuChecks();
    }

    private void UpdateMenuChecks()
    {
        _miShow.Checked = _settings.ShowLyrics;
        _miAutoStart.Checked = _committedSettings.AutoStart;
        _miNowPlaying.Text = _hasTrack && _query != null
            ? "正在播放：" + Truncate($"{_query.Title} - {_query.Artist}", 34)
            : _waitingForPlayer ? WaitingMessage : "未在播放";
    }

    private static string Truncate(string text, int max)
        => text.Length <= max ? text : text[..(max - 1)] + "…";

    internal static void PresentSettings(Form form)
    {
        if (form.WindowState == FormWindowState.Minimized)
            form.WindowState = FormWindowState.Normal;
        if (!form.Visible) form.Show();
        if (form.IsDisposed || !form.IsHandleCreated) return;
        // 隐藏启动时，首次 Show 后 WinForms 的 Visible 可能与实际 HWND 状态不同。
        if (!Native.IsWindowVisible(form.Handle))
            Native.ShowWindow(form.Handle, Native.SW_SHOW);
        form.Activate();
        form.BringToFront();
        Native.SetForegroundWindow(form.Handle);
    }

    private void ScheduleUpdateCheck(int delay = 15000)
    {
        _updateTimer.Stop();
        _autoCheck?.Cancel();
        if (_demoMode || !_committedSettings.AutoCheckUpdates) return;
        _updateTimer.Interval = delay;
        _updateTimer.Start();
    }

    private async Task CheckAutomaticallyAsync()
    {
        _updateTimer.Stop();
        if (!_committedSettings.AutoCheckUpdates) return;
        if (_fullscreenHidden) { ScheduleUpdateCheck(60000); return; }
        using var request = new CancellationTokenSource();
        _autoCheck = request;
        try
        {
            var latest = await PublishedRelease.CheckAsync(request.Token);
            if (request.IsCancellationRequested || latest == null || latest.Tag == _lastOfferedTag) return;
            if (_fullscreenHidden) { ScheduleUpdateCheck(60000); return; }
            _lastOfferedTag = latest.Tag;
            ShowSettings();
            if (_webSettingsForm != null) _webSettingsForm.ShowUpdate(latest);
            else if (_settingsForm != null) ReleaseDialog.Open(_settingsForm, latest);
        }
        catch (Exception ex)
        {
            if (!request.IsCancellationRequested) Log.Warn("自动检查更新失败 " + PublishedRelease.ErrorText(ex));
        }
        finally
        {
            if (_autoCheck == request) _autoCheck = null;
            if (!request.IsCancellationRequested) ScheduleUpdateCheck(DailyInterval);
        }
    }

    private void ShowSettings()
    {
        Log.Info("[界面] 打开设置窗口");
        if (_webSettingsForm is { IsDisposed: false })
        {
            PresentSettings(_webSettingsForm);
            return;
        }

        if (!_runtimeFailed && WebSettingsForm.RuntimeAvailable())
        {
            var session = new SettingsEditSession(_committedSettings, ApplyRuntimeSettings, CommitSettings);
            var form = new WebSettingsForm(session, OpenLogs);
            form.ManualCheckStarted += () => ScheduleUpdateCheck(DailyInterval);
            _editSession = session;
            _webSettingsForm = form;
            form.FormClosed += (_, _) =>
            {
                ReleaseWebSettings(form);
                if (form.ExitRequested) ExitApplication();
            };
            form.Disposed += (_, _) => ReleaseWebSettings(form);
            form.RuntimeFailed += () =>
            {
                _runtimeFailed = true;
                var pending = form.PendingUpdate;
                ReleaseWebSettings(form);
                ShowNativeSettings();
                if (pending != null && _settingsForm is { } native)
                    native.BeginInvoke(() => ReleaseDialog.Open(native, pending));
            };
            PresentSettings(form);
            return;
        }

        ShowNativeSettings();
    }

    private void ReleaseWebSettings(WebSettingsForm form)
    {
        if (_webSettingsForm != form) return;
        _webSettingsForm = null;
        _editSession = null;
        Log.Info("[界面] WebView2 设置窗口已释放");
    }

    private void ShowNativeSettings()
    {
        if (_settingsForm == null || _settingsForm.IsDisposed)
        {
            _settingsForm = new SettingsForm(_settings);
            _settingsForm.ManualCheckStarted += () => ScheduleUpdateCheck(DailyInterval);
            _settingsForm.SettingsChanged += OnNativeSettingsChanged;
        }
        else _settingsForm.UpdateSettings(_settings);

        PresentSettings(_settingsForm);
    }

    private static string? OpenLogs()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.LogsDir);
            Process.Start(new ProcessStartInfo("explorer.exe", AppPaths.LogsDir) { UseShellExecute = true });
            return null;
        }
        catch (Exception ex)
        {
            Log.Warn("打开日志目录失败: " + ex.Message);
            return "打开日志目录失败 " + ex.Message;
        }
    }

    private void ExitApplication()
    {
        if (_webSettingsForm is { IsDisposed: false } form)
        {
            // 退出确认异步完成，仅在设置窗口真正关闭后继续退出。
            form.RequestExit();
            return;
        }
        _autoCheck?.Cancel();
        _updateTimer.Dispose();
        _pollTimer.Stop();
        _lineTimer.Stop();
        _layoutTimer.Stop();
        _layoutGeneration++;
        _layoutSignals.Dispose();
        _zTimer.Stop();
        if (_foregroundHook != IntPtr.Zero)
        {
            Native.UnhookWinEvent(_foregroundHook);
            _foregroundHook = IntPtr.Zero;
        }
        _loadCts?.Cancel();
        _trayIcon.Visible = false;
        _trayIcon.Dispose();
        _menu.Dispose();
        _overlay.Dispose();
        _settingsForm?.Dispose();
        Log.Info("退出");
        ExitThread();
    }

    // ---------------------------------------------------------------- 设置

    private void ApplyTrayEdit(Action<AppSettings> change)
    {
        if (_editSession != null)
        {
            string? error;
            try { error = _editSession.External(change); }
            catch (Exception ex) { error = "无法应用托盘设置 " + ex.Message; Log.Warn(error); }
            _webSettingsForm?.ExternalStateChanged(error);
            return;
        }

        var s = _committedSettings.Clone();
        change(s);
        OnNativeSettingsChanged(s);
        _settingsForm?.UpdateSettings(_settings);
    }

    private void OnNativeSettingsChanged(AppSettings next)
    {
        next.Normalize();
        string? error;
        try
        {
            ApplyRuntimeSettings(next);
            error = CommitSettings(next);
        }
        catch (Exception ex) { error = "无法应用设置 " + ex.Message; Log.Warn(error); }
        if (error != null)
        {
            ApplyRuntimeSettings(_committedSettings);
            _settingsForm?.UpdateSettings(_settings);
            MessageBox.Show(error, "任务栏歌词 Lite", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    /// <summary>Persist only the confirmed settings; auto-start never changes during preview.</summary>
    private string? CommitSettings(AppSettings next)
    {
        next.Normalize();
        var previous = _committedSettings;
        var autoStartChanged = !_demoMode && !AppPaths.IsIsolated && previous.AutoStart != next.AutoStart;
        if (autoStartChanged && !AutoStart.TryApply(next.AutoStart, out var startupError))
            return startupError ?? "无法更新开机自启";

        if (!SettingsStore.TrySave(next, out var error))
        {
            if (autoStartChanged && !AutoStart.TryApply(previous.AutoStart, out var restoreError))
                return (error ?? "保存设置失败") + "\n" + (restoreError ?? "恢复开机自启失败");
            return error ?? "保存设置失败";
        }

        _committedSettings = next.Clone();
        if (previous.AutoCheckUpdates != next.AutoCheckUpdates) ScheduleUpdateCheck();
        UpdateMenuChecks();
        return null;
    }

    private void ApplyRuntimeSettings(AppSettings next)
    {
        var previous = _settings;
        next.Normalize();
        _settings = next.Clone();
        if (previous.ShowLyrics != _settings.ShowLyrics || previous.AutoAvoid != _settings.AutoAvoid ||
            previous.EffectiveAlignment != _settings.EffectiveAlignment)
        {
            _retryIncomplete = false;
            _layoutGeneration++;
            _layout = new();
            ApplyLayoutToOverlay();
            RequestLayoutRefresh();
        }
        _overlay.ApplySettings(_settings);

        UpdateMenuChecks();

        if (_hasTrack && _query != null)
        {
            if (_doc != null && !_demoMode)
            {
                _displayLines = BuildDisplayLines(_query, _settings, _doc, out _infoMode);
            }

            _currentIndex = AnimHeaderIndex;
            _shownPrimary = _shownSecondary = "";
            if (_demoMode && _demoIndex >= 0 && _demoIndex < _displayLines.Count)
            {
                var demo = ResolveLine(_demoIndex);
                SetShown(demo.Primary, demo.Secondary, animate: false);
            }
            else UpdateContentForPosition(_watcher.CurrentPosition, animate: false);
        }

        RefreshForegroundVisibility();
    }

    // ---------------------------------------------------------------- 定时轮询

    private async Task PollTickAsync()
    {
        if (_polling) return;
        _polling = true;
        try
        {
            var now = Environment.TickCount64;

            if (_demoMode)
            {
                _fullscreenHidden = false;
                AdvanceDemo(now);
                ApplyOverlayState();
                return;
            }

            // Foreground/fullscreen visibility is handled independently of the async media lookup.
            PlaybackSnapshot snap;
            try
            {
                snap = await _watcher.PollAsync(_settings.ShowLyrics && !_fullscreenHidden);
            }
            catch (Exception ex)
            {
                LogPollError("SMTC 轮询异常: " + ex.Message);
                snap = new PlaybackSnapshot();
            }

            ApplyPlayback(snap, now);
        }
        catch (Exception ex)
        {
            LogPollError("轮询异常: " + ex.Message);
        }
        finally
        {
            _polling = false;
        }
    }

    internal void ApplyPlayback(PlaybackSnapshot snap, long now)
    {
        if (!snap.HasSession)
        {
            _lineTimer.Stop();
            if (_emptySinceTick == 0) _emptySinceTick = now;
            if (snap.WaitingForPlayer || _waitingForPlayer || now - _emptySinceTick >= 1200)
                ClearTrack(snap.WaitingForPlayer);
            ApplyOverlayState();
            return;
        }

        _emptySinceTick = 0;
        _snapshot = snap;

        var key = snap.TrackKey;
        if (!_hasTrack || key != _trackKey)
        {
            StartTrack(snap);
        }

        if (_hasTrack) UpdateContentForPosition(snap.PositionMs, animate: !snap.Jumped);
        if (snap.Jumped && _currentIndex >= 0 && _currentIndex < _displayLines.Count)
            Log.Info($"[定位] 位置={snap.PositionMs}ms 行号={_currentIndex + 1} 行起点={_displayLines[_currentIndex].Time:F3}s 偏移={_settings.LyricOffsetMs}ms");
        _lineTimer.Enabled = snap.Playing && _displayLines.Count > 0 && _settings.ShowLyrics && !_fullscreenHidden;
        ApplyOverlayState();
    }

    private void LogPollError(string message)
    {
        var now = Environment.TickCount64;
        if (message == _lastPollError && now - _lastPollErrorTick < 60_000) return;
        _lastPollError = message;
        _lastPollErrorTick = now;
        Log.Warn(message);
    }

    private void ApplyOverlayState()
    {
        var show = _settings.ShowLyrics && (_hasTrack || _waitingForPlayer) && !_fullscreenHidden &&
                   (!AppPaths.IsIsolated || _allowIsolatedOverlay);
        _overlay.SetSuppressed(!show);
    }

    private void RefreshForegroundVisibility()
    {
        _fullscreenHidden = !_demoMode && _settings.HideWhenFullscreen &&
                            TaskbarLayout.IsForegroundFullscreen(_layout.TaskbarHwnd);
        ApplyOverlayState();
    }

    private void OnTopmostTick()
    {
        if (_layout.TaskbarHwnd != IntPtr.Zero && !Native.IsWindow(_layout.TaskbarHwnd))
        {
            _layoutGeneration++;
            _layout = new();
            ApplyLayoutToOverlay();
            RequestLayoutRefresh();
        }
        // Focus changes must not have to wait for an asynchronous SMTC poll to show/hide lyrics.
        RefreshForegroundVisibility();
        _overlay.EnsureAboveTaskbar();
    }

    // ---------------------------------------------------------------- 布局

    private void RequestLayoutRefresh()
    {
        // 合并事件；已经等待一次测量时不要不断重置计时器。
        if (_layoutTimer.Enabled && _layoutTimer.Interval != FastLayoutMs) _layoutTimer.Interval = FastLayoutMs;
    }

    private async Task RefreshLayoutAsync()
    {
        var generation = _layoutGeneration;
        try
        {
            _layoutTimer.Interval = IdleLayoutMs;
            if (!_settings.ShowLyrics)
            {
                _layoutSignals.Track(IntPtr.Zero);
                return;
            }
            var previous = _layout;
            var center = _settings.EffectiveAlignment == TextAlignment.Center;
            // 固定居中只读取 Win32 几何信息，即使先前的 UIA 调用未返回也能切换。
            var layout = _settings.AutoAvoid
                ? await _probe.MeasureAsync(() => TaskbarLayout.Detect(previous, center, true))
                : TaskbarLayout.Detect(previous, center, false);
            if (generation != _layoutGeneration || layout == null) return;
            if (layout.TaskbarHwnd != Native.FindWindow("Shell_TrayWnd", null))
            {
                _layout = new();
                ApplyLayoutToOverlay();
                RequestLayoutRefresh();
                return;
            }
            _layoutSignals.Track(layout.TaskbarHwnd);

            // 只给同一栏的一次不完整 UIA 快照一个短重试；明确没有空间/已折叠则立即让位。
            if (!_retryIncomplete && layout.Incomplete && _layout.GapRect.HasValue &&
                layout.TaskbarHwnd == _layout.TaskbarHwnd && layout.TaskbarRect == _layout.TaskbarRect &&
                layout.MonitorRect == _layout.MonitorRect && layout.Scale == _layout.Scale &&
                layout.PreferCenter == _layout.PreferCenter && layout.AutoAvoid == _layout.AutoAvoid)
            {
                _retryIncomplete = true;
                RequestLayoutRefresh();
                return;
            }

            _retryIncomplete = false;
            var changed = layout.TaskbarHwnd != _layout.TaskbarHwnd || layout.GapRect != _layout.GapRect ||
                          layout.TaskbarRect != _layout.TaskbarRect || layout.MonitorRect != _layout.MonitorRect ||
                          layout.Scale != _layout.Scale || layout.PreferCenter != _layout.PreferCenter || layout.AutoAvoid != _layout.AutoAvoid;
            _layout = layout;
            ApplyLayoutToOverlay(); // also repairs a native window moved/resized by a display transition
            if (!changed) return;

            Log.Info($"[布局] 屏幕={layout.MonitorRect} 任务栏={layout.TaskbarRect} 空档={layout.GapRect?.ToString() ?? "无"}（缩放 {layout.Scale:F2}，{layout.Source}）");
            RequestLayoutRefresh(); // 变化后再取一次，覆盖 Explorer 动画的末尾
        }
        catch (Exception ex)
        {
            if (generation != _layoutGeneration) return;
            LogPollError("任务栏布局探测失败: " + ex.Message);
            if (_layout.GapRect.HasValue)
            {
                _layout = new TaskbarLayoutInfo();
                ApplyLayoutToOverlay();
                RequestLayoutRefresh();
            }
        }
    }

    private void ApplyLayoutToOverlay() => _overlay.SetLayout(_layout);

    // ---------------------------------------------------------------- 曲目与歌词

    private void StartTrack(PlaybackSnapshot snap)
    {
        _waitingForPlayer = false;
        _trackKey = snap.TrackKey;
        _hasTrack = true;
        _doc = null;
        _displayLines = new List<LyricLine>();
        _infoMode = false;
        _currentIndex = AnimHeaderIndex;
        _shownPrimary = _shownSecondary = "";

        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = new CancellationTokenSource();
        var cts = _loadCts;
        var generation = ++_loadGeneration;

        _query = new TrackQuery
        {
            Title = snap.Title,
            Artist = snap.Artist,
            Album = snap.Album,
            DurationMs = snap.DurationMs,
            SongIdHint = snap.SongIdHint,
        };

        Log.Info($"[曲目] {snap.Title} - {snap.Artist} | 应用={snap.SourceApp} " +
                 $"时长={(snap.DurationMs > 0 ? (snap.DurationMs / 1000.0).ToString("F0") + "s" : "未知")} " +
                 $"进度来源={snap.ProgressSource}");
        UpdateMenuChecks();

        // 立即显示开场卡片（歌名/歌手），网络查询在后台进行
        var header = BuildHeader(snap.Title, snap.Artist);
        SetShown(header.Primary, header.Secondary, animate: true);

        var cached = _lyrics.GetCached(_query);
        if (cached != null)
        {
            ApplyDocument(cached);
            UpdateContentForPosition(snap.PositionMs, animate: !snap.Jumped);
            return;
        }

        _ = LoadLyricsAsync(_query, generation, cts.Token);
    }

    private async Task LoadLyricsAsync(TrackQuery query, long generation, CancellationToken ct)
    {
        try
        {
            var doc = await _lyrics.ResolveAsync(query, ct);
            if (ct.IsCancellationRequested || generation != _loadGeneration || !_hasTrack) return;
            ApplyDocument(doc);
            UpdateContentForPosition(_watcher.CurrentPosition, animate: true);
            ApplyOverlayState();
        }
        catch (OperationCanceledException)
        {
            // 切歌或退出，忽略
        }
        catch (Exception ex)
        {
            Log.Error("歌词加载失败", ex);
            if (generation != _loadGeneration || !_hasTrack) return;
            ApplyDocument(new LyricDocument());
            UpdateContentForPosition(_watcher.CurrentPosition, animate: true);
        }
    }

    private static List<LyricLine> BuildDisplayLines(TrackQuery query, AppSettings settings, LyricDocument doc, out bool infoMode)
    {
        infoMode = doc.PureMusic || doc.Lines.Count == 0;
        var lines = new List<LyricLine>();
        if (infoMode) return lines;

        if (settings.ShowTitleCard)
        {
            lines.Add(new LyricLine { Time = -1, Text = FormatTitle(query.Title), Translation = query.Artist });
        }

        lines.AddRange(doc.Lines);
        return lines;
    }

    private void ApplyDocument(LyricDocument doc)
    {
        _doc = doc;
        _watcher.MatchedDurationMs = doc.MatchedDurationMs;
        if (_query == null) return;
        _displayLines = BuildDisplayLines(_query, _settings, doc, out _infoMode);
        _currentIndex = AnimHeaderIndex;
    }

    private void ClearTrack(bool waitingForPlayer)
    {
        if (!_hasTrack && _waitingForPlayer == waitingForPlayer) return;
        _waitingForPlayer = waitingForPlayer;
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;
        _loadGeneration++;
        _hasTrack = false;
        _trackKey = "";
        _query = null;
        _doc = null;
        _displayLines = new List<LyricLine>();
        _infoMode = false;
        _currentIndex = AnimHeaderIndex;
        _shownPrimary = _shownSecondary = "";
        _snapshot = new PlaybackSnapshot();
        if (waitingForPlayer) SetShown(WaitingMessage, "", animate: false);
        else _overlay.Clear();
        UpdateMenuChecks();
    }

    // 只装饰歌名卡，保留原始曲名用于检索、进度匹配和缓存。
    internal static string FormatTitle(string title)
    {
        title = title.Trim();
        if (title.Length == 0) return "";
        const string pairs = "「」『』《》〈〉【】〔〕〖〗〘〙〚〛（）［］｛｝＜＞｢｣()[]{}<>“”‘’＂＂＇＇\"\"''«»‹›";
        for (var i = 0; title.Length >= 2 && i < pairs.Length; i += 2)
            if (title[0] == pairs[i] && title[^1] == pairs[i + 1]) return title;
        return $"「{title}」";
    }

    private (string Primary, string Secondary) BuildHeader(string title, string artist)
    {
        var secondary = _settings.Secondary switch
        {
            SecondaryMode.None => "",
            SecondaryMode.NextOnly => "",
            _ => artist,
        };
        return (FormatTitle(title), secondary);
    }

    private (string Primary, string Secondary) ResolveLine(int index)
    {
        var line = _displayLines[index];
        var primary = line.Text;
        var secondary = _settings.Secondary switch
        {
            SecondaryMode.None => "",
            SecondaryMode.TranslationOnly => line.Translation ?? "",
            SecondaryMode.NextOnly => index + 1 < _displayLines.Count ? _displayLines[index + 1].Text : "",
            _ => !string.IsNullOrWhiteSpace(line.Translation)
                ? line.Translation
                : index + 1 < _displayLines.Count ? _displayLines[index + 1].Text : "",
        };
        return (primary, secondary);
    }

    private (string Primary, string Secondary) GetInfoContent()
    {
        var title = _query?.Title ?? _snapshot.Title;
        var status = _doc?.PureMusic == true ? "纯音乐，请欣赏" : "暂无歌词";
        return (FormatTitle(title), status);
    }

    private void UpdateContentForPosition(long positionMs, bool animate)
    {
        if (!_hasTrack || _query == null) return;

        if (_doc == null)
        {
            // 正在加载歌词：保持开场卡片（歌名 + 歌手）
            var header = BuildHeader(_query.Title, _query.Artist);
            SetShown(header.Primary, header.Secondary, animate);
            return;
        }

        if (_displayLines.Count == 0)
        {
            // 纯音乐 / 暂无歌词：单行信息卡
            var info = GetInfoContent();
            SetShown(info.Primary, info.Secondary, animate);
            return;
        }

        var seconds = (positionMs + _settings.LyricOffsetMs) / 1000.0;
        var index = FindIndex(_displayLines, seconds);
        if (index == _currentIndex) return;
        _currentIndex = index;
        var content = ResolveLine(index);
        SetShown(content.Primary, content.Secondary, animate);
    }

    private static int FindIndex(List<LyricLine> lines, double seconds)
    {
        // lines 按时间升序；返回最后一个 Time <= seconds 的下标，均不满足时返回 0
        int low = 0, high = lines.Count;
        while (low < high)
        {
            var mid = (low + high) >> 1;
            if (lines[mid].Time <= seconds) low = mid + 1;
            else high = mid;
        }

        return Math.Max(0, low - 1);
    }

    private void SetShown(string primary, string secondary, bool animate)
    {
        primary ??= "";
        secondary ??= "";
        if (_shownPrimary == primary && _shownSecondary == secondary) return;
        _shownPrimary = primary;
        _shownSecondary = secondary;
        _overlay.SetContent(primary, secondary, animate);
    }

    // ---------------------------------------------------------------- 演示模式

    private void SetupDemo()
    {
        _query = new TrackQuery { Title = "晴天", Artist = "周杰伦", DurationMs = 269000 };
        _doc = new LyricDocument { Source = "演示" };
        _hasTrack = true;
        _infoMode = false;
        _displayLines = new List<LyricLine>
        {
            new() { Time = -1, Text = FormatTitle(_query.Title), Translation = _query.Artist },
            new() { Time = 0, Text = "故事的小黄花", Translation = "The little yellow flower of the story" },
            new() { Time = 3, Text = "从出生那年就飘着", Translation = "Has been drifting since the year I was born" },
            new() { Time = 6, Text = "童年的荡秋千", Translation = "The swing of my childhood" },
            new() { Time = 9, Text = "随记忆一直晃到现在", Translation = "Keeps swaying in my memory till now" },
            new() { Time = 12, Text = "Re So So Si Do Si La So La Si Si Si Si La Si La So", Translation = "这是一句很长很长的歌词，用来测试超出宽度时的自动滚动效果" },
        };
        _currentIndex = AnimHeaderIndex;
        _demoIndex = -1;
        _demoNextTick = Environment.TickCount64;
    }

    private void AdvanceDemo(long now)
    {
        if (now < _demoNextTick) return;
        _demoIndex = (_demoIndex + 1) % _displayLines.Count;
        _currentIndex = _demoIndex;
        var content = ResolveLine(_demoIndex);
        SetShown(content.Primary, content.Secondary, animate: true);
        _demoNextTick = now + (content.Primary.Length > 30 ? 9000 : 3000);
    }

    // ---------------------------------------------------------------- 菜单样式

    private sealed class DarkColorTable : ProfessionalColorTable
    {
        private static readonly Color Bg = Color.FromArgb(35, 35, 42);
        private static readonly Color Hover = Color.FromArgb(56, 66, 96);

        public override Color ToolStripDropDownBackground => Bg;
        public override Color MenuBorder => Color.FromArgb(72, 72, 88);
        public override Color MenuItemBorder => Color.FromArgb(90, 120, 190);
        public override Color MenuItemSelected => Hover;
        public override Color MenuItemSelectedGradientBegin => Hover;
        public override Color MenuItemSelectedGradientEnd => Hover;
        public override Color MenuItemPressedGradientBegin => Bg;
        public override Color MenuItemPressedGradientEnd => Bg;
        public override Color ImageMarginGradientBegin => Bg;
        public override Color ImageMarginGradientMiddle => Bg;
        public override Color ImageMarginGradientEnd => Bg;
        public override Color SeparatorDark => Color.FromArgb(64, 64, 78);
        public override Color SeparatorLight => Color.FromArgb(64, 64, 78);
    }

    private sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer() : base(new DarkColorTable())
        {
            RoundedEdges = false;
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            using var font = new Font("Segoe UI Symbol", 9.5f, FontStyle.Bold);
            TextRenderer.DrawText(
                e.Graphics, "✓", font, e.ImageRectangle, Color.FromArgb(122, 167, 255),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled)
            {
                base.OnRenderMenuItemBackground(e);
                return;
            }

            var rect = new Rectangle(2, 0, e.Item.Width - 4, e.Item.Height);
            using var brush = new SolidBrush(Color.FromArgb(56, 66, 96));
            e.Graphics.FillRectangle(brush, rect);
        }
    }
}
