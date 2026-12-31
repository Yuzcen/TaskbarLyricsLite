using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace TaskbarLyricsLite.UI;

/// <summary>On-demand native settings window hosting only the embedded, offline settings document.</summary>
internal sealed class WebSettingsForm : Form
{
    private const string Document = "TaskbarLyricsLite.SettingsPage.html";
    private readonly SettingsEditSession _session;
    private readonly Func<string?> _openLogs;
    private WebView2? _web;
    private CancellationTokenSource? _releaseRequest;
    private PublishedRelease[] _releases = [];
    private PublishedRelease? _offer;
    private CancellationTokenSource? _manualCheck;
    private readonly Func<CancellationToken, Task<PublishedRelease?>> _checkLatest;
    internal event Action? ManualCheckStarted;
    private bool _ready, _initializing, _presented, _failed;
    private bool _confirmingClose;
    internal bool ExitRequested { get; private set; }
    private bool? _lastMaximizedChrome;
    private bool _reportedChrome;
    private readonly System.Windows.Forms.Timer _startupTimeout = new() { Interval = 15000 };
    public event Action? RuntimeFailed;

    public WebSettingsForm(SettingsEditSession session, Func<string?> openLogs,
        Func<CancellationToken, Task<PublishedRelease?>>? checkLatest = null)
    {
        _checkLatest = checkLatest ?? PublishedRelease.CheckAsync;
        _session = session;
        _openLogs = openLogs;
        Text = "任务栏歌词 Lite";
        FormBorderStyle = FormBorderStyle.None;
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = true;
        BackColor = Color.FromArgb(17, 21, 27);
        Padding = Padding.Empty;
        _startupTimeout.Tick += (_, _) => { _startupTimeout.Stop(); if (!_presented) Fail(new TimeoutException("设置界面未能完成初始化")); };
        ClientSize = new Size(936, 790);
        MinimumSize = new Size(365, 330);
        try
        {
            using var stream = typeof(WebSettingsForm).Assembly.GetManifestResourceStream("TaskbarLyricsLite.app.ico");
            if (stream != null) Icon = new Icon(stream);
        }
        catch { }
    }

    public static bool RuntimeAvailable()
    {
        try { return !string.IsNullOrWhiteSpace(CoreWebView2Environment.GetAvailableBrowserVersionString()); }
        catch (Exception ex) { Log.Warn("WebView2 不可用: " + ex.Message); return false; }
    }

    internal void Present()
    {
        if (_presented)
        {
            TrayApp.PresentSettings(this);
            return;
        }
        if (_initializing || IsDisposed || _failed) return;
        _initializing = true;
        _ = InitializePageAsync();
    }

    private async Task PresentFirstFrameAsync()
    {
        if (IsDisposed || _failed || _presented || !_startupTimeout.Enabled || _web?.CoreWebView2 is not { } core) return;
        _startupTimeout.Stop();
        try
        {
            // CapturePreviewAsync may never complete for a hidden WebView2 (WebView2Feedback #579).
            // Capture the compositor viewport while the HWND is hidden so Windows can animate its first show.
            await core.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", """{"format":"png","fromSurface":true}""")
                .WaitAsync(TimeSpan.FromMilliseconds(750));
            if (!IsDisposed && !_failed) Log.Info("[界面] 设置首帧已就绪，显示窗口");
        }
        catch (Exception ex)
        {
            if (!IsDisposed && !_failed) Log.Warn("设置首帧预渲染失败，显示已加载的设置页: " + ex.Message);
        }
        if (IsDisposed || _failed || _presented) return;
        _presented = true;
        TrayApp.PresentSettings(this);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            // The non-client area is still entirely custom (WM_NCCALCSIZE).
            // WS_CAPTION + WS_THICKFRAME describe an ordinary resizable top-level window
            // to DWM so it can provide native clipping, shadow and window gestures.
            const int WS_CAPTION = 0x00C00000, WS_THICKFRAME = 0x00040000;
            const int WS_SYSMENU = 0x00080000, WS_MINIMIZEBOX = 0x00020000, WS_MAXIMIZEBOX = 0x00010000;
            cp.Style |= WS_CAPTION | WS_THICKFRAME | WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _lastMaximizedChrome = null;
        ApplyNativeChrome(force: true);
    }

    // https://learn.microsoft.com/windows/apps/desktop/modernize/apply-rounded-corners
    // https://learn.microsoft.com/windows/win32/api/dwmapi/ne-dwmapi-dwmwindowattribute
    private void ApplyNativeChrome(bool force = false)
    {
        if (!IsHandleCreated || IsDisposed) return;
        var maximized = WindowState == FormWindowState.Maximized || IsZoomed(Handle);
        if (!force && _lastMaximizedChrome == maximized) return;
        _lastMaximizedChrome = maximized;
        try
        {
            // Opt the custom chrome into the OS's real rounded corners. DWM itself
            // decides whether a snapped/maximized window should be square.
            uint preference = maximized ? 1u : 2u; // DWMWCP_DONOTROUND / DWMWCP_ROUND
            uint border = 0xFFFFFFFE; // DWMWA_COLOR_NONE: no system outline; shadow remains native
            uint dark = 1;
            var cornerHr = DwmSetWindowAttribute(Handle, 33, ref preference, sizeof(uint));
            var borderHr = DwmSetWindowAttribute(Handle, 34, ref border, sizeof(uint));
            var darkHr = DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(uint));
            if (darkHr != 0) DwmSetWindowAttribute(Handle, 19, ref dark, sizeof(uint));
            if (!_reportedChrome)
            {
                _reportedChrome = true;
                Log.Info($"[界面] DWM 外框: corner=0x{cornerHr:X8}, border=0x{borderHr:X8}");
            }
            // Before Windows 11, or in sessions that don't provide rounded corners,
            // leave the native rectangular fallback intact (no window region/per-pixel alpha).
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        ApplyNativeChrome(force: true);
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        ApplyNativeChrome(force: true);
    }

    private async Task InitializePageAsync()
    {
        _startupTimeout.Start();
        try
        {
            // Create and size the HWND for WebView2 without making it visible.
            _ = Handle;
            FitToWorkingArea(initial: true);
            _web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = BackColor };
            Controls.Add(_web);
            var env = await CoreWebView2Environment.CreateAsync(userDataFolder: Path.Combine(AppPaths.DataDir, "settings-webview"));
            if (IsDisposed) return;
            await _web.EnsureCoreWebView2Async(env);
            if (IsDisposed || _web.CoreWebView2 == null) return;
            var core = _web.CoreWebView2;
            core.Settings.IsWebMessageEnabled = true;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.Settings.AreDefaultScriptDialogsEnabled = false;
            var firstNavigation = true;
            core.NavigationStarting += (_, args) =>
            {
                // NavigateToString begins at a data URI but exposes an about:blank document.
                // Admit that single internal load; all later navigation is denied.
                if (firstNavigation && args.Uri.StartsWith("data:text/html", StringComparison.OrdinalIgnoreCase))
                    firstNavigation = false;
                else args.Cancel = true;
            };
            core.NavigationCompleted += (_, args) =>
            {
                if (!args.IsSuccess && !_ready && !IsDisposed)
                    BeginInvoke(() => Fail(new InvalidOperationException("加载设置文档失败: " + args.WebErrorStatus)));
            };
            core.FrameNavigationStarting += (_, args) => args.Cancel = true;
            core.NewWindowRequested += (_, args) => args.Handled = true;
            core.PermissionRequested += (_, args) => args.State = CoreWebView2PermissionState.Deny;
            core.DownloadStarting += (_, args) => args.Cancel = true;
            core.AddWebResourceRequestedFilter("http://*", CoreWebView2WebResourceContext.All);
            core.AddWebResourceRequestedFilter("https://*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, args) =>
                args.Response = env.CreateWebResourceResponse(null, 403, "Forbidden", "Content-Type: text/plain");
            core.WebMessageReceived += Receive;
            core.ProcessFailed += (_, args) =>
            {
                if (!IsDisposed && args.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited)
                    BeginInvoke(() => Fail(new InvalidOperationException("设置界面进程已退出")));
            };
            using var stream = typeof(WebSettingsForm).Assembly.GetManifestResourceStream(Document)
                ?? throw new InvalidOperationException("缺少设置界面资源");
            using var reader = new StreamReader(stream);
            core.NavigateToString(reader.ReadToEnd());
            Log.Info("[界面] WebView2 设置窗口已初始化");
        }
        catch (Exception ex) { if (!IsDisposed) Fail(ex); }
    }

    private void Fail(Exception error)
    {
        if (_failed || IsDisposed) return;
        _failed = true;
        Log.Warn("设置界面初始化或运行失败，切换原生设置: " + error.Message);
        try { _session.Revert(); } catch (Exception ex) { Log.Warn("恢复设置失败: " + ex.Message); }
        RuntimeFailed?.Invoke();
        Dispose();
    }

    private void Receive(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        // Navigation is locked to our embedded about:blank document, and no frames or host objects are permitted.
        if (IsDisposed || !string.Equals(e.Source, "about:blank", StringComparison.Ordinal)) return;
        long? requestId = null;
        try
        {
            var json = e.WebMessageAsJson;
            if (json.Length > 16384) throw new InvalidOperationException("设置消息过长");
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;
            if (root.TryGetProperty("requestId", out var rid) && rid.TryGetInt64(out var number)) requestId = number;
            var type = root.GetProperty("type").GetString();
            if (type == "ready")
            {
                if (_ready) return;
                _ready = true;
                SendState("init", fonts: FontChoices());
                if (_offer != null) ShowUpdate(_offer);
                return;
            }
            if (!_ready) return;

            switch (type)
            {
                case "settingsApplied":
                    _ = PresentFirstFrameAsync();
                    break;
                case "license":
                    var licenseKind = root.GetProperty("kind").GetString();
                    if (licenseKind is "mit" or "thirdParty")
                        Post(new { type = "license", kind = licenseKind, text = OpenSourceLicenses.Read(licenseKind == "thirdParty") });
                    break;
                case "preview":
                    var next = ReadSettings(root);
                    _session.Preview(next);
                    // Only reconcile if native normalization actually changed the posted settings.
                    if (!SettingsEditSession.Same(next, _session.Draft)) SendState(requestId: requestId);
                    break;
                case "commit":
                    var error = _session.Commit(ReadSettings(root));
                    SendState(error: error, requestId: requestId);
                    break;
                case "reset":
                    _session.Reset();
                    SendState(requestId: requestId);
                    break;
                case "revert":
                    _session.Revert();
                    SendState(requestId: requestId);
                    break;
                case "checkUpdates":
                    _ = CheckUpdatesAsync();
                    break;
                case "downloadUpdate":
                    if (_offer != null)
                    {
                        try { PublishedRelease.OpenPage(_offer); }
                        catch { Post(new { type = "updateError", message = "无法启动浏览器，请检查默认浏览器设置" }); }
                    }
                    break;
                case "loadReleases":
                    _ = FetchReleasesAsync(root.TryGetProperty("refresh", out var refresh) && refresh.ValueKind == JsonValueKind.True);
                    break;
                case "cancelReleases":
                    _releaseRequest?.Cancel();
                    break;
                case "openRelease":
                    var tag = root.GetProperty("tag").GetString();
                    var release = _releases.FirstOrDefault(r => r.Tag == tag);
                    if (release == null && tag != "") return;
                    try { PublishedRelease.OpenPage(release); }
                    catch { Post(new { type = "releaseError", message = "无法启动浏览器，请检查默认浏览器设置" }); }
                    break;
                case "logs":
                    var logsError = _openLogs();
                    if (logsError != null) SendState(error: logsError);
                    break;
                case "close":
                    BeginInvoke(Close);
                    break;
                case "closeDecision":
                    if (_confirmingClose) ResolveClose(root.GetProperty("choice").GetString());
                    break;
                case "minimize":
                    WindowState = FormWindowState.Minimized;
                    break;
                case "maximize":
                    if (WindowState == FormWindowState.Maximized) WindowState = FormWindowState.Normal;
                    else WindowState = FormWindowState.Maximized;
                    SendWindowState();
                    break;
                case "drag":
                    ReleaseCapture();
                    SendMessage(Handle, 0x00A1, (IntPtr)2, IntPtr.Zero);
                    break;
                case "resize":
                    if (root.TryGetProperty("edge", out var edge) && edge.TryGetInt32(out var hit))
                        BeginNativeResize(hit);
                    break;
                default:
                    Log.Warn("忽略未知设置界面消息");
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Warn("设置交互失败: " + ex.Message);
            SendState(error: "设置未能应用 " + ex.Message, requestId: requestId);
        }
    }

    // WebView covers every client pixel. Its invisible edge hit targets hand the
    // real mouse-down straight to the standard Win32 non-client sizing loop.
    // Validate edge and physical pointer/button state before starting native input.
    private void BeginNativeResize(int hit)
    {
        if (hit is < 10 or > 17 || WindowState != FormWindowState.Normal || IsZoomed(Handle) ||
            !GetCursorPos(out var cursor) || (GetAsyncKeyState(0x01) & 0x8000) == 0) return;
        var p = PointToClient(new Point(cursor.X, cursor.Y));
        var tolerance = SettingsWindowChromeGeometry.ResizeGrip(DeviceDpi) + 6;
        if (p.X < -tolerance || p.Y < -tolerance || p.X > ClientSize.Width + tolerance || p.Y > ClientSize.Height + tolerance) return;
        bool left = p.X >= -tolerance && p.X < tolerance;
        bool right = p.X >= ClientSize.Width - tolerance && p.X <= ClientSize.Width + tolerance;
        bool top = p.Y >= -tolerance && p.Y < tolerance;
        bool bottom = p.Y >= ClientSize.Height - tolerance && p.Y <= ClientSize.Height + tolerance;
        if (!(hit switch
        {
            10 => left, 11 => right, 12 => top, 13 => left && top, 14 => right && top,
            15 => bottom, 16 => left && bottom, 17 => right && bottom, _ => false,
        })) return;
        ReleaseCapture();
        // WM_NCLBUTTONDOWN gets a screen-coordinate LPARAM, including negative-monitor origins.
        var screenPoint = (IntPtr)unchecked((cursor.Y << 16) | (cursor.X & 0xffff));
        SendMessage(Handle, 0x00A1, (IntPtr)hit, screenPoint);
    }

    internal PublishedRelease? PendingUpdate => _presented ? null : _offer;

    internal void ShowUpdate(PublishedRelease release)
    {
        _offer = release;
        if (_ready)
            Post(new { type = "updateAvailable", tag = release.Tag, date = release.Date,
                current = PublishedRelease.Current, html = release.RenderHtml() });
    }

    private async Task CheckUpdatesAsync()
    {
        if (_manualCheck != null) return;
        ManualCheckStarted?.Invoke();
        using var request = new CancellationTokenSource();
        _manualCheck = request;
        try
        {
            var latest = await _checkLatest(request.Token);
            if (request.IsCancellationRequested) return;
            if (latest == null) Post(new { type = "updateResult", message = PublishedRelease.UpToDate });
            else ShowUpdate(latest);
        }
        catch (Exception ex)
        {
            if (!request.IsCancellationRequested) Post(new { type = "updateResult", message = PublishedRelease.ErrorText(ex) });
        }
        finally { _manualCheck = null; }
    }

    private async Task FetchReleasesAsync(bool refresh)
    {
        _releaseRequest?.Cancel();
        using var request = new CancellationTokenSource();
        _releaseRequest = request;
        try
        {
            var cache = ReleaseCache.Shared;
            var old = cache.Cached;
            if (old.Items.Length != 0) await SendHistoryAsync(old, request.Token);
            var fresh = await cache.HistoryAsync(refresh).WaitAsync(request.Token);
            if (old.Items.Length == 0 || fresh != old) await SendHistoryAsync(fresh, request.Token);
        }
        catch (Exception ex)
        {
            if (!request.IsCancellationRequested)
                Post(new { type = "releaseError", message = PublishedRelease.ErrorText(ex) });
        }
        finally { if (_releaseRequest == request) _releaseRequest = null; }
    }

    private async Task SendHistoryAsync(ReleaseCache.Snapshot snapshot, CancellationToken token)
    {
        var items = snapshot.Items;
        var entries = await Task.Run(() => items.Select(r =>
            new { tag = r.Tag, date = r.Date, html = r.RenderHtml() }).ToArray(), token);
        if (token.IsCancellationRequested) return;
        _releases = items;
        if (items.Length == 0 && snapshot.Error != null)
            Post(new { type = "releaseError", message = snapshot.Error });
        else
            Post(new { type = "releases", entries, status = snapshot.Error != null
                ? "暂时无法刷新，正在显示缓存" : items.FirstOrDefault()?.Status(PublishedRelease.Current) ?? "暂未找到正式版" });
    }

    private static readonly string[] RequiredSettings = JsonSerializer.SerializeToElement(new AppSettings(), SettingsEditSession.Json)
        .EnumerateObject().Select(p => p.Name).ToArray();

    private static AppSettings ReadSettings(JsonElement root)
    {
        var settings = root.GetProperty("settings");
        if (settings.ValueKind != JsonValueKind.Object || settings.EnumerateObject().Count() != RequiredSettings.Length ||
            RequiredSettings.Any(name => !settings.TryGetProperty(name, out _)))
            throw new InvalidOperationException("设置字段不完整");
        var value = settings.Deserialize<AppSettings>(SettingsEditSession.Json)
            ?? throw new InvalidOperationException("设置数据无效");
        if (value.FontFamily is { Length: > 128 }) throw new InvalidOperationException("字体名称过长");
        return value;
    }

    private static string[] FontChoices()
    {
        var common = new[] { "Microsoft YaHei UI", "Microsoft YaHei", "DengXian", "SimHei", "SimSun", "KaiTi", "Segoe UI", "Arial" };
        try
        {
            using var installed = new InstalledFontCollection();
            // Keep familiar choices first, then installed family names; the current value is always preserved.
            return common.Concat(installed.Families.Select(f => f.Name).OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (Exception ex)
        {
            Log.Warn("无法枚举系统字体: " + ex.Message);
            return common;
        }
    }

    public void ExternalStateChanged(string? error = null) => SendState(error: error);

    private void SendState(string type = "state", string[]? fonts = null, string? error = null, long? requestId = null)
    {
        if (!_ready || IsDisposed) return;
        var message = new { type, version = PublishedRelease.Current, settings = _session.Draft, baseline = _session.Baseline,
            maximized = WindowState == FormWindowState.Maximized, fonts, error, requestId };
        Post(message);
    }

    private void SendWindowState() => Post(new { type = "window", maximized = WindowState == FormWindowState.Maximized });

    private void Post(object message)
    {
        if (!_ready || IsDisposed || _web?.CoreWebView2 == null) return;
        try { _web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(message, SettingsEditSession.Json)); }
        catch (Exception ex) { Log.Warn("无法同步设置界面: " + ex.Message); }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        // The WebView fills the actual rounded HWND. Never paint a resize-grip border.
        Padding = Padding.Empty;
        ApplyNativeChrome();
        SendWindowState();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        ApplyNativeChrome(force: true);
        BeginInvoke(() => FitToWorkingArea(initial: false));
    }

    private void FitToWorkingArea(bool initial)
    {
        if (IsDisposed || WindowState != FormWindowState.Normal) return;
        var work = Screen.FromControl(this).WorkingArea;
        var scale = DeviceDpi / 96f;
        MinimumSize = new Size(Math.Min((int)(365 * scale), work.Width), Math.Min((int)(330 * scale), work.Height));
        var w = Math.Min(initial ? (int)(936 * scale) : Width, work.Width);
        var h = Math.Min(initial ? (int)(790 * scale) : Height, work.Height);
        SetBounds(initial ? work.Left + (work.Width - w) / 2 : Math.Clamp(Left, work.Left, work.Right - w),
            initial ? work.Top + (work.Height - h) / 2 : Math.Clamp(Top, work.Top, work.Bottom - h), w, h);
    }

    internal void RequestExit()
    {
        ExitRequested = true;
        Close();
    }

    private void ResolveClose(string? choice)
    {
        if (choice == "cancel")
        {
            _confirmingClose = ExitRequested = false;
            return;
        }
        try
        {
            if (choice == "save")
            {
                if (_session.Commit(_session.Draft) is { } error)
                {
                    Post(new { type = "closeError", error });
                    return;
                }
            }
            else if (choice == "discard") _session.Revert();
            else return;
        }
        catch (Exception ex)
        {
            Post(new { type = "closeError", error = "处理设置失败，请重试。" + ex.Message });
            return;
        }
        _confirmingClose = false;
        // Do not tear down WebView2 during its WebMessageReceived callback.
        BeginInvoke(Close);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_session.Dirty && !_failed)
        {
            if (e.CloseReason == CloseReason.WindowsShutDown || e.CloseReason == CloseReason.TaskManagerClosing)
            {
                // Never silently persist an unfinished edit during OS shutdown.
                _session.Revert();
            }
            else
            {
                e.Cancel = true;
                _confirmingClose = true;
                if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                Activate();
                _web?.Focus();
                Post(new { type = "confirmClose", exiting = ExitRequested });
            }
        }
        base.OnFormClosing(e);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0083) // WM_NCCALCSIZE: custom client with native outer frame/shadow
        {
            // Standard maximized captioned windows extend their invisible resize frame
            // beyond the work area. Our custom full-client window must not place UI there.
            // The first RECT is the proposed window rect for both wParam variants.
            if (m.LParam != IntPtr.Zero && IsZoomed(m.HWnd))
            {
                var proposed = Marshal.PtrToStructure<Native.RECT>(m.LParam);
                var monitor = MonitorFromRect(ref proposed, Native.MONITOR_DEFAULTTONEAREST);
                var info = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
                if (monitor != IntPtr.Zero && Native.GetMonitorInfo(monitor, ref info))
                {
                    var client = SettingsWindowChromeGeometry.MaximizedClient(proposed.ToRectangle(), info.rcWork.ToRectangle());
                    Marshal.StructureToPtr(new Native.RECT
                    {
                        Left = client.Left, Top = client.Top, Right = client.Right, Bottom = client.Bottom,
                    }, m.LParam, false);
                }
            }
            m.Result = IntPtr.Zero;
            return;
        }
        if (m.Msg == 0x0084 && WindowState == FormWindowState.Normal)
        {
            var point = PointToClient(new Point(unchecked((short)m.LParam.ToInt64()), unchecked((short)(m.LParam.ToInt64() >> 16))));
            int edge = SettingsWindowChromeGeometry.ResizeGrip(DeviceDpi);
            bool l = point.X < edge, r = point.X >= ClientSize.Width - edge;
            bool t = point.Y < edge, b = point.Y >= ClientSize.Height - edge;
            var hit = t ? (l ? 13 : r ? 14 : 12) : b ? (l ? 16 : r ? 17 : 15) : l ? 10 : r ? 11 : 1;
            m.Result = (IntPtr)hit; return;
        }
        base.WndProc(ref m);
        if (m.Msg is 0x031A or 0x031E or 0x0320) // theme, composition, system accent changes
            ApplyNativeChrome(force: true);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _ready = false;
            _manualCheck?.Cancel();
            _releaseRequest?.Cancel();
            _startupTimeout.Dispose();
            if (_web != null)
            {
                if (_web.CoreWebView2 != null) _web.CoreWebView2.WebMessageReceived -= Receive;
                _web.Dispose();
                _web = null;
            }
        }
        base.Dispose(disposing);
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, uint attribute, ref uint value, uint size);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromRect(ref Native.RECT rect, uint flags);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Native.POINT point);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll", CharSet = CharSet.Auto)] private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wp, IntPtr lp);
}
