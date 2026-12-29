using System.Drawing;
using System.Drawing.Imaging;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;
using TaskbarLyricsLite;
using TaskbarLyricsLite.UI;
using TaskbarLyricsLite.Smtc;

internal static class Program
{
    private static int _checks;
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private static void Check(bool passed, string label)
    {
        if (!passed) throw new InvalidOperationException(label);
        _checks++;
    }
    [STAThread]
    private static int Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        if (args is ["--web-preview", var output])
        {
            CheckWebReleases(output);
            CheckPlaybackDisplay();
            CheckTrayDiscard();
            Console.WriteLine("PASS: settings motion, release views and playback display");
            return 0;
        }
        if (args is ["--latest-only"])
        {
            var latest = PublishedRelease.CheckAsync(CancellationToken.None).GetAwaiter().GetResult();
            Console.WriteLine(latest?.Tag ?? PublishedRelease.UpToDate);
            return 0;
        }
        CheckProbeAsync().GetAwaiter().GetResult();
        CheckPlayback();
        CheckReleaseCacheAsync().GetAwaiter().GetResult();
        CheckReleases();
        CheckSettings();
        CheckRenderer();
        if (args.Contains("--isolated-desktop")) { CheckTaskbarSurface(); CheckNative(); }
        Console.WriteLine($"PASS: {_checks} Windows settings, renderer{(args.Contains("--isolated-desktop") ? ", taskbar and native popup" : "")} checks.");
        return 0;
    }

    private static void CheckPlayback()
    {
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        Check(SmtcWatcher.IsRunningInSession(self.ProcessName), "detect running process in this Windows session");
        Check(!SmtcWatcher.IsRunningInSession("missing-" + Guid.NewGuid().ToString("N")), "detect missing process");
        Check(TrayApp.FormatTitle("minamo") == "「minamo」", "title card brackets");
        Check(TrayApp.FormatTitle("  ") == "", "no empty brackets");
        Check(TrayApp.FormatTitle("A & B☆") == "「A & B☆」", "inner punctuation retained");
        foreach (var title in new[] { "「minamo」", "『歌』", "《夜》", "【夜】", "“☆”", "[demo]", "(demo)" })
            Check(TrayApp.FormatTitle(title) == title, "preserve existing delimiters " + title);
        Check(SmtcWatcher.IsNetEaseApp("CloudMusic.exe") && SmtcWatcher.IsNetEaseApp("NetEase.CloudMusic"), "NetEase desktop sessions");
        foreach (var other in new[] { "Spotify.exe", "QQMusic.exe", "msedge.exe", "NCMPlayer", "NetEase.Game", "FakeCloudMusic.exe" })
            Check(!SmtcWatcher.IsNetEaseApp(other), "ignore " + other);
        using var queue = JsonDocument.Parse("""
            {"list":[{"track":null},{"track":{"id":23,"name":"Test","duration":180000,
             "artists":[{"name":"A"},{"name":"B"}],"album":{"name":"Studio"}}}]}
            """);
        Check(NetEaseProgress.MatchQueue(queue.RootElement, "Test", "A / B", "Studio") == new QueueTrack(23,180000), "match queue artists and duration");
        Check(NetEaseProgress.MatchQueue(queue.RootElement, "Test", "C", "") == default, "ignore unrelated artist");
        Check(NetEaseProgress.MatchQueue(queue.RootElement, "Test", "A", "Live") == default, "ignore other album");
        var pixels = Enumerable.Repeat(0x404049, 1200).ToArray();
        Check(NetEaseProgress.FindEdge(pixels) == -1, "no progress inferred from a blank bar");
        Array.Fill(pixels, 0xc33c55, 0, 300);
        pixels[120] = 0xffffff;
        Check(NetEaseProgress.FindEdge(pixels) == 300, "read quarter bar with a marker");
        pixels[412] = 0xc33c55;
        Check(NetEaseProgress.FindEdge(pixels) == -1, "reject disconnected red regions");
        var bar = Enumerable.Repeat(0x404049, 1431).ToArray();
        Array.Fill(bar, 0xc33c56, 0, 938);
        Check(NetEaseProgress.FindEdge(bar, 1.25) == 938, "normal desktop position");
        Array.Fill(bar, 0xffffff, 928, 20);
        bar[928] = 0xfce7e9;
        Check(NetEaseProgress.FindEdge(bar, 1.25) == 938, "hover must not rewind by ten pixels");
        Array.Fill(bar, 0xffffff, 436, 10);
        Check(NetEaseProgress.FindEdge(bar, 1.25) == 938, "hover ignores the smaller song marker");
        Array.Fill(bar, 0x0a3a49);
        for (int x = 0; x < 939; x++) bar[x] = 0x0b495b + x * 155 / 939;
        Array.Fill(bar, 0xe7f2f5, 355, 4);
        Check(NetEaseProgress.FindEdge(bar, 1.25) == 939, "blue gradient with a song marker");
        Array.Fill(bar, 0x271f34);
        Array.Fill(bar, 0x7357a0, 0, 149);
        Array.Fill(bar, 0xeae9eb, 469, 4);
        Check(NetEaseProgress.FindEdge(bar, 1.25) == 149, "purple gradient with marker after position");
        for (int x = 455; x <= 493; x++)
        {
            Array.Fill(bar, 0x271f34);
            Array.Fill(bar, 0x7357a0, 0, x);
            Array.Fill(bar, 0xeae9eb, 469, 10);
            Array.Fill(bar, 0xffffff, x - 10, 20);
            Check(NetEaseProgress.FindEdge(bar, 1.25) == x, "dragging through a marker at " + x);
        }
        Array.Fill(bar, 0x271f34);
        Array.Fill(bar, 0xffffff, 0, 10);
        Check(NetEaseProgress.FindEdge(bar, 1.25) == 0, "drag to beginning");
        Array.Fill(bar, 0x7357a0);
        Array.Fill(bar, 0xffffff, 1421, 10);
        Check(NetEaseProgress.FindEdge(bar, 1.25) == 1431, "drag to end");
        var clock = new PlaybackClock();
        long Step(long now, bool playing, long? position, bool seek = false, double rate = 1)
        {
            var result = clock.Update(now, playing, rate, 180000, null,
                position is long ms ? new BarSample(now, ms, 100) : null, out var jumped);
            Check(jumped == seek, "seek detection at " + now);
            return result;
        }
        Check(Step(1000,true,65000,true)==65000, "launch mid-track");
        Check(Step(3000,true,null)==67000, "interpolate through a delayed poll");
        Check(Step(3100,true,120000,true)==120000, "seek forward");
        Check(Step(3300,false,null)==120200 && Step(8000,false,null)==120200, "pause freezes position");
        Check(Step(8100,false,18000,true)==18000 && Step(9100,false,null)==18000, "seek backward while paused");
        Check(Step(9400,true,null,false,1.5)==18000 && Step(10400,true,null)==19500, "resume at playback rate");
        Check(Step(10500,true,18000)==19600, "unchanged stale pixel cannot rewind playback");
        Check(clock.Update(11000,true,1,180000,75000,new BarSample(11000,3000,100),out _) == 75000,
            "native timeline has priority");
        Check(new PlaybackClock().Update(20000,true,1,180000,null,new BarSample(19800,50000,100),out _) == 50200,
            "async sample latency compensated on a fresh track");
        var paused = new PlaybackClock();
        paused.Update(0, true, 1, 180000, null, new BarSample(0, 81000, 100), out _);
        Check(paused.Update(5000, false, 1, 180000, null, new BarSample(5000, 81000, 100), out var corrected) == 81000 && corrected,
            "paused seek back to last measured pixel after interpolation");
        var lines = new List<TaskbarLyricsLite.Lyrics.LyricLine> { new() { Time = -1 }, new() { Time = 20 }, new() { Time = 21.5 }, new() { Time = 95 } };
        var select = typeof(TrayApp).GetMethod("FindIndex", BindingFlags.NonPublic | BindingFlags.Static)!;
        foreach (var (ms, expected) in new[] { (96000, 3), (21072, 1), (21500, 2), (0, 0) })
            Check((int)select.Invoke(null, new object[] { lines, ms / 1000.0 })! == expected, "lyric line after seek to " + ms);
    }

    private static async Task CheckProbeAsync()
    {
        var probe = new TaskbarProbe();
        using var started = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        using var finished = new ManualResetEventSlim();
        var calls = 0;
        var apartment = ApartmentState.Unknown;
        TaskbarLayoutInfo Stall()
        {
            Interlocked.Increment(ref calls);
            apartment = Thread.CurrentThread.GetApartmentState();
            started.Set();
            resume.Wait(TimeSpan.FromSeconds(3));
            finished.Set();
            return new();
        }
        var pending = probe.MeasureAsync(Stall, 250);
        try
        {
            Check(started.Wait(1000) && apartment == ApartmentState.MTA, "UIA runs on a background MTA");
            Check(!pending.IsCompleted && await probe.MeasureAsync(Stall) == null, "coalesce while waiting for Explorer");
            try { await pending; throw new InvalidOperationException("stalled probe did not time out"); }
            catch (TimeoutException) { }
            Check(!finished.IsSet && await probe.MeasureAsync(Stall) == null && calls == 1, "no overlapping probes after timeout");
        }
        finally { resume.Set(); }
        Check(finished.Wait(1000) && await probe.MeasureAsync(Stall) == null, "discard late snapshot during backoff");
    }

    private sealed class ReleaseClock : TimeProvider
    {
        internal DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class ReleaseHandler : HttpMessageHandler
    {
        internal int Reads, Heads;
        internal bool Limited;
        internal string Latest = "v1.0.2";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            await Task.Delay(10, token).ConfigureAwait(false);
            if (request.Method == HttpMethod.Head)
            {
                Heads++;
                var redirect = new HttpResponseMessage(System.Net.HttpStatusCode.Found);
                redirect.Headers.Location = new Uri(PublishedRelease.Page + "/tag/" + Latest);
                return redirect;
            }
            Reads++;
            if (Limited)
            {
                var error = new HttpResponseMessage(System.Net.HttpStatusCode.TooManyRequests);
                error.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromHours(1));
                return error;
            }
            if (request.Headers.IfNoneMatch.Any()) return new(System.Net.HttpStatusCode.NotModified);
            var ok = new HttpResponseMessage(System.Net.HttpStatusCode.OK);
            ok.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"history\"");
            ok.Content = new StringContent("""
                [{"tag_name":"v9.0.0","draft":false,"prerelease":false,"body":"## Test"}]
                """);
            return ok;
        }
    }

    private static async Task CheckReleaseCacheAsync()
    {
        var dir = Directory.CreateTempSubdirectory("TaskbarReleaseTests-");
        var path = Path.Combine(dir.FullName, "releases.json");
        try
        {
            var handler = new ReleaseHandler();
            using var http = new HttpClient(handler);
            var time = new ReleaseClock();
            var cache = new ReleaseCache(path, http, time);
            await Task.WhenAll(cache.HistoryAsync(), cache.HistoryAsync(), cache.HistoryAsync(true)).ConfigureAwait(false);
            Check(handler.Reads == 1 && cache.Cached.Items.Length == 1, "one request for concurrent views and repeated refresh");
            cache = new ReleaseCache(path, http, time);
            await cache.HistoryAsync().ConfigureAwait(false);
            Check(handler.Reads == 1 && cache.Cached.Items.Length == 1, "persistent release cache");
            await Task.WhenAll(cache.CheckAsync(), cache.CheckAsync()).ConfigureAwait(false);
            Check(handler.Heads == 1 && handler.Reads == 1, "coalesced version checks");
            handler.Latest = "v9.0.0";
            time.Now = time.Now.AddMinutes(6);
            var newer = await cache.CheckAsync().ConfigureAwait(false);
            Check(newer?.Tag == "v9.0.0" && handler.Reads == 1, "new version reuses cached notes");
            time.Now = time.Now.AddHours(25);
            var refreshed = await cache.HistoryAsync().ConfigureAwait(false);
            Check(handler.Reads == 2 && refreshed.FetchedAt == time.Now && refreshed.Items.Length == 1, "conditional 304 refresh");
            handler.Limited = true;
            time.Now = time.Now.AddHours(25);
            var stale = await cache.HistoryAsync().ConfigureAwait(false);
            Check(handler.Reads == 3 && stale.Error != null && stale.Items.Length == 1, "rate limit keeps stale notes");
            time.Now = time.Now.AddMinutes(30);
            await new ReleaseCache(path, http, time).HistoryAsync(true).ConfigureAwait(false);
            Check(handler.Reads == 3, "retry-after survives restart");
            time.Now = time.Now.AddMinutes(31);
            await cache.HistoryAsync().ConfigureAwait(false);
            Check(handler.Reads == 4, "retry only after backoff");
        }
        finally { File.Delete(path); dir.Delete(); }
    }

    private static void CheckReleases()
    {
        var list = PublishedRelease.Parse("""
            [{"tag_name":"v1.0.9","draft":false,"prerelease":false},
             {"tag_name":"v1.0.10","draft":false,"prerelease":false,"body":"Release notes"},
             {"tag_name":"v2.0.0","draft":true,"prerelease":false},
             {"tag_name":"v3.0.0","draft":false,"prerelease":true},
             {"tag_name":"v4.0.0/other","draft":false,"prerelease":false}]
            """);
        var latest = new Uri(PublishedRelease.Page + "/tag/v1.0.10");
        Check(PublishedRelease.NewerVersion(latest, "1.0.9") == new Version(1,0,10), "manual higher version");
        Check(PublishedRelease.NewerVersion(latest, "1.0.10-netease.6") == null, "ignore local test suffix");
        Check(PublishedRelease.NewerVersion(latest, "1.1.0") == null, "never suggest downgrade");
        Check(list.Length == 2 && list[0].Tag == "v1.0.10", "numeric release order and stable tags only");
        Check(list[0].Notes == "Release notes" && list[1].Notes.Length > 0, "missing release body");
        Check(list[0].Status("1.0.9").Contains("有新版本"), "update available");
        Check(list[0].Status("1.0.10") == "已是最新正式版", "up to date");
        Check(list[0].Status("1.0.10-netease.3").Contains("暂无更高版本"), "no test build downgrade");
        Check(PublishedRelease.Parse("[]").Length == 0, "empty feed");
        var markdown = new PublishedRelease(new Version(1, 0, 2), "v1.0.2", "", """
            # TaskbarLyricsLite v1.0.2

            ## 更新内容
            - **重点** 和 `code`

            <script>bad()</script>
            """);
        var formatted = markdown.RenderHtml();
        Check(!formatted.Contains("<h1>") && formatted.Contains("<h2>更新内容</h2>") &&
            formatted.Contains("<li>") && formatted.Contains("<strong>重点</strong>") &&
            formatted.Contains("<code>code</code>") && !formatted.Contains("<script>"), "Markdown release formatting");
        using var waiting = new WebSettingsForm(new SettingsEditSession(new AppSettings(), _ => { }, _ => null), () => null);
        waiting.ShowUpdate(markdown);
        Check(waiting.PendingUpdate == markdown, "unshown offer survives WebView2 startup failure");
        using var dialog = new ReleaseDialog();
        typeof(ReleaseDialog).GetMethod("RenderNotes", Hidden)!.Invoke(dialog, new object[] { markdown.Body });
        var native = (RichTextBox)typeof(ReleaseDialog).GetField("_notes", Hidden)!.GetValue(dialog)!;
        Check(native.Text.Contains("更新内容") && native.Text.Contains("•") && !native.Text.Contains("##"), "native release headings and bullets");
        Check(dialog.Text == "更新日志", "changelog dialog");
        var read = typeof(WebSettingsForm).GetMethod("ReadSettings", BindingFlags.Static | BindingFlags.NonPublic)!;
        var root = JsonSerializer.SerializeToElement(new { settings = new AppSettings() }, SettingsEditSession.Json);
        Check(read.Invoke(null, new object[] { root }) is AppSettings, "WebView accepts current settings schema");
    }

    private static void CheckSettings()
    {
        // Use the production settings-store JSON options without touching the real profile.
        var options = (JsonSerializerOptions)typeof(SettingsStore).GetField("JsonOptions",
            BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        var old = JsonSerializer.Deserialize<AppSettings>("""{"Alignment":"Right","Animate":false}""", options)!;
        Check(old.AutoAvoid && old.Alignment == TextAlignment.Right &&
            old.EffectiveAlignment == TextAlignment.Right && !old.Animate, "v1.0.1 setting migration");
        old.AutoAvoid = false;
        var savedText = JsonSerializer.Serialize(old, options);
        var loaded = JsonSerializer.Deserialize<AppSettings>(savedText, options)!;
        Check(!loaded.AutoAvoid && loaded.Alignment == TextAlignment.Right && loaded.EffectiveAlignment == TextAlignment.Center,
            "an explicit disabled avoidance setting round-trips and preserves the previous alignment");
        Check(!savedText.Contains("EffectiveAlignment"), "derived alignment is not saved as independent state");
        using var form = new SettingsForm(loaded);
        var toggle = (ToggleSwitch)typeof(SettingsForm).GetField("_tglAvoid", Hidden)!.GetValue(form)!;
        var align = (ComboBox)typeof(SettingsForm).GetField("_cmbAlign", Hidden)!.GetValue(form)!;
        AppSettings? changed = null;
        form.SettingsChanged += s => changed = s;
        Check(!toggle.Checked && !align.Enabled && align.SelectedIndex == 1, "disabled toggle synchronized with fixed center UI");
        toggle.Checked = true;
        Check(changed is { AutoAvoid: true, Alignment: TextAlignment.Right } &&
            align.Enabled && align.SelectedIndex == 2, "enabling avoidance restores previous selection");
        align.SelectedIndex = 0;
        Check(changed is { AutoAvoid: true, Alignment: TextAlignment.Left }, "manual alignment selection propagated");
        toggle.Checked = false;
        Check(changed is { AutoAvoid: false, Alignment: TextAlignment.Left, EffectiveAlignment: TextAlignment.Center } &&
            !align.Enabled && align.SelectedIndex == 1, "disabling avoidance immediately fixes center and keeps manual choice");
        toggle.Checked = true;
        Check(changed is { AutoAvoid: true, Alignment: TextAlignment.Left } && align.SelectedIndex == 0,
            "saved left alignment restored after toggle round-trip");
        form.UpdateSettings(new AppSettings());
        Check(toggle.Checked && align.SelectedIndex == 1 && align.Enabled, "external/default setting synchronized");
    }

    private static Rectangle AlphaBounds(Bitmap bitmap)
    {
        int l = bitmap.Width, t = bitmap.Height, r = 0, b = 0;
        for (int y = 0; y < bitmap.Height; y++)
        for (int x = 0; x < bitmap.Width; x++)
        {
            if (bitmap.GetPixel(x, y).A < 40) continue;
            l = Math.Min(l, x); t = Math.Min(t, y); r = Math.Max(r, x + 1); b = Math.Max(b, y + 1);
        }
        return Rectangle.FromLTRB(l, t, r, b);
    }

    private static void CheckRenderer()
    {
        using (var style = OverlayStyle.Create(new AppSettings(), 1.25f))
        {
            Rectangle Render(string title)
            {
                using var bitmap = new Bitmap(500, 60, PixelFormat.Format32bppPArgb);
                using var g = Graphics.FromImage(bitmap);
                OverlayRenderer.Draw(g, 500, 60, style, new OverlayFrame { CurPrimary = title, CurOpacity = 1 });
                return AlphaBounds(bitmap);
            }
            var plain = Render("minamo");
            var quoted = Render(TrayApp.FormatTitle("minamo"));
            Check(quoted.Left < plain.Left - 3 && quoted.Right > plain.Right + 3, "both title brackets render");
        }
        var settings = new AppSettings { FontFamily = "Arial", PrimarySize = 12, SecondarySize = 9, Animate = false };
        settings.Alignment = TextAlignment.Left;
        settings.AutoAvoid = false;
        foreach (int dpi in new[] { 96, 120, 144, 168, 192 })
        {
            float scale = dpi / 96f;
            using var style = OverlayStyle.Create(settings, scale);
            Check(style.Alignment == TextAlignment.Center, "fixed center applied in renderer");
            Check(style.PrimaryFont.Unit == GraphicsUnit.Pixel && Math.Abs(style.PrimaryFont.Size - 16 * scale) < .01f,
                  $"font converted once at {dpi} DPI");
            int width = (int)(800 * scale), height = (int)(48 * scale);
            var frame = new OverlayFrame { CurPrimary = "HHHHHHHH", CurSecondary = "OOOO", CurOpacity = 1 };
            Rectangle? baseline = null;
            foreach (float surfaceDpi in new[] { 96f, (float)dpi, 192f })
            {
                using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
                bitmap.SetResolution(surfaceDpi, surfaceDpi);
                using var g = Graphics.FromImage(bitmap);
                OverlayRenderer.Draw(g, width, height, style, frame);
                var ink = AlphaBounds(bitmap);
                Check(ink.Width > 0 && Math.Abs((ink.Left + ink.Right) - width) <= 6 * scale,
                    $"raster centered at {dpi} DPI / surface {surfaceDpi} DPI");
                if (baseline is { } old)
                    Check(Math.Abs(old.Width - ink.Width) <= 1 && Math.Abs(old.Height - ink.Height) <= 1,
                        $"graphics DPI cannot double-scale font at {dpi} DPI / surface {surfaceDpi} DPI");
                baseline = ink;
            }
        }
    }

    [DllImport("user32", CharSet=CharSet.Unicode, SetLastError=true)] private static extern IntPtr CreateDesktop(string n, IntPtr device, IntPtr mode, uint flags, uint access, IntPtr sa);
    [DllImport("user32", SetLastError=true)] private static extern bool SetThreadDesktop(IntPtr desktop);
    [DllImport("user32")] private static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32", CharSet=CharSet.Unicode)] private static extern IntPtr CreateWindowEx(uint ex, string cls, string text, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr p);
    [DllImport("user32")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32")] private static extern bool GetWindowRect(IntPtr h, out Rect r);
    [DllImport("user32")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32")] private static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("user32")] private static extern IntPtr GetWindow(IntPtr h, uint which);
    [DllImport("user32", EntryPoint="GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr h, int index);
    [DllImport("user32")] private static extern IntPtr SetActiveWindow(IntPtr h);
    [DllImport("user32")] private static extern bool SetWindowPos(IntPtr h, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32")] private static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32")] private static extern IntPtr GetThreadDpiAwarenessContext();
    [DllImport("user32")] private static extern bool AreDpiAwarenessContextsEqual(IntPtr a, IntPtr b);
    [StructLayout(LayoutKind.Sequential)] private struct Rect
    {
        public int L,T,R,B;
        public Rectangle Rectangle => Rectangle.FromLTRB(L,T,R,B);
    }

    private static void CheckWebReleases(string output)
    {
        Directory.CreateDirectory(output);
        AppPaths.ConfigureIsolation(Path.Combine(output, "profile"));
        // 固定两条历史记录，预览与回归测试无需访问 GitHub 或依赖实时版本数量。
        Directory.CreateDirectory(AppPaths.CacheDir);
        var history = new ReleaseCache.Snapshot([
            new(new Version(1, 0, 2), "v1.0.2", "2026-12-26", "## 本次更新\n\n- 调整任务栏歌词居中位置。\n- 改进 **设置** 预览。"),
            new(new Version(1, 0, 1), "v1.0.1", "2026-12-25", "## 修复\n\n- 修复歌词换行。")
        ], DateTimeOffset.UtcNow);
        File.WriteAllText(Path.Combine(AppPaths.CacheDir, "releases-v1.json"), JsonSerializer.Serialize(history));
        var failSave = true;
        var session = new SettingsEditSession(new AppSettings(), _ => { }, _ => failSave ? "模拟保存失败" : null);
        PublishedRelease? simulated = null;
        using var form = new WebSettingsForm(session, () => null, _ => Task.FromResult(simulated))
            { Opacity = 0, ShowInTaskbar = false };
        Exception? error = null;
        var retryStarted = false;
        form.Shown += async (_, _) =>
        {
            try
            {
                await Task.Yield();
                var view = form.Controls.OfType<Microsoft.Web.WebView2.WinForms.WebView2>().Single();
                async Task WaitFor(string js)
                {
                    for (var i = 0; i < 100; i++)
                    {
                        await Task.Delay(160);
                        if (view.CoreWebView2 != null && await view.ExecuteScriptAsync(js) == "true") return;
                    }
                    throw new TimeoutException("WebView2: " + js);
                }
                async Task Capture(string name, int delay=350)
                {
                    await Task.Delay(delay);
                    using var file = File.Create(Path.Combine(output, name + ".png"));
                    await view.CoreWebView2.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, file);
                }
                await WaitFor("document.getElementById('app')?.inert === false");
                await view.ExecuteScriptAsync("""
                    window.el=id=>document.getElementById(id);
                    window.wheel=(dy,id='content')=>el(id).dispatchEvent(new WheelEvent('wheel',{deltaY:dy,bubbles:true,cancelable:true}));
                    window.bottomGap=()=>el('content').getBoundingClientRect().bottom-el('panel-sync').getBoundingClientRect().bottom;
                    el('tab-sync').click();
                    """);
                await WaitFor("el('tab-sync').hasAttribute('aria-current') && Math.abs(bottomGap()-14)<2");
                await Capture("scroll-end");
                await view.ExecuteScriptAsync("document.getElementById('tab-display').click()");
                Console.WriteLine("WebView2 motion: " + await view.ExecuteScriptAsync("""
                    ({reduce:matchMedia('(prefers-reduced-motion: reduce)').matches,
                      card:getComputedStyle(document.querySelector('.setting-card .card-motion')).transitionDuration})
                    """));
                await view.ExecuteScriptAsync("document.getElementById('tab-settings').click()");
                await Capture("settings-motion");
                Check(await view.ExecuteScriptAsync("""
                    el('SettingsMotion').type==='range' && el('SettingsMotion').value==='0' &&
                    el('SettingsMotion').getAttribute('aria-valuetext')==='跟随系统' &&
                    document.querySelector('#panel-settings .row').contains(el('SettingsMotion')) &&
                    el('AutoCheckUpdates').getAttribute('aria-checked')==='true'
                    """) == "true", "motion slider comes first, update checks enabled");
                // Exercise the transparent range input over the three visible labels.
                async Task DragMotion(string type, int position)
                {
                    var point = JsonSerializer.Deserialize<double[]>(await view.ExecuteScriptAsync($$"""
                        (()=>{const r=el('SettingsMotion').getBoundingClientRect();
                          return [r.left+r.width*({{position}}+.5)/3,r.top+r.height/2]})()
                        """))!;
                    await view.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                        JsonSerializer.Serialize(new { type, x=point[0], y=point[1], button="left",
                            buttons=type=="mouseReleased" ? 0 : 1, clickCount=1 }));
                }
                await DragMotion("mousePressed", 0);
                await DragMotion("mouseMoved", 1);
                await WaitFor("el('SettingsMotion').getAttribute('aria-valuetext')==='开启'");
                await DragMotion("mouseMoved", 2);
                await DragMotion("mouseReleased", 2);
                await WaitFor("el('SettingsMotion').getAttribute('aria-valuetext')==='关闭'");
                await view.ExecuteScriptAsync("el('revert').click()");
                await WaitFor("el('SettingsMotion').value==='0' && !el('app').classList.contains('dirty')");
                foreach (var mode in new[] { MotionMode.On, MotionMode.Off, MotionMode.System })
                {
                    var result = await view.ExecuteScriptAsync($$"""
                        (()=>{
                          const el=id=>document.getElementById(id);
                          const range=el("SettingsMotion");
                          range.valueAsNumber={{(int)mode}};
                          range.dispatchEvent(new Event("input",{bubbles:true}));
                          const mode=["System","On","Off"][range.valueAsNumber];
                          const reduced=mode==="Off"||(mode==="System"&&matchMedia("(prefers-reduced-motion: reduce)").matches);
                          const css=parseFloat(getComputedStyle(document.querySelector(".setting-card .card-motion")).transitionDuration)>0;
                          el("tab-settings").click();el("tab-settings").click();
                          const page=el("panel-settings").getAnimations().length>0;
                          return mode==="{{mode}}"&&css===!reduced&&page===!reduced;
                        })()
                        """);
                    Check(result == "true", "animation policy " + mode);
                    await Task.Delay(300);
                    Check(session.Draft.SettingsMotion == mode && session.Draft.Animate, "independent motion preview " + mode);
                    if (mode != MotionMode.System)
                    {
                        await view.ExecuteScriptAsync("el('tab-settings').click();el('content').scrollTop=0");
                        await Task.Delay(220);
                        var smooth = await view.ExecuteScriptAsync("wheel(160);el('content').scrollTop===0");
                        Check(smooth == (mode == MotionMode.On ? "true" : "false"), "wheel obeys motion setting");
                        await WaitFor("Math.abs(el('content').scrollTop-160)<2");
                        await view.ExecuteScriptAsync("for(let i=0;i<40;i++)wheel(140)");
                        await WaitFor("el('content').scrollTop>=el('content').scrollHeight-el('content').clientHeight-2");
                        if (mode == MotionMode.On)
                        {
                            // Rolling trace: one realistic wheel run (25ms per notch, 100px)
                            // from the top to past the bottom. Reference A's smooth follow
                            // carries the list; reference B's rubber intake and spring turn
                            // the overflow into a damped give while the thumb squashes at
                            // the bottom stop.
                            await view.ExecuteScriptAsync("""
                                (()=>{
                                  window.__lift=()=>{const m=/matrix\(([^)]+)\)/.exec(getComputedStyle(el('lyrics-stack')).transform);return m?-parseFloat(m[1].split(',')[5]):0};
                                  window.__watch=ms=>{window.__peakLift=0;const t0=performance.now();const loop=()=>{const l=window.__lift();if(l>window.__peakLift)window.__peakLift=l;if(performance.now()-t0<ms)requestAnimationFrame(loop)};requestAnimationFrame(loop)};
                                  el('content').dispatchEvent(new PointerEvent('pointerdown',{bubbles:true}));
                                  el('content').scrollTop=0;
                                })()
                                """);
                            await Task.Delay(120);
                            await view.ExecuteScriptAsync("""
                                (()=>{
                                  window.__trace=[];window.__traceStop=false;
                                  const base=el('scroll-thumb').getBoundingClientRect();
                                  window.__baseThumbH=base.height;window.__baseThumbW=base.width;
                                  const t0=performance.now();
                                  const loop=()=>{
                                    if(window.__traceStop)return;
                                    const r=el('scroll-thumb').getBoundingClientRect();
                                    window.__trace.push([Math.round(performance.now()-t0),Math.round(el('content').scrollTop),+window.__lift().toFixed(1),+(r.height/window.__baseThumbH).toFixed(3),+(r.width/window.__baseThumbW).toFixed(2),el('content').scrollTop>=el('content').scrollHeight-el('content').clientHeight-1]);
                                    requestAnimationFrame(loop);
                                  };
                                  requestAnimationFrame(loop);
                                  let n=0;const id=setInterval(()=>{wheel(100);if(++n>=40)clearInterval(id)},25);
                                  setTimeout(()=>window.__traceStop=true,2600);
                                })()
                                """);
                            await Task.Delay(2750);
                            var trace = await view.ExecuteScriptAsync("""
                                (()=>{
                                  const tr=window.__trace;
                                  let maxLift=0,maxStep=0,peak=0,minThumb=1,minThumbOffBottom=1,maxThumbW=1,offBottom=false;
                                  for(let i=0;i<tr.length;i++){
                                    if(tr[i][2]>maxLift)maxLift=tr[i][2];
                                    if(tr[i][3]<minThumb)minThumb=tr[i][3];
                                    if(tr[i][4]>maxThumbW)maxThumbW=tr[i][4];
                                    if(!tr[i][5]&&tr[i][3]<minThumbOffBottom)minThumbOffBottom=tr[i][3];
                                    if(tr[i][2]>0.5&&!tr[i][5])offBottom=true;
                                    if(i){const d=tr[i][2]-tr[i-1][2];if(d>maxStep)maxStep=d;if(tr[i][2]>tr[peak][2])peak=i;}
                                  }
                                  let secondRise=false;
                                  for(let i=peak+2;i<tr.length;i++)if(tr[i][2]>tr[i-1][2]+0.6)secondRise=true;
                                  return JSON.stringify({maxLift:+maxLift.toFixed(1),maxStep:+maxStep.toFixed(1),secondRise,offBottom,minThumb:+minThumb.toFixed(3),minThumbOffBottom:+minThumbOffBottom.toFixed(3),maxThumbW:+maxThumbW.toFixed(2),lastThumb:tr[tr.length-1][3],last:tr[tr.length-1],frames:tr.length});
                                })()
                                """);
                            Console.WriteLine("Roll trace: " + trace);
                            var tdoc = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Deserialize<string>(trace)!).RootElement;
                            Check(tdoc.GetProperty("maxLift").GetDouble() >= 50 && tdoc.GetProperty("maxLift").GetDouble() <= 100.5,
                                "fast arrival builds a spring give up to the overscroll ceiling");
                            Check(tdoc.GetProperty("maxStep").GetDouble() <= 40,
                                "bottom give builds continuously from the buffered overflow");
                            Check(!tdoc.GetProperty("secondRise").GetBoolean(),
                                "bottom give springs back in one single motion");
                            Check(!tdoc.GetProperty("offBottom").GetBoolean(),
                                "the give only ever shows while the list is truly at the bottom");
                            Check(tdoc.GetProperty("last")[2].GetDouble() <= 0.2 && tdoc.GetProperty("last")[1].GetInt32() > 0,
                                "bottom give settles back to rest");
                            Check(tdoc.GetProperty("minThumbOffBottom").GetDouble() >= 0.99,
                                "scroll thumb only deforms at the bottom stop, never while scrolling");
                            Check(tdoc.GetProperty("minThumb").GetDouble() <= 0.85 && tdoc.GetProperty("minThumb").GetDouble() >= 0.3,
                                "scroll thumb squashes against the bottom stop with the give");
                            Check(tdoc.GetProperty("maxThumbW").GetDouble() >= 1.05,
                                "squashed thumb widens to keep its volume");
                            Check(tdoc.GetProperty("lastThumb").GetDouble() >= 0.99,
                                "scroll thumb recovers after the bottom give is released");
                            await WaitFor("getComputedStyle(el('lyrics-stack')).transform==='none'");
                            // Resting at the bottom: one notch gives a light give.
                            await view.ExecuteScriptAsync("window.__watch(900);wheel(100)");
                            await Task.Delay(80);
                            await Capture("rebound", 120);
                            await Task.Delay(780);
                            var light = double.Parse(await view.ExecuteScriptAsync("window.__peakLift"), System.Globalization.CultureInfo.InvariantCulture);
                            await WaitFor("getComputedStyle(el('lyrics-stack')).transform==='none'");
                            Check(light >= 5 && light <= 45,
                                "one notch at the bottom gives a light damped give that springs back");
                            // A single notch near the bottom only pushes the smaller overflow.
                            await view.ExecuteScriptAsync("el('content').scrollTop=Math.max(0,el('content').scrollHeight-el('content').clientHeight-40)");
                            await Task.Delay(80);
                            await view.ExecuteScriptAsync("window.__watch(900);wheel(100)");
                            await Task.Delay(950);
                            var near = double.Parse(await view.ExecuteScriptAsync("window.__peakLift"), System.Globalization.CultureInfo.InvariantCulture);
                            await WaitFor("getComputedStyle(el('lyrics-stack')).transform==='none'");
                            Check(near >= 0.5 && near < light,
                                "overflow near the bottom only gives as much as actually passed the end");
                            // Another downward notch during the give continues from the
                            // current overscroll instead of snapping back first.
                            await view.ExecuteScriptAsync("el('content').scrollTop=el('content').scrollHeight");
                            await Task.Delay(80);
                            await view.ExecuteScriptAsync("window.__watch(900);wheel(100)");
                            await Task.Delay(110);
                            var midBefore = double.Parse(await view.ExecuteScriptAsync("window.__lift()"), System.Globalization.CultureInfo.InvariantCulture);
                            await view.ExecuteScriptAsync("window.__watch(700);wheel(120)");
                            await Task.Delay(70);
                            var midAfter = double.Parse(await view.ExecuteScriptAsync("window.__lift()"), System.Globalization.CultureInfo.InvariantCulture);
                            await Task.Delay(700);
                            Check(midBefore > 1 && midAfter >= midBefore * 0.8 && midAfter > 1,
                                "a notch during the bottom give adds to it instead of restarting from zero");
                            await WaitFor("getComputedStyle(el('lyrics-stack')).transform==='none'");
                            // Scrolling up pulls the give back with the spring and scrolls away.
                            await view.ExecuteScriptAsync("el('content').scrollTop=Math.max(0,el('content').scrollHeight-el('content').clientHeight-300)");
                            await Task.Delay(80);
                            await view.ExecuteScriptAsync("window.__watch(900);for(let i=0;i<10;i++)wheel(140)");
                            await Task.Delay(820);
                            var pushLift = double.Parse(await view.ExecuteScriptAsync("window.__peakLift"), System.Globalization.CultureInfo.InvariantCulture);
                            Console.WriteLine("Give lift px: " + await view.ExecuteScriptAsync("({fast:" + tdoc.GetProperty("maxLift").GetDouble() + ",light:" + light + ",near:" + near + ",midBefore:" + midBefore + ",midAfter:" + midAfter + ",push:" + pushLift + "})"));
                            await view.ExecuteScriptAsync("wheel(-200)");
                            await Task.Delay(800);
                            Check(pushLift > 1 && await view.ExecuteScriptAsync("(()=>{const m=/matrix\\(([^)]+)\\)/.exec(getComputedStyle(el('lyrics-stack')).transform);const l=m?-parseFloat(m[1].split(',')[5]):0;return l<=0.2&&el('content').scrollTop<el('content').scrollHeight-el('content').clientHeight-50})()") == "true",
                                "scrolling up releases the give and leaves the bottom");
                            // Leave the scroll resting at the bottom for the shared post-checks.
                            await view.ExecuteScriptAsync("el('content').dispatchEvent(new PointerEvent('pointerdown',{bubbles:true}));el('content').scrollTop=el('content').scrollHeight");
                            await WaitFor("getComputedStyle(el('lyrics-stack')).transform==='none'");
                        }
                        else
                        {
                            await Task.Delay(200);
                            Check(await view.ExecuteScriptAsync("getComputedStyle(el('lyrics-stack')).transform==='none'&&el('lyrics-stack').getAnimations().length===0&&!el('end-hint')")=="true","reduced motion stays still");
                        }
                        await WaitFor("getComputedStyle(el('lyrics-stack')).transform==='none' && bottomGap()<100 && bottomGap()>40 && el('tab-sync').hasAttribute('aria-current')");
                        Check(await view.ExecuteScriptAsync("wheel(-120,'LyricOffsetMs');el('LyricOffsetMs').value==='50'")=="true","slider retains wheel");
                        await view.ExecuteScriptAsync("wheel(120,'LyricOffsetMs');el('tab-display').click();el('tab-settings').click()");
                    }
                }
                var reducedBeforeReleases = await view.ExecuteScriptAsync("document.documentElement.classList.contains('reduce-motion')") == "true";
                if (reducedBeforeReleases) await view.ExecuteScriptAsync("document.documentElement.classList.remove('reduce-motion')");
                Check(await view.ExecuteScriptAsync("(()=>{el('changelog').click();return getComputedStyle(el('releases'),'::backdrop').backdropFilter==='blur(0px)'})()")=="true",
                    "blur backdrop starts clear before transitioning");
                await WaitFor("document.querySelectorAll('#releaseVersions button').length > 1");
                await WaitFor("getComputedStyle(el('releases'),'::backdrop').backdropFilter==='blur(7px)'");
                await Capture("releases");
                Check(await view.ExecuteScriptAsync("getComputedStyle(el('releases'),'::backdrop').backdropFilter.includes('blur')")=="true","blur behind modal");
                Check(await view.ExecuteScriptAsync("getComputedStyle(el('releases'),'::backdrop').transitionProperty.includes('backdrop-filter')")=="true","animated blur backdrop");
                Check(await view.ExecuteScriptAsync("getComputedStyle(el('releases')).animationName==='dialog-pop'")=="true","dialog entrance animation");
                Check(await view.ExecuteScriptAsync("!!document.querySelector('#releaseNotes li')") == "true", "web release list markup");
                await view.ExecuteScriptAsync("document.querySelector('#releaseVersions button:nth-child(2)').click()");
                Check(await view.ExecuteScriptAsync("document.querySelector('#releaseHeading strong').textContent === document.querySelector('#releaseVersions button:nth-child(2)').firstChild.textContent") == "true", "web historical release");
                form.ClientSize = new Size(495, 560);
                await Capture("narrow");
                Check(await view.ExecuteScriptAsync("(()=>{document.getElementById('releaseClose').click();const d=el('releases'),b=getComputedStyle(d,'::backdrop');return d.open&&d.classList.contains('dialog-closing')&&getComputedStyle(d).animationName==='dialog-out'&&b.transitionDuration.includes('0.19s')})()")=="true",
                    "closing dialog animates out with fading blur");
                await WaitFor("!document.getElementById('releases').open");
                if (reducedBeforeReleases) await view.ExecuteScriptAsync("document.documentElement.classList.add('reduce-motion')");
                await view.ExecuteScriptAsync("document.getElementById('checkUpdates').click()");
                await WaitFor("document.getElementById('toast').textContent === '当前已是最新版本' && !document.querySelector('dialog[open]')");
                await Capture("up-to-date");
                form.ClientSize = new Size(1170, 960);
                await view.ExecuteScriptAsync("document.getElementById('AutoCheckUpdates').click()");
                await WaitFor("document.getElementById('AutoCheckUpdates').getAttribute('aria-checked') === 'false'");
                Check(!session.Draft.AutoCheckUpdates && session.Baseline.AutoCheckUpdates, "auto check only in draft");
                await view.ExecuteScriptAsync("document.getElementById('revert').click()");
                await WaitFor("document.getElementById('AutoCheckUpdates').getAttribute('aria-checked') === 'true'");
                simulated = new PublishedRelease(new Version(1,0,3), "v1.0.3", "2026-12-29",
                    "## 更新示例\n\n- 自动检查版本更新。\n- 优化本地更新日志缓存。");
                await view.ExecuteScriptAsync("document.getElementById('checkUpdates').click()");
                await WaitFor("document.querySelector('#updateOffer[open] #updateTitle')?.textContent === '发现新版本 v1.0.3' && !document.getElementById('releases').open && !!document.querySelector('#updateNotes li')");
                await Capture("new-version");
                await view.ExecuteScriptAsync("document.dispatchEvent(new KeyboardEvent('keydown',{key:'Escape',cancelable:true}))");
                await WaitFor("!document.querySelector('dialog[open]') && !document.getElementById('app').inert");
                Check(form.Visible && !session.Dirty, "Escape leaves settings open and unmodified");
                await view.ExecuteScriptAsync("el('tab-settings').click();el('ShowLyrics').click();el('close').click()");
                await WaitFor("el('unsaved').open && document.activeElement===el('cancelClose')");
                await Capture("unsaved");
                await view.ExecuteScriptAsync("document.dispatchEvent(new KeyboardEvent('keydown',{key:'Escape',cancelable:true}))");
                await WaitFor("!el('unsaved').open");
                Check(session.Dirty && form.Visible, "escape keeps draft");
                form.RequestExit();
                await WaitFor("el('unsaved').open && el('saveClose').textContent==='保存并退出'");
                await view.ExecuteScriptAsync("el('cancelClose').click()");
                await WaitFor("!el('unsaved').open");
                Check(!form.ExitRequested && session.Dirty, "cancel tray exit");
                form.Close();
                await WaitFor("el('unsaved').open && el('saveClose').textContent==='保存并关闭'");
                await view.ExecuteScriptAsync("el('saveClose').click()");
                await WaitFor("el('closeProblem').textContent==='模拟保存失败' && el('unsaved').open");
                Check(session.Dirty && session.Baseline.ShowLyrics, "failed close keeps draft");
                failSave = false;
                // Closing the modal can end ShowDialog before the script completion callback.
                retryStarted = true;
                await view.ExecuteScriptAsync("el('saveClose').click()");
            }
            catch (Exception ex) { error = ex; }
            finally { if (error != null) { session.Revert(); form.Close(); } }
        };
        form.ShowDialog();
        if (error != null) throw error;
        Check(retryStarted && !session.Dirty && !session.Baseline.ShowLyrics, "retry saves draft and closes");
    }

    private static void CheckTrayDiscard()
    {
        Check(AppPaths.IsIsolated, "isolated tray exit test");
        using var app = new TrayApp(demoMode: true);
        var exit = typeof(TrayApp).GetMethod("ExitApplication", Hidden)!;
        typeof(TrayApp).GetMethod("ShowSettings", Hidden)!.Invoke(app, null);
        var form = (WebSettingsForm)typeof(TrayApp).GetField("_webSettingsForm", Hidden)!.GetValue(app)!;
        form.Opacity = 0;
        var session = (SettingsEditSession)typeof(TrayApp).GetField("_editSession", Hidden)!.GetValue(app)!;
        using var timer = new System.Windows.Forms.Timer { Interval = 100 };
        var deadline = Environment.TickCount64 + 15000;
        var step = 0;
        Exception? failure = null;
        timer.Tick += async (_, _) =>
        {
            timer.Stop();
            try
            {
                if (Environment.TickCount64 > deadline) throw new TimeoutException("Tray exit at step " + step);
                var web = form.Controls.OfType<Microsoft.Web.WebView2.WinForms.WebView2>().SingleOrDefault();
                if (web == null) { timer.Start(); return; }
                if (step == 0 && web.CoreWebView2 != null &&
                    await web.ExecuteScriptAsync("document.getElementById('app')?.inert===false") == "true")
                {
                    await web.ExecuteScriptAsync("document.getElementById('ShowLyrics').click()");
                    step++;
                }
                else if (step == 1 && session.Dirty)
                {
                    exit.Invoke(app, null);
                    step++;
                }
                else if (step == 2 && await web.ExecuteScriptAsync("document.getElementById('unsaved').open") == "true")
                {
                    step++;
                    await web.ExecuteScriptAsync("setTimeout(()=>document.getElementById('discardClose').click(),0)");
                }
                timer.Start();
            }
            catch (Exception ex)
            {
                failure = ex;
                session.Revert();
                app.ExitThread();
            }
        };
        timer.Start();
        Application.Run(app);
        if (failure != null) throw failure;
        Check(step == 3 && !session.Dirty && form.IsDisposed && session.Draft.ShowLyrics, "discard restores settings and exits tray");
    }

    private static void CheckPlaybackDisplay()
    {
        Check(AppPaths.IsIsolated, "isolated playback test");
        var track = new PlaybackSnapshot { HasSession = true, Title = "minamo", Artist = "Test" };
        var absent = new PlaybackSnapshot { WaitingForPlayer = true };
        new TaskbarLyricsLite.Lyrics.LyricsCache().Put("minamo|test", new()
        {
            Lines = [new() { Time = 5, Text = "♪ Test & 123" }]
        });
        using var app = new TrayApp(demoMode: false);
        string Primary() => (string)typeof(TrayApp).GetField("_shownPrimary", Hidden)!.GetValue(app)!;
        try
        {
            app.ApplyPlayback(absent, 100);
            Check(Primary() == "等待网易云音乐启动", "player absent");
            app.ApplyPlayback(new(), 300);
            Check(Primary() == "", "running player with no session");
            app.ApplyPlayback(track, 500);
            Check(Primary() == "「minamo」", "paused title card");
            app.ApplyPlayback(new(), 700);
            Check(Primary() == "「minamo」", "short SMTC dropout");
            app.ApplyPlayback(new() { HasSession = true, Title = track.Title, Artist = track.Artist, PositionMs = 6000 }, 900);
            Check(Primary() == "♪ Test & 123", "lyric punctuation unchanged");
            app.ApplyPlayback(absent, 1100);
            Check(Primary() == "等待网易云音乐启动", "player exits");
            app.ApplyPlayback(track, 1300);
            Check(Primary() == "「minamo」", "same song after restart");
        }
        finally { typeof(TrayApp).GetMethod("ExitApplication", Hidden)!.Invoke(app, null); }
    }

    private static void CheckLiveReleases()
    {
        using var dialog = new ReleaseDialog();
        var versions = (ComboBox)typeof(ReleaseDialog).GetField("_versions", Hidden)!.GetValue(dialog)!;
        var notes = (RichTextBox)typeof(ReleaseDialog).GetField("_notes", Hidden)!.GetValue(dialog)!;
        var status = (Label)typeof(ReleaseDialog).GetField("_status", Hidden)!.GetValue(dialog)!;
        using var timer = new System.Windows.Forms.Timer { Interval = 100 };
        var deadline = Environment.TickCount64 + 15000;
        timer.Tick += (_, _) =>
        {
            if (versions.Items.Count > 0 || Environment.TickCount64 >= deadline) dialog.Close();
        };
        timer.Start();
        dialog.ShowDialog();
        timer.Stop();
        Console.WriteLine($"GitHub: {versions.Items.Count} releases, {versions.Text}, {status.Text}");
        Check(versions.Items.Count > 0 && notes.Text.Length > 0, "live GitHub releases dialog");
        if (versions.Items.Count > 1)
        {
            string before = notes.Text;
            versions.SelectedIndex = 1;
            Check(notes.Text.Length > 0 && notes.Text != before && !notes.Text.Contains("## "),
                "select historical release");
        }
    }

    private static void CheckTaskbarSurface()
    {
        // 独立测试窗口放在可见桌面之外。父窗口和绘制线程都必须能处理消息。
        var bar = CreateWindowEx(0x08000080, "STATIC", "slot-test", 0x80000000, -24000,-24000,1200,60,0,0,0,0);
        Check(bar != 0, "offscreen test taskbar");
        try
        {
            ShowWindow(bar, 4);
            GetWindowRect(bar, out var host);
            var gap = new Rectangle(host.Rectangle.X + 250, host.Rectangle.Y, 700, 60);
            using var surface = new TaskbarSurface();
            using var dib = new LayeredBitmap();
            Check(dib.Ensure(gap.Width, gap.Height), "test surface DIB");
            void Wait(Func<bool> condition, string message)
            {
                long deadline = Environment.TickCount64 + 3000;
                do
                {
                    Application.DoEvents();
                    if (condition()) { Check(true,message); return; }
                    Thread.Sleep(5);
                } while (Environment.TickCount64 < deadline);
                throw new InvalidOperationException(message);
            }
            IntPtr Child() => Native.FindWindowEx(bar, 0, "STATIC", null);
            surface.Submit(bar, gap, 0);
            Wait(() => Child()!=0 && !IsWindowVisible(Child()), "surface is ready before Start opens");
            var child = Child();
            Check(Native.GetWindowThreadProcessId(child,out _) != Native.GetWindowThreadProcessId(bar,out _),
                "child has a dedicated message pump");
            Check((GetWindowLongPtr(child,-20).ToInt64() & 0x08080020) == 0x08080020 &&
                  (GetWindowLongPtr(child,-16).ToInt64() & 0x48000000) == 0x48000000,
                "layered, disabled, click-through and non-activating child");
            for (int i = 0; i < 5; i++)
            {
                var target = gap with { X = gap.X + i };
                surface.Submit(bar, target, dib.Bits);
                Wait(() => IsWindowVisible(child) && GetWindowRect(child,out var r) &&
                    r.Rectangle==target && host.Rectangle.Contains(r.Rectangle), "lyrics stay inside taskbar during Start and tray drag");
                surface.Submit(bar, target, 0);
                Wait(() => !IsWindowVisible(child) && Child()==child, "normal desktop reuses hidden surface");
            }
            surface.Submit(bar, gap, dib.Bits);
            Wait(() => IsWindowVisible(child), "restore after panel switch");
            surface.Submit(bar, gap with { Y = gap.Y - 1 }, dib.Bits);
            Wait(() => !IsWindowVisible(child), "reject even one pixel outside the taskbar");
            surface.Submit(0, default, 0);
            Wait(() => Child()==0, "release child if layout is lost");
        }
        finally { DestroyWindow(bar); }
    }

    private static void CheckNative()
    {
        // Read real taskbar geometry only, never manipulate settings, windows, or media on the user's desktop.
        var real = Task.Run(TaskbarLayout.Detect).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        Check(real.TaskbarHwnd != IntPtr.Zero && real.TaskbarRect.Width > 0, "actual primary taskbar exists");
        var detect = typeof(TaskbarLayout).GetMethod("Detect", BindingFlags.Static | BindingFlags.NonPublic)!;
        TaskbarLayoutInfo Fixed() => (TaskbarLayoutInfo)detect.Invoke(null, new object?[]{null,true,false})!;
        var fixedLayout = Fixed();
        Check(fixedLayout.GapRect == fixedLayout.TaskbarRect, "actual fixed center uses physical taskbar bounds");
        foreach (int context in new[] { -1, -2, -4 })
        {
            var requested = new IntPtr(context);
            var prev = SetThreadDpiAwarenessContext(requested);
            Check(prev != IntPtr.Zero, "requested test DPI context");
            try
            {
                var result = Fixed();
                Check(result.TaskbarRect == fixedLayout.TaskbarRect && result.MonitorRect == fixedLayout.MonitorRect &&
                    result.Scale == fixedLayout.Scale, $"actual geometry independent of caller DPI awareness {context}");
                Check(AreDpiAwarenessContextsEqual(GetThreadDpiAwarenessContext(), requested), "caller DPI context restored");
            }
            finally { SetThreadDpiAwarenessContext(prev); }
        }
        Console.WriteLine($"Actual taskbar: {real.TaskbarRect}, monitor: {real.MonitorRect}, scale: {real.Scale}, safe: {real.GapRect}, fixed: {fixedLayout.GapRect}.");
        var desk = CreateDesktop("TaskbarLyricsDpiCenterChecks" + Environment.ProcessId, 0, 0, 0, 0x00C7, 0);
        Check(desk != 0, "private desktop created; never switched");
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                Check(SetThreadDesktop(desk), "isolated desktop thread");
                using (var settings = new Form { ShowInTaskbar = false })
                {
                    TrayApp.PresentSettings(settings);
                    Check(Native.IsWindowVisible(settings.Handle), "settings shown on first open");
                    Native.ShowWindow(settings.Handle, Native.SW_HIDE);
                    Check(!Native.IsWindowVisible(settings.Handle), "simulate hidden startup");
                    TrayApp.PresentSettings(settings);
                    Check(Native.IsWindowVisible(settings.Handle), "restore hidden settings HWND");
                    settings.WindowState = FormWindowState.Minimized;
                    TrayApp.PresentSettings(settings);
                    Check(!Native.IsIconic(settings.Handle), "restore minimized settings");
                }
                if (Environment.GetCommandLineArgs().Contains("--live-releases")) CheckLiveReleases();
                IntPtr Fake() => CreateWindowEx(8, "STATIC", "layout-test owner", 0x80000000,0,0,1,1,0,0,0,0);
                var a = Fake(); var b = Fake();
                Check(a != 0 && b != 0, "isolated fake taskbar owners");
                try
                {
                    using var overlay = new OverlayWindow(new AppSettings { FontFamily = "Arial", Animate = false });
                    var set = typeof(OverlayWindow).GetMethod("SetLayout", Hidden)!;
                    var handle = typeof(OverlayWindow).GetField("_hwnd", Hidden)!;
                    var style = typeof(OverlayWindow).GetField("_style", Hidden)!;
                    var hwnd = (IntPtr)handle.GetValue(overlay)!;
                    Check(hwnd != 0, "real layered window");
                    int notifications = 0;
                    typeof(OverlayWindow).GetEvent("LayoutEnvironmentChanged", Hidden)!.GetAddMethod(true)!
                        .Invoke(overlay, new object[]{new Action(() => notifications++)});
                    Rectangle Bounds() { GetWindowRect(hwnd, out var r); return r.Rectangle; }
                    void Apply(Rectangle row, Rectangle? gap, double scale, IntPtr owner)
                    {
                        set.Invoke(overlay, new object[]{new TaskbarLayoutInfo { TaskbarHwnd = owner, TaskbarRect = row, GapRect = gap, Scale = scale }});
                    }
                    overlay.SetContent("HHHHH", "OOOO", false);
                    foreach (int dpi in new[] {96,120,144,168,192})
                    {
                        var scale=dpi/96d;
                        var row = new Rectangle(dpi % 2 == 0 ? -(int)(1920*scale) : 0, (int)(1000*scale), (int)(1920*scale), (int)(48*scale));
                        var gap = Rectangle.FromLTRB(row.Left+row.Width/4,row.Top,row.Right-row.Width/4,row.Bottom);
                        Apply(row, gap, scale, a);
                        Check(Bounds()==gap && IsWindowVisible(hwnd), "native popup follows new physical bounds");
                        Check(Math.Abs(((OverlayStyle)style.GetValue(overlay)!).PrimaryFont.Size - 10.5*96/72*scale)<.01,
                            "native popup rebuilds font when DPI changes");
                        Apply(row, row, scale, a);
                        Check(Bounds()==row, "fixed alignment expands to physical taskbar bounds");
                        Apply(row, null, scale, a);
                        Check(!IsWindowVisible(hwnd), "no safe gap hides native popup");
                        Apply(row, gap, scale, a);
                        Check(IsWindowVisible(hwnd) && Bounds()==gap, "same popup restored when safe gap returns");
                        ShowWindow(hwnd, 0);
                        Check(overlay.IsVisible && !IsWindowVisible(hwnd), "external hide leaves logical flag stale");
                        overlay.EnsureAboveTaskbar();
                        Check(IsWindowVisible(hwnd), "native popup restored after external visibility loss");
                        // Simulate a mistaken native reposition while layout/model still cached the previous rectangle.
                        SetWindowPos(hwnd,0,gap.X+11,gap.Y+1,gap.Width-2,gap.Height,0x0014);
                        Check(Bounds()!=gap, "isolated drift fixture moved");
                        Apply(row,gap,scale,a);
                        Check(Bounds()==gap, "same measurement repairs drifted native position");
                        Apply(row,gap,scale,b);
                        overlay.EnsureAboveTaskbar();
                        Check(GetWindow(hwnd,4)==0, "changing the taskbar never attaches its input queue via ownership");
                        SendMessage(hwnd,0x007E,0,0);
                        SendMessage(hwnd,0x02E0,new IntPtr(dpi|(dpi<<16)),0);
                        SendMessage(hwnd,0x001A,0,0);
                    }
                    Check(notifications>=15, "native DPI/display/settings messages reach layout invalidation");

                    // Real native foreground-like windows and Z-order changes, all on the unshown private desktop.
                    // Passing the active HWND explicitly avoids switching the user's input desktop.
                    var monitor = real.MonitorRect;
                    var testGap = Rectangle.FromLTRB(real.TaskbarRect.Left+400,real.TaskbarRect.Top,
                        real.TaskbarRect.Right-400,real.TaskbarRect.Bottom);
                    Apply(real.TaskbarRect,testGap,real.Scale,a);
                    var guard = typeof(OverlayWindow).GetMethod("EnsureAboveTaskbar", Hidden)!;
                    var fullscreen = typeof(TaskbarLayout).GetMethod("IsFullscreenWindow", BindingFlags.Static|BindingFlags.NonPublic)!;
                    bool IsFull(IntPtr w) => (bool)fullscreen.Invoke(null, new object[]{w,a})!;
                    void Guard(IntPtr active) => guard.Invoke(overlay, new object[]{active});
                    bool Above(IntPtr win)
                    {
                        for(var next=GetWindow(hwnd,3);next!=0;next=GetWindow(next,3))
                            if(next==win) return false;
                        return true;
                    }
                    IntPtr Window(uint style, Rectangle r, IntPtr owner=default) =>
                        CreateWindowEx(8,"STATIC","layout-check window",style,r.X,r.Y,r.Width,r.Height,owner,0,0,0);
                    var desktop = Native.GetDesktopWindow();
                    var foreground = a;
                    using var signals = new TaskbarLayoutSignals(
                        () => throw new InvalidOperationException("reordering must not schedule UIA"),
                        () => overlay.OnDesktopReordered(foreground));
                    for (var k = 0; k < 8; k++)
                    {
                        // Foreground notification arrives before Explorer actually promotes its taskbar.
                        Guard(a);
                        SetWindowPos(a,new IntPtr(-1),testGap.X,testGap.Y,testGap.Width,testGap.Height,0x40);
                        SetActiveWindow(a);
                        // The fake bar may already be active and topmost. Explicitly reorder it within that band.
                        SetWindowPos(a,new IntPtr(-1),0,0,0,0,0x13);
                        Check(!Above(a),$"late taskbar promotion covers the independent overlay (iteration {k})");
                        signals.OnReorder(a,Native.OBJID_CLIENT);
                        signals.OnReorder(desktop,0);
                        Check(!Above(a),"ignore non-desktop and unrelated accessibility events");
                        signals.OnReorder(desktop,Native.OBJID_CLIENT);
                        Check(Above(a) && GetWindow(hwnd,4)==0 && IsWindowVisible(hwnd) && Bounds()==testGap,
                            "desktop reorder restores lyrics without a timer, activation or owner");
                    }
                    ShowWindow(a,0);
                    var normal = Window(0x10CF0000,monitor);
                    var full = Window(0x90000000,monitor);
                    var small = Window(0x90000000,new Rectangle(monitor.X+50,monitor.Y+50,400,250));
                    var shellPopup = Window(0x90000000,testGap,a);
                    Check(normal!=0 && full!=0 && small!=0 && shellPopup!=0,"four isolated activation/fullscreen fixtures");
                    try
                    {
                        Check(GetWindowRect(normal,out var oldRect) && oldRect.Rectangle.Contains(monitor),
                            "old geometry-only test would label screen-sized normal window fullscreen");
                        Check(!IsFull(normal),"screen-sized framed normal window is not fullscreen");
                        ShowWindow(normal,3); // ordinary maximization
                        Check(!IsFull(normal),"maximized ordinary window is not fullscreen");
                        Check(IsFull(full),"genuine borderless monitor-covering window is fullscreen");
                        Check(!IsFull(small),"small popup is not fullscreen");
                        overlay.SetSuppressed(IsFull(full));
                        Guard(full);
                        signals.OnReorder(desktop,Native.OBJID_CLIENT);
                        Check(!IsWindowVisible(hwnd),"genuine fullscreen suppression stays hidden");
                        overlay.SetSuppressed(IsFull(normal));
                        Guard(normal);
                        Check(IsWindowVisible(hwnd) && Bounds()==testGap,"normal window activation restores lyrics");
                        ShowWindow(full,0); ShowWindow(small,0); ShowWindow(shellPopup,0);
                        for(var k=0;k<8;k++)
                        {
                            SetWindowPos(normal,new IntPtr(-1),monitor.X,monitor.Y,monitor.Width,monitor.Height,0x40);
                            SetActiveWindow(normal);
                            Check(!Above(normal),"fixture foreground moved above overlay");
                            Guard(normal);
                            Check(Above(normal) && IsWindowVisible(hwnd),"foreground activation restores overlay Z-order without suppression");
                            // Demotion/hide can occur without any new lyric content at all.
                            SetWindowPos(hwnd,new IntPtr(-2),0,0,0,0,0x13);
                            Guard(normal);
                            Check((GetWindowLongPtr(hwnd,-20).ToInt64() & 8)!=0 && Above(normal),
                                "guard restores topmost band after native demotion");
                            ShowWindow(hwnd,0);
                            Guard(normal);
                            Check(IsWindowVisible(hwnd),"guard restores externally hidden window across repeated activation");
                        }
                        foreground = shellPopup;
                        SetWindowPos(a,new IntPtr(-1),testGap.X,testGap.Y,testGap.Width,testGap.Height,0x40);
                        SetWindowPos(shellPopup,new IntPtr(-1),testGap.X,testGap.Y,testGap.Width,testGap.Height,0x50);
                        Check(!Above(shellPopup),"shell-owned popup can be above overlay");
                        signals.OnReorder(desktop,Native.OBJID_CLIENT);
                        Check(!Above(shellPopup),"reorder does not raise through a shell popup");
                        Guard(shellPopup);
                        Check(!Above(shellPopup),"guard does not raise lyrics through shell-owned popup");
                        SetWindowPos(shellPopup,new IntPtr(-1),testGap.X,testGap.Y-140,120,120,0x50);
                        signals.OnReorder(desktop,Native.OBJID_CLIENT);
                        Check(Above(a) && IsWindowVisible(hwnd) && Bounds()==testGap,
                            "adjacent overflow does not prevent restoring the overlay over the taskbar");
                    }
                    finally { DestroyWindow(normal); DestroyWindow(full); DestroyWindow(small); DestroyWindow(shellPopup); }
                }
                finally { DestroyWindow(a); DestroyWindow(b); }
            }
            catch(Exception ex) { error=ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start(); thread.Join();
        CloseDesktop(desk);
        if (error != null) throw error;
    }
}
