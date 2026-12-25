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
    private bool _ready, _initializing, _failed;
    private readonly System.Windows.Forms.Timer _startupTimeout = new() { Interval = 15000 };
    public event Action? RuntimeFailed;

    public WebSettingsForm(SettingsEditSession session, Func<string?> openLogs)
    {
        _session = session;
        _openLogs = openLogs;
        Text = "任务栏歌词 Lite";
        FormBorderStyle = FormBorderStyle.None;
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = true;
        BackColor = Color.FromArgb(17, 21, 27);
        Padding = new Padding(4);
        _startupTimeout.Tick += (_, _) => { _startupTimeout.Stop(); if (!_ready) Fail(new TimeoutException("设置界面未能加载")); };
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

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            // Borderless custom chrome backed by real Windows resize/snap/minimize/maximize semantics.
            cp.Style |= 0x00040000 | 0x00080000 | 0x00020000 | 0x00010000;
            return cp;
        }
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        FitToWorkingArea(initial: true);
        if (_initializing || _web != null) return;
        _initializing = true;
        _startupTimeout.Start();
        try
        {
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
                _ready = true;
                _startupTimeout.Stop();
                SendState("init", fonts: FontChoices());
                return;
            }
            if (!_ready) return;

            switch (type)
            {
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
                case "logs":
                    var logsError = _openLogs();
                    if (logsError != null) SendState(error: logsError);
                    break;
                case "close":
                    BeginInvoke(Close);
                    break;
                case "minimize":
                    WindowState = FormWindowState.Minimized;
                    break;
                case "maximize":
                    if (WindowState == FormWindowState.Maximized) WindowState = FormWindowState.Normal;
                    else { MaximizedBounds = Screen.FromControl(this).WorkingArea; WindowState = FormWindowState.Maximized; }
                    SendWindowState();
                    break;
                case "drag":
                    ReleaseCapture();
                    SendMessage(Handle, 0x00A1, (IntPtr)2, IntPtr.Zero);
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

    private static AppSettings ReadSettings(JsonElement root)
    {
        var settings = root.GetProperty("settings");
        if (settings.ValueKind != JsonValueKind.Object || settings.EnumerateObject().Count() != 22)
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
        var message = new { type, settings = _session.Draft, baseline = _session.Baseline,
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
        Padding = WindowState == FormWindowState.Maximized ? Padding.Empty : new Padding(Math.Max(4, (int)(4 * DeviceDpi / 96f)));
        SendWindowState();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        BeginInvoke(() => FitToWorkingArea(initial: false));
    }

    private void FitToWorkingArea(bool initial)
    {
        if (IsDisposed || WindowState != FormWindowState.Normal) return;
        var work = Screen.FromControl(this).WorkingArea;
        var scale = DeviceDpi / 96f;
        MinimumSize = new Size(Math.Min((int)(365 * scale), work.Width), Math.Min((int)(330 * scale), work.Height));
        var w = Math.Min(initial ? (int)(936 * scale) + 8 : Width, work.Width);
        var h = Math.Min(initial ? (int)(790 * scale) + 8 : Height, work.Height);
        SetBounds(initial ? work.Left + (work.Width - w) / 2 : Math.Clamp(Left, work.Left, work.Right - w),
            initial ? work.Top + (work.Height - h) / 2 : Math.Clamp(Top, work.Top, work.Bottom - h), w, h);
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
                var result = MessageBox.Show(this, "是否保存本次设置更改？\n选择“否”将恢复到修改前的设置。", Text,
                    MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (result == DialogResult.Cancel) { e.Cancel = true; return; }
                if (result == DialogResult.Yes)
                {
                    var error = _session.Commit(_session.Draft);
                    if (error != null)
                    {
                        MessageBox.Show(this, error, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                        e.Cancel = true; return;
                    }
                }
                else _session.Revert();
            }
        }
        base.OnFormClosing(e);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0083) { m.Result = IntPtr.Zero; return; } // WM_NCCALCSIZE: all client, no unwanted system frame
        if (m.Msg == 0x0084 && WindowState == FormWindowState.Normal)
        {
            var point = PointToClient(new Point(unchecked((short)m.LParam.ToInt64()), unchecked((short)(m.LParam.ToInt64() >> 16))));
            int edge = Math.Max(4, (int)(4 * DeviceDpi / 96f));
            bool l = point.X < edge, r = point.X >= ClientSize.Width - edge;
            bool t = point.Y < edge, b = point.Y >= ClientSize.Height - edge;
            var hit = t ? (l ? 13 : r ? 14 : 12) : b ? (l ? 16 : r ? 17 : 15) : l ? 10 : r ? 11 : 1;
            m.Result = (IntPtr)hit; return;
        }
        base.WndProc(ref m);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _ready = false;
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

    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll", CharSet = CharSet.Auto)] private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wp, IntPtr lp);
}
