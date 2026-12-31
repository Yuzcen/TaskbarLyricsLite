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
        if (args is ["--live-smtc", var profile])
        {
            AppPaths.ConfigureIsolation(profile);
            CheckLiveMediaAsync().GetAwaiter().GetResult();
            return 0;
        }
        CheckProbeAsync().GetAwaiter().GetResult();
        CheckCoversAsync().GetAwaiter().GetResult();
        CheckPlayback();
        CheckReleaseCacheAsync().GetAwaiter().GetResult();
        CheckReleases();
        CheckSettings();
        CheckRenderer();
        if (args.Contains("--isolated-desktop")) { CheckTaskbarSurface(); CheckNative(); }
        Console.WriteLine($"PASS: {_checks} Windows settings, renderer{(args.Contains("--isolated-desktop") ? ", taskbar and native popup" : "")} checks.");
        return 0;
    }

    private static async Task CheckLiveMediaAsync()
    {
        var watcher = new SmtcWatcher();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var snap = await watcher.PollAsync(false).WaitAsync(timeout.Token);
        Console.WriteLine($"SMTC session={snap.HasSession} waiting={snap.WaitingForPlayer} playing={snap.Playing} " +
            $"hasTitle={snap.Title.Length > 0} hasDuration={snap.DurationMs > 0} source={snap.ProgressSource}");
        if (!snap.HasSession) return;
        Bitmap? result = null;
        using var cover = new TrackCover(watcher.ReadCoverAsync, img => result = img);
        await cover.UpdateAsync(snap.TrackKey, 0);
        Console.WriteLine($"SMTC cover={result?.Size.ToString() ?? "none"}");
        result?.Dispose();
    }

    private static async Task CheckCoversAsync()
    {
        using var tile = new Bitmap(80, 45);
        using (var g = Graphics.FromImage(tile)) g.Clear(Color.MediumPurple);
        using var stream = new MemoryStream();
        tile.Save(stream, ImageFormat.Png);
        var image = stream.ToArray();
        var oldRead = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        int reads = 0;
        Bitmap? shown = null;
        using var cover = new TrackCover((id, ct) =>
        {
            reads++;
            return id == "old" ? oldRead.Task : Task.FromResult<byte[]?>(id == "new" ? image : null);
        }, next => { shown?.Dispose(); shown = next; });
        await cover.UpdateAsync(null, 0);
        Check(reads == 0 && shown == null, "hidden or waiting lyrics do not request artwork");
        var old = cover.UpdateAsync("old", 1);
        await cover.UpdateAsync("new", 2);
        Check(shown is { Width: 96, Height: 96 }, "current album image decoded and cropped");
        var current = shown;
        oldRead.SetResult(image);
        await old;
        await cover.UpdateAsync("new", 3);
        Check(ReferenceEquals(shown, current) && reads == 2, "late response ignored and no per-poll reload");
        await cover.UpdateAsync("missing", 4);
        Check(shown == null, "missing artwork clears old image immediately");
        for (var i = 1; i <= 20; i++) await cover.UpdateAsync("missing", i * 10000);
        Check(reads == 6, "limited retries for a delayed or missing thumbnail");
        await cover.UpdateAsync("new", 300000);
        await cover.UpdateAsync(null, 300001);
        Check(shown == null, "waiting for player clears artwork");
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
        var projectLicense = OpenSourceLicenses.Read(thirdParty: false);
        Check(projectLicense.Contains("GNU GENERAL PUBLIC LICENSE", StringComparison.Ordinal) &&
            projectLicense.Contains("Version 3, 29 June 2007", StringComparison.Ordinal) &&
            projectLicense.Contains("GPL-3.0-only", StringComparison.Ordinal), "project GPLv3 text is embedded");
        Check(projectLicense.Contains("v1.0.3 及以前版本的 MIT 声明", StringComparison.Ordinal) &&
            projectLicense.Contains("MIT License", StringComparison.Ordinal), "historical MIT license notice is preserved");
        var thirdParty = OpenSourceLicenses.Read(thirdParty: true);
        Check(thirdParty.Contains("Microsoft.Web.WebView2", StringComparison.Ordinal) &&
            thirdParty.Contains("Microsoft.Windows.SDK.NET.Ref", StringComparison.Ordinal) &&
            thirdParty.Contains("GPL-3.0-only", StringComparison.Ordinal), "third-party notices retain both SDKs and identify the current project license");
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
        Check(!toggle.Checked && align.Enabled && align.SelectedIndex == 1, "first manual alignment defaults to center");
        toggle.Checked = true;
        Check(changed is { AutoAvoid: true, Alignment: TextAlignment.Right } &&
            align.Enabled && align.SelectedIndex == 2, "enabling avoidance restores previous selection");
        align.SelectedIndex = 0;
        Check(changed is { AutoAvoid: true, Alignment: TextAlignment.Left }, "manual alignment selection propagated");
        toggle.Checked = false;
        Check(changed is { AutoAvoid: false, Alignment: TextAlignment.Left, EffectiveAlignment: TextAlignment.Center } &&
            align.Enabled && align.SelectedIndex == 1, "disabling avoidance defaults to center without losing previous selection");
        align.SelectedIndex = 2;
        Check(changed is { Alignment: TextAlignment.Left, ManualAlignment: TextAlignment.Right, EffectiveCover: true },
            "manual alignment and cover independent of automatic alignment");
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
        CheckLyricLayout();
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

    private static void CheckLyricLayout()
    {
        using var tile = new Bitmap(96, 96);
        using (var graphics = Graphics.FromImage(tile)) graphics.Clear(Color.Red);
        var longLine = string.Concat(Enumerable.Repeat("Long line · 测试 e\u0301 🎧 ", 5));
        foreach (var scale in new[] { 1f, 1.25f, 1.5f, 1.75f, 2f })
        foreach (var alignment in Enum.GetValues<TextAlignment>())
        {
            var cfg = new AppSettings { Alignment = alignment, FontFamily = "Arial", SecondaryFontFamily = "Segoe UI",
                LineSpacing = 2, LetterSpacing = 1, HorizontalOffset = 8, VerticalOffset = 2 };
            using var style = OverlayStyle.Create(cfg, scale);
            Check(style.PrimaryFont.Name == "Arial" && style.SecondaryFont.Name == "Segoe UI", "independent font families rendered");
            using var bitmap = new Bitmap((int)(220 * scale), (int)(48 * scale), PixelFormat.Format32bppPArgb);
            using var g = Graphics.FromImage(bitmap);
            var bar = new RectangleF(0, 0, bitmap.Width, bitmap.Height);
            var layout = OverlayRenderer.Measure(g, bar.Width, bar.Height, style, longLine, "Test", true);
            var noCover = OverlayRenderer.Measure(g, bar.Width, bar.Height, style, longLine, "Test", false);
            Check(layout.Overflow && noCover.Overflow && noCover.Cover.IsEmpty && bar.Contains(layout.Text),
                "long lyrics scroll inside the available area");
            Check(Math.Abs(layout.SecondTop - style.PrimaryFont.GetHeight(96f) - 2 * scale) < .01f, "scaled line spacing");
            Check(layout.Primary.Width > OverlayRenderer.MeasureWidth(g, longLine, style.PrimaryFont), "tracked glyphs include spacing");
            if (alignment == TextAlignment.Center)
                Check(layout.Cover.IsEmpty && layout.Text == noCover.Text, "center reserves no artwork width");
            else
                Check(bar.Contains(layout.Cover) && !layout.Cover.IntersectsWith(layout.Text) &&
                    Math.Abs(noCover.Text.Width - layout.Text.Width - 44 * scale) < .1f &&
                    (alignment == TextAlignment.Left ? layout.Cover.Right < layout.Text.Left : layout.Cover.Left > layout.Text.Right),
                    "artwork and gutter on the outer edge, image width released when absent");
            var frame = new OverlayFrame { CurPrimary = longLine, CurSecondary = "Test", CurOpacity = 1, Cover = tile };
            OverlayRenderer.Draw(g, bar.Width, bar.Height, style, frame);
            using (var before = (Bitmap)bitmap.Clone())
            {
                frame.CurAgeSec = 3;
                g.Clear(Color.Transparent);
                OverlayRenderer.Draw(g, bar.Width, bar.Height, style, frame);
                int changed = 0, red = 0;
                for (var y = 0; y < bitmap.Height; y++)
                for (var x = 0; x < bitmap.Width; x++)
                {
                    var pixel = bitmap.GetPixel(x, y);
                    if (pixel.R > 230 && pixel.G < 10) red++;
                    if (pixel != before.GetPixel(x, y)) changed++;
                }
                Check(changed > 25 && (cfg.EffectiveCover ? red > 100 : red == 0), "actual scrolling and artwork pixels");
            }
            var shifted = OverlayRenderer.Measure(g, bar.Width, bar.Height, style, "Test", "A", true);
            var reset = cfg.Clone();
            reset.HorizontalOffset = reset.VerticalOffset = 0;
            using var unshifted = OverlayStyle.Create(reset, scale);
            var origin = OverlayRenderer.Measure(g, bar.Width, bar.Height, unshifted, "Test", "A", true);
            bool Translated(RectangleF from, RectangleF to) =>
                Math.Abs(to.X - from.X - 8 * scale) < .01f && Math.Abs(to.Y - from.Y - 2 * scale) < .01f;
            Check(Translated(origin.Text, shifted.Text) && (!cfg.EffectiveCover || Translated(origin.Cover, shifted.Cover)),
                "offset applied to text and cover once at each DPI");
            cfg.PrimarySize = 30;
            cfg.SecondarySize = 26;
            cfg.HorizontalOffset = alignment == TextAlignment.Left ? 600 : -600;
            cfg.VerticalOffset = -24;
            using var large = OverlayStyle.Create(cfg, scale);
            var tight = OverlayRenderer.Measure(g, 85 * scale, 24 * scale, large, "A", "B", true);
            Check(tight.Cover.IsEmpty && tight.Fit < 1 && tight.Text.Left >= 0 && tight.Text.Top >= 0 &&
                tight.Text.Right <= 85 * scale + .01 && tight.Text.Bottom <= 24 * scale + .01, "narrow bar keeps oversized type inside");
            var single = OverlayRenderer.Measure(g, bar.Width, bar.Height, style, "A", "", false);
            Check(Math.Abs(single.Text.Height - style.PrimaryFont.GetHeight(96f)) < .01f, "single line ignores secondary font and gap");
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
        var longNotes = string.Concat(Enumerable.Range(1, 35).Select(i => $"\n\n- 第 {i} 条发布说明，用于测试长内容滚动。"));
        var history = new ReleaseCache.Snapshot([
            new(new Version(1, 0, 2), "v1.0.2", "2026-12-26", "## 本次更新\n\n- 调整任务栏歌词居中位置。\n- 改进 **设置** 预览。" + longNotes),
            new(new Version(1, 0, 1), "v1.0.1", "2026-12-25", "## 修复\n\n- 修复歌词换行。")
        ], DateTimeOffset.UtcNow);
        File.WriteAllText(Path.Combine(AppPaths.CacheDir, "releases-v1.json"), JsonSerializer.Serialize(history));
        var failSave = true;
        var session = new SettingsEditSession(new AppSettings(), _ => { }, _ => failSave ? "模拟保存失败" : null);
        PublishedRelease? simulated = null;
        using var form = new WebSettingsForm(session, () => null, _ => Task.FromResult(simulated));
        using var context = new ApplicationContext();
        Exception? error = null;
        var retryStarted = false;
        form.FormClosed += (_, _) => context.ExitThread();
        form.RuntimeFailed += () =>
        {
            error = new InvalidOperationException("WebView2 settings did not reach the first frame");
            context.ExitThread();
        };
        form.Shown += async (_, _) =>
        {
            try
            {
                form.Opacity = 0;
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
                    window.hoverWheel=(control,enter=true)=>control.dispatchEvent(new PointerEvent(enter?'pointerenter':'pointerleave',{pointerType:'mouse'}));
                    window.bottomGap=()=>el('content').getBoundingClientRect().bottom-el('panel-sync').getBoundingClientRect().bottom;
                    for(let i=0;i<40;i++)wheel(140);
                    """);
                await WaitFor("el('tab-sync').hasAttribute('aria-current') && el('content').scrollTop>=el('content').scrollHeight-el('content').clientHeight-2");
                await view.ExecuteScriptAsync("el('tab-display').click()");
                await WaitFor("el('tab-display').hasAttribute('aria-current') && el('content').scrollTop===0");
                await Capture("centered-layout");
                Check(await view.ExecuteScriptAsync("""
                    el('ShowCover').disabled && el('ShowCover').getAttribute('aria-checked')==='false' &&
                    document.querySelector('#slot0 .sample-cover').hidden
                    """) == "true", "centered preview cannot show artwork");
                await view.ExecuteScriptAsync("""
                    window.alignSide=side=>document.querySelector('[data-align='+side+']').click();
                    window.setLayoutValue=(id,value)=>{el(id).value=value;el(id).dispatchEvent(new Event('input',{bubbles:true}))};
                    alignSide('Right');el('AutoAvoid').click()
                    """);
                await WaitFor("document.querySelector('[data-align=Center]').getAttribute('aria-pressed')==='true' && el('ShowCover').disabled");
                await view.ExecuteScriptAsync("""
                    alignSide('Left');setLayoutValue('HorizontalOffset',23);setLayoutValue('VerticalOffset',-2);
                    setLayoutValue('FontFamily','Arial');setLayoutValue('SecondaryFontFamily','Segoe UI');
                    setLayoutValue('LineSpacing',-1.5);setLayoutValue('LetterSpacing',1.5);
                    """);
                await WaitFor("""
                    !el('ShowCover').disabled && !document.querySelector('#slot0 .sample-cover').hidden &&
                    getComputedStyle(el('font-sample-primary')).fontFamily.includes('Arial') &&
                    getComputedStyle(el('font-sample-secondary')).fontFamily.includes('Segoe UI') &&
                    getComputedStyle(el('font-sample-secondary')).marginTop==='-1.5px' &&
                    getComputedStyle(document.querySelector('#slot0 .line')).letterSpacing==='1.5px'
                    """);
                await Capture("manual-left-cover");
                Check(session.Draft is { FontFamily: "Arial", SecondaryFontFamily: "Segoe UI", LineSpacing: -1.5f,
                    LetterSpacing: 1.5f, HorizontalOffset: 23, VerticalOffset: -2, LyricOffsetMs: 0, EffectiveCover: true,
                    ManualAlignment: TextAlignment.Left, Alignment: TextAlignment.Right, AutoAvoid: false },
                    "settings bridge previews manual position and typography");
                await view.ExecuteScriptAsync("el('reset-position').click();el('AutoAvoid').click();el('tab-type').click()");
                await WaitFor("""
                    el('tab-type').hasAttribute('aria-current') && el('reset-position').disabled &&
                    el('HorizontalOffset').value==='0' && el('VerticalOffset').value==='0' &&
                    document.querySelector('[data-align=Right]').getAttribute('aria-pressed')==='true'
                    """);
                await Capture("independent-fonts");
                await view.ExecuteScriptAsync("el('ShowCover').click();alignSide('Center');alignSide('Right')");
                await WaitFor("!el('ShowCover').disabled && document.querySelector('#slot0 .sample-cover').hidden");
                await view.ExecuteScriptAsync("el('revert').click()");
                await WaitFor("!el('app').classList.contains('dirty') && el('ShowCover').disabled && el('LetterSpacing').value==='0'");
                Check(!session.Dirty && !session.Draft.EffectiveCover && session.Draft.ShowCover,
                    "revert restores centered layout and stored cover preference");
                await view.ExecuteScriptAsync("el('tab-display').click()");
                await WaitFor("el('tab-display').hasAttribute('aria-current') && el('content').scrollTop===0");
                await view.ExecuteScriptAsync("el('tab-sync').click()");
                await WaitFor("el('tab-sync').hasAttribute('aria-current') && Math.abs(bottomGap()-14)<2");
                await Capture("scroll-end");
                await view.ExecuteScriptAsync("document.getElementById('tab-display').click()");
                Console.WriteLine("WebView2 motion: " + await view.ExecuteScriptAsync("""
                    ({reduce:matchMedia('(prefers-reduced-motion: reduce)').matches,
                      card:getComputedStyle(document.querySelector('.setting-card .card-motion')).transitionDuration})
                    """));
                await view.ExecuteScriptAsync("document.getElementById('tab-settings').click()");
                await WaitFor("el('panel-settings').hidden===false && getComputedStyle(el('panel-settings')).transform==='none'");
                await Capture("settings-motion");
                Check(await view.ExecuteScriptAsync("""
                    el('SettingsMotion').type==='range' && el('SettingsMotion').value==='0' &&
                    el('SettingsMotion').getAttribute('aria-valuetext')==='跟随系统' &&
                    document.querySelector('#panel-settings .row').contains(el('SettingsMotion')) &&
                    el('AutoCheckUpdates').getAttribute('aria-checked')==='true'
                    """) == "true", "motion slider comes first, update checks enabled");
                Check(await view.ExecuteScriptAsync("el('panel-settings').lastElementChild===el('license-group')") == "true",
                    "open-source licenses are the last settings group");
                await view.ExecuteScriptAsync("el('license-group').scrollIntoView({block:'end'})");
                await Capture("open-source-licenses");
                foreach (var (kind, title, thirdParty) in new[]
                {
                    ("project", "GPLv3 许可证", false),
                    ("thirdParty", "第三方许可证", true),
                })
                {
                    var trigger = $"document.querySelector('[data-license=\"{kind}\"]')";
                    await view.ExecuteScriptAsync($"{trigger}.focus();{trigger}.click()");
                    await WaitFor("el('license-dialog').open && el('license-text').getAttribute('aria-busy')==='false'");
                    var shownTitle = JsonSerializer.Deserialize<string>(await view.ExecuteScriptAsync("el('license-title').textContent"));
                    var shownText = JsonSerializer.Deserialize<string>(await view.ExecuteScriptAsync("el('license-text').textContent"));
                    Check(shownTitle == title && shownText == OpenSourceLicenses.Read(thirdParty), $"{title} shows the complete embedded text");
                    Check(await view.ExecuteScriptAsync("el('license-text').scrollHeight>el('license-text').clientHeight") == "true",
                        $"{title} can scroll through the full text");
                    await Capture(thirdParty ? "third-party-licenses" : "project-license");
                    if (thirdParty)
                    {
                        await view.ExecuteScriptAsync("el('license-dialog').dispatchEvent(new Event('cancel',{cancelable:true}))");
                    }
                    else await view.ExecuteScriptAsync("el('license-close').click()");
                    await WaitFor($"!el('license-dialog').open && document.activeElement==={trigger}");
                }
                Check(!session.Dirty, "viewing licenses leaves the settings draft clean");
                await view.ExecuteScriptAsync("el('content').scrollTop=0");
                await WaitFor("el('content').scrollTop===0");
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
                            await WaitFor("el('tab-sync').hasAttribute('aria-current')");
                            await view.ExecuteScriptAsync("el('tab-display').click()");
                            await WaitFor("el('tab-display').hasAttribute('aria-current') && el('content').scrollTop===0 && getComputedStyle(el('lyrics-stack')).transform==='none'");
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
                            // v31: 动态模糊、歌词页页签快速定位（无整页拉回/衔接带/发光）与位置记忆
                            await view.ExecuteScriptAsync("""
                                (()=>{
                                  const s=el('lyrics-stack');
                                  window.__cardView=()=>{
                                    const c=document.querySelector('.setting-card>.card-motion')||document.querySelector('.card-motion');
                                    if(!c)return {lag:0,tilt:0,pop:1};
                                    const cs=getComputedStyle(c);
                                    const nums=v=>(v||'').match(/-?\d*\.?\d+(?:e[-+]?\d+)?/gi)||[];
                                    const tn=nums(cs.translate),rn=nums(cs.rotate),sn=nums(cs.scale);
                                    return {lag:cs.translate==='none'?0:Math.abs(parseFloat(tn[tn.length-1]||'0')),tilt:cs.rotate==='none'?0:Math.abs(parseFloat(rn[0]||'0')),pop:cs.scale==='none'?1:parseFloat(sn[0]||'1')};
                                  };
                                  window.__mkWatch=ms=>{
                                    window.__w={filter:false,scale:false,liftMin:0,liftMax:0,scrollMin:1e9,scrollMax:-1,cardLag:0,cardTilt:0,cardPop:1,tFirst:0,tLast:0};
                                    const t0=performance.now();
                                    const loop=()=>{
                                      if(s.style.filter)__w.filter=true;
                                      if(s.style.scale)__w.scale=true;
                                      const m=/matrix\(([^)]+)\)/.exec(getComputedStyle(s).transform);
                                      const lift=m?-parseFloat(m[1].split(',')[5]):0;
                                      if(lift<__w.liftMin)__w.liftMin=lift;
                                      if(lift>__w.liftMax)__w.liftMax=lift;
                                      const y=el('content').scrollTop;
                                      if(y<__w.scrollMin)__w.scrollMin=y;
                                      if(y>__w.scrollMax)__w.scrollMax=y;
                                      const nowT=performance.now();
                                      if(y!==__w._lastY){if(!__w.tFirst)__w.tFirst=nowT;__w.tLast=nowT;__w._lastY=y}
                                      const cv=__cardView();
                                      if(cv.lag>__w.cardLag)__w.cardLag=cv.lag;
                                      if(cv.tilt>__w.cardTilt)__w.cardTilt=cv.tilt;
                                      if(cv.pop>__w.cardPop)__w.cardPop=cv.pop;
                                      if(performance.now()-t0<ms)requestAnimationFrame(loop);
                                    };
                                    requestAnimationFrame(loop);
                                  };
                                  el('content').dispatchEvent(new PointerEvent('pointerdown',{bubbles:true}));
                                  el('content').scrollTop=0;
                                })()
                                """);
                            await Task.Delay(180);
                            var g1 = JsonSerializer.Deserialize<Dictionary<string, double>>(
                                JsonSerializer.Deserialize<string>(await view.ExecuteScriptAsync(
                                    "JSON.stringify((()=>{const c=el('content'),top=c.getBoundingClientRect().top;const o=i=>Math.round(el('panel-'+['display','type','sync'][i]).getBoundingClientRect().top-top-6);return {off1:o(1),off2:o(2),max:c.scrollHeight-c.clientHeight,h:c.clientHeight}})())"))!)!;
                            Console.WriteLine("Kinetic geometry: " + string.Join(",", g1.Select(kv => kv.Key + "=" + kv.Value)));
                            // 1) 快速滚轮：纵向动态模糊 / 卡片拖尾前倾浮起，静止后完全归零；集中的径向模糊/速度线/缩放不再出现
                            await view.ExecuteScriptAsync("window.__mkWatch(900);for(let i=0;i<6;i++)wheel(70)");
                            await Task.Delay(750);
                            var kw = JsonDocument.Parse(JsonSerializer.Deserialize<string>(await view.ExecuteScriptAsync("JSON.stringify(__w)"))!).RootElement;
                            Console.WriteLine("Kinetic wheel: " + kw.GetRawText());
                            Check(kw.GetProperty("filter").GetBoolean() && !kw.GetProperty("scale").GetBoolean(),
                                "fast wheel scroll engages only the vertical motion blur");
                            Check(kw.GetProperty("cardLag").GetDouble() > 1.5 && kw.GetProperty("cardTilt").GetDouble() > 0.3 && kw.GetProperty("cardPop").GetDouble() > 1.003,
                                "wheel kinetic motion drags, tilts and lifts the cards");
                            await WaitFor("el('lyrics-stack').style.filter==='' && !el('lyrics-stack').style.scale && getComputedStyle(el('lyrics-stack')).transform==='none'");
                            Check(await view.ExecuteScriptAsync("(()=>{const c=__cardView();return c.lag<0.05&&c.tilt<0.05&&Math.abs(c.pop-1)<0.001})()") == "true",
                                "kinetic blur and card motion return to rest and stay crisp");
                            Check(await view.ExecuteScriptAsync("!el('fx-brake') && !el('fx-seam') && !el('fx-radial') && !el('fx-speed') && !document.querySelector('.fx-brake,.fx-seam,.fx-seam-band,.fx-seam-label,.fx-radial,.fx-speed,.fx-layer')") == "true",
                                "glow, seam and center-focus overlays are removed");
                            // 2) 歌词页内切换页签前先在「显示」留一段位置记忆，再点「外观」：短促快速定位，不做过冲/拉回
                            int off1 = (int)g1["off1"], maxScroll = (int)g1["max"];
                            int dpos = Math.Max(0, Math.Min(120, off1 - 140));
                            await view.ExecuteScriptAsync($"el('content').dispatchEvent(new PointerEvent('pointerdown',{{bubbles:true}}));el('content').scrollTop={dpos}");
                            await Task.Delay(200);
                            await view.ExecuteScriptAsync("window.__mkWatch(1200);el('tab-type').click()");
                            await Task.Delay(850);
                            await WaitFor("el('tab-type').hasAttribute('aria-current') && el('lyrics-stack').style.filter==='' && !el('lyrics-stack').style.scale && getComputedStyle(el('lyrics-stack')).transform==='none' && el('content').scrollTop>0");
                            var sw1 = JsonDocument.Parse(JsonSerializer.Deserialize<string>(await view.ExecuteScriptAsync("JSON.stringify({w:__w,y:el('content').scrollTop})"))!).RootElement;
                            Console.WriteLine("Tab locate -> type: " + sw1.GetRawText());
                            int typeY = (int)sw1.GetProperty("y").GetDouble();
                            Check(Math.Abs(typeY - Math.Min(off1, maxScroll)) <= 3,
                                "switching to an unvisited tab lands on its section start");
                            Check(sw1.GetProperty("w").GetProperty("filter").GetBoolean() && !sw1.GetProperty("w").GetProperty("scale").GetBoolean(),
                                "quick locate still engages the vertical motion blur only");
                            Check(sw1.GetProperty("w").GetProperty("scrollMax").GetDouble() <= typeY + 1.5 && Math.Abs(sw1.GetProperty("w").GetProperty("liftMax").GetDouble()) < 0.5 && Math.Abs(sw1.GetProperty("w").GetProperty("liftMin").GetDouble()) < 0.5,
                                "quick locate lands directly without overshoot or pull-back bounce");
                            Check(sw1.GetProperty("w").GetProperty("tLast").GetDouble() - sw1.GetProperty("w").GetProperty("tFirst").GetDouble() < 520,
                                "quick locate settles in a short burst");
                            Check(sw1.GetProperty("w").GetProperty("cardLag").GetDouble() > 1.5 && sw1.GetProperty("w").GetProperty("cardTilt").GetDouble() > 0.3,
                                "quick locate drives the card drag and tilt as well");
                            // 3) 在「外观」页滚动 100px，再切回「显示」：应回到刚才的记忆位置 dpos
                            await view.ExecuteScriptAsync("el('content').dispatchEvent(new PointerEvent('pointerdown',{bubbles:true}));el('content').scrollTop=Math.min(el('content').scrollHeight-el('content').clientHeight,el('content').scrollTop+100)");
                            await Task.Delay(220);
                            await view.ExecuteScriptAsync("window.__mkWatch(1200);el('tab-display').click()");
                            await Task.Delay(850);
                            await WaitFor("el('tab-display').hasAttribute('aria-current') && el('lyrics-stack').style.filter==='' && !el('lyrics-stack').style.scale && getComputedStyle(el('lyrics-stack')).transform==='none'");
                            var sw2 = JsonDocument.Parse(JsonSerializer.Deserialize<string>(await view.ExecuteScriptAsync("JSON.stringify({w:__w,y:el('content').scrollTop})"))!).RootElement;
                            Console.WriteLine("Tab locate -> display memory: " + sw2.GetRawText());
                            int backY = (int)sw2.GetProperty("y").GetDouble();
                            Check(Math.Abs(backY - dpos) <= 3,
                                "returning to a tab restores its remembered scroll position");
                            Check(sw2.GetProperty("w").GetProperty("filter").GetBoolean(),
                                "locating back keeps the speed blur");
                            Check(sw2.GetProperty("w").GetProperty("scrollMin").GetDouble() >= dpos - 1 && Math.Abs(sw2.GetProperty("w").GetProperty("liftMin").GetDouble()) < 0.5 && Math.Abs(sw2.GetProperty("w").GetProperty("liftMax").GetDouble()) < 0.5,
                                "locating upward does not overshoot or bounce past the remembered spot");
                            Check(sw2.GetProperty("w").GetProperty("tLast").GetDouble() - sw2.GetProperty("w").GetProperty("tFirst").GetDouble() < 520,
                                "locating back settles in a short burst");
                            // 4) 歌词设置 ↔ 程序设置甩镜切换：进入时往下拉入并过冲回弹，返回时向上甩回记忆位置并过冲回弹
                            await view.ExecuteScriptAsync($"el('content').dispatchEvent(new PointerEvent('pointerdown',{{bubbles:true}}));el('content').scrollTop={dpos}");
                            await Task.Delay(180);
                            await view.ExecuteScriptAsync("""
                                (()=>{
                                  window.__whip={min:0,max:0,filter:false,scale:false,cardLag:0};
                                  const s=el('panel-settings');
                                  const t0=performance.now();
                                  const loop=()=>{
                                    const m=/matrix\(([^)]+)\)/.exec(getComputedStyle(s).transform);
                                    const ty=m?parseFloat(m[1].split(',')[5]):0;
                                    if(ty<__whip.min)__whip.min=ty;
                                    if(ty>__whip.max)__whip.max=ty;
                                    if(s.style.filter)__whip.filter=true;
                                    if(s.style.scale)__whip.scale=true;
                                    const cv=__cardView();if(cv.lag>__whip.cardLag)__whip.cardLag=cv.lag;
                                    if(performance.now()-t0<1600)requestAnimationFrame(loop);
                                  };
                                  requestAnimationFrame(loop);
                                  el('tab-settings').click();
                                  const port=el('content');
                                  __whip.scrollbarAtStart={hidden:el('scroll-track').hidden,max:Number(el('scroll-thumb').getAttribute('aria-valuemax'))};
                                  __whip.destinationMax=Math.max(0,s.offsetTop+s.offsetHeight+parseFloat(getComputedStyle(port).paddingBottom)-port.clientHeight);
                                })()
                                """);
                            await WaitFor("el('panel-settings').hidden===false && el('lyrics-stack').hidden===true && el('content').scrollTop===0 && getComputedStyle(el('panel-settings')).transform==='none' && el('panel-settings').style.filter==='' && !el('panel-settings').style.scale");
                            var wp1 = JsonDocument.Parse(JsonSerializer.Deserialize<string>(await view.ExecuteScriptAsync("JSON.stringify({w:__whip,y:el('content').scrollTop})"))!).RootElement;
                            Console.WriteLine("Whip -> settings: " + wp1.GetRawText());
                            var settingsWhip = wp1.GetProperty("w");
                            var initialScrollbar = settingsWhip.GetProperty("scrollbarAtStart");
                            var destinationMax = settingsWhip.GetProperty("destinationMax").GetDouble();
                            Check(destinationMax <= 1
                                ? initialScrollbar.GetProperty("hidden").GetBoolean()
                                : !initialScrollbar.GetProperty("hidden").GetBoolean() && Math.Abs(initialScrollbar.GetProperty("max").GetDouble() - destinationMax) <= 2,
                                "first frame of page switch uses the destination scrollbar geometry");
                            Check(wp1.GetProperty("w").GetProperty("min").GetDouble() < -100,
                                "whip to program settings pulls the page down from above");
                            Check(wp1.GetProperty("w").GetProperty("max").GetDouble() > 10,
                                "whip to program settings overshoots past the target before springing back");
                            Check(wp1.GetProperty("w").GetProperty("filter").GetBoolean() && wp1.GetProperty("w").GetProperty("cardLag").GetDouble() > 1.5 && !wp1.GetProperty("w").GetProperty("scale").GetBoolean(),
                                "whip to program settings keeps the vertical blur and card drag only");
                            await view.ExecuteScriptAsync("""
                                (()=>{
                                  window.__whip2={min:0,max:0,filter:false,scale:false,cardLag:0};
                                  const s=el('lyrics-stack');
                                  const t0=performance.now();
                                  const loop=()=>{
                                    const m=/matrix\(([^)]+)\)/.exec(getComputedStyle(s).transform);
                                    const ty=m?parseFloat(m[1].split(',')[5]):0;
                                    if(ty<__whip2.min)__whip2.min=ty;
                                    if(ty>__whip2.max)__whip2.max=ty;
                                    if(s.style.filter)__whip2.filter=true;
                                    if(s.style.scale)__whip2.scale=true;
                                    const cv=__cardView();if(cv.lag>__whip2.cardLag)__whip2.cardLag=cv.lag;
                                    if(performance.now()-t0<1600)requestAnimationFrame(loop);
                                  };
                                  requestAnimationFrame(loop);
                                  el('tab-settings').click();
                                })()
                                """);
                            await WaitFor("el('panel-settings').hidden===true && el('lyrics-stack').hidden===false && getComputedStyle(el('lyrics-stack')).transform==='none' && el('lyrics-stack').style.filter==='' && !el('lyrics-stack').style.scale");
                            var wp2 = JsonDocument.Parse(JsonSerializer.Deserialize<string>(await view.ExecuteScriptAsync("JSON.stringify({w:__whip2,y:el('content').scrollTop})"))!).RootElement;
                            Console.WriteLine("Whip -> lyrics memory: " + wp2.GetRawText());
                            Check(Math.Abs(wp2.GetProperty("y").GetDouble() - dpos) <= 3,
                                "whip back to lyric settings restores its remembered scroll position");
                            Check(wp2.GetProperty("w").GetProperty("max").GetDouble() > 100,
                                "whip back flings the lyric page upward from below");
                            Check(wp2.GetProperty("w").GetProperty("min").GetDouble() < -10,
                                "whip back overshoots above the remembered spot and springs back");
                            Check(wp2.GetProperty("w").GetProperty("filter").GetBoolean() && wp2.GetProperty("w").GetProperty("cardLag").GetDouble() > 1.5 && !wp2.GetProperty("w").GetProperty("scale").GetBoolean(),
                                "whip back keeps the vertical blur and card drag only");
                            Check(await view.ExecuteScriptAsync("!el('fx-brake') && !el('fx-seam') && !el('fx-radial') && !el('fx-speed')") == "true",
                                "whip keeps the glow and seam overlays removed");
                            await view.ExecuteScriptAsync("""
                                window.stageY=stage=>{
                                  const transform=getComputedStyle(stage).transform;
                                  return transform==='none'?0:new DOMMatrix(transform).f;
                                };
                                window.rapidLocate=null;
                                el('tab-type').click();
                                requestAnimationFrame(()=>requestAnimationFrame(()=>{
                                  const port=el('content'),y=port.scrollTop,blur=el('lyrics-stack').style.filter;
                                  el('tab-sync').click();
                                  el('tab-sync').click();
                                  rapidLocate=Math.abs(port.scrollTop-y)<1 && el('lyrics-stack').style.filter===blur;
                                }));
                                """);
                            await WaitFor("window.rapidLocate!==null");
                            Check(await view.ExecuteScriptAsync("window.rapidLocate") == "true",
                                "quick successive tabs retarget from the rendered scroll position without snapping or clearing blur");
                            await WaitFor("el('tab-sync').hasAttribute('aria-current') && el('content').scrollTop>=el('content').scrollHeight-el('content').clientHeight-2");
                            await view.ExecuteScriptAsync("el('tab-display').click()");
                            await WaitFor($"Math.abs(el('content').scrollTop-{dpos})<2 && !el('lyrics-stack').style.filter");
                            await view.ExecuteScriptAsync("""
                                window.rapidPage=null;
                                el('tab-settings').click();
                                requestAnimationFrame(()=>requestAnimationFrame(()=>{
                                  const y=stageY(el('panel-settings')),opacity=Number(getComputedStyle(el('panel-settings')).opacity);
                                  el('tab-sync').click();
                                  const destinationY=el('content').scrollTop;
                                  el('tab-type').click();
                                  el('tab-sync').click();
                                  rapidPage=Math.abs(stageY(el('lyrics-stack'))-y)<1 && Math.abs(Number(getComputedStyle(el('lyrics-stack')).opacity)-opacity)<.03 && Math.abs(el('content').scrollTop-destinationY)<1;
                                }));
                                """);
                            await WaitFor("window.rapidPage!==null");
                            Check(await view.ExecuteScriptAsync("window.rapidPage") == "true",
                                "a lyric tab chosen during the settings page entrance continues position and opacity");
                            await WaitFor("el('tab-sync').hasAttribute('aria-current') && !el('lyrics-stack').style.transform && el('content').scrollTop>=el('content').scrollHeight-el('content').clientHeight-2");
                            await view.ExecuteScriptAsync("el('tab-display').click()");
                            await WaitFor($"Math.abs(el('content').scrollTop-{dpos})<2 && !el('lyrics-stack').style.filter");
                            Check(await view.ExecuteScriptAsync("""
                                (()=>{
                                  const port=el('content'),panel=el('panel-settings'),licenses=el('license-group');
                                  port.style.paddingBottom='0px';
                                  licenses.hidden=true;
                                  el('tab-settings').click();
                                  const transform=panel.style.transform;
                                  const valid=el('scroll-track').hidden && !!transform && wheel(140) && panel.style.transform===transform;
                                  licenses.hidden=false;
                                  port.style.removeProperty('padding-bottom');
                                  return valid;
                                })()
                                """) == "true", "a page that fits ignores wheel input without interrupting its entrance");
                            Check(await view.ExecuteScriptAsync("""
                                el('tab-settings').click();
                                !el('scroll-track').hidden && !wheel(160,'scroll-thumb');
                                """) == "true", "the first wheel event over the destination thumb is handled during the return transition");
                            await WaitFor($"Math.abs(el('content').scrollTop-{dpos + 160})<2");
                            // 恢复到底部静止状态，供后续共享断言使用
                            await view.ExecuteScriptAsync("el('content').dispatchEvent(new PointerEvent('pointerdown',{bubbles:true}));el('content').scrollTop=el('content').scrollHeight");
                            await WaitFor("getComputedStyle(el('lyrics-stack')).transform==='none' && el('lyrics-stack').style.filter==='' && !el('lyrics-stack').style.scale && el('tab-sync').hasAttribute('aria-current')");
                        }
                        else
                        {
                            await Task.Delay(200);
                            Check(await view.ExecuteScriptAsync("getComputedStyle(el('lyrics-stack')).transform==='none'&&el('lyrics-stack').getAnimations().length===0&&!el('end-hint')")=="true","reduced motion stays still");
                        }
                        await WaitFor("getComputedStyle(el('lyrics-stack')).transform==='none' && bottomGap()<100 && bottomGap()>40 && el('tab-sync').hasAttribute('aria-current')");
                        Check(await view.ExecuteScriptAsync("window.__beforeWheel=el('content').scrollTop;hoverWheel(el('LyricOffsetMs'));wheel(-120,'LyricOffsetMs');el('LyricOffsetMs').value==='0'") == "true",
                            "passing over a slider leaves the value alone");
                        await WaitFor("el('content').scrollTop<window.__beforeWheel-40");
                        Check(await view.ExecuteScriptAsync("wheel(-120,'LyricOffsetMs');el('LyricOffsetMs').value==='0'") == "true",
                            "continuous wheel scrolling does not arm the slider");
                        await Task.Delay(550);
                        Check(await view.ExecuteScriptAsync("wheel(-120,'LyricOffsetMs');el('LyricOffsetMs').value==='50'") == "true",
                            "dwelling arms the lyric offset slider for one step per wheel event");
                        Check(await view.ExecuteScriptAsync("wheel(120,'LyricOffsetMs');hoverWheel(el('LyricOffsetMs'),false);hoverWheel(el('LyricOffsetMs'));wheel(-120,'LyricOffsetMs');el('LyricOffsetMs').value==='0'") == "true",
                            "leaving and re-entering disarms wheel adjustment");
                        if (mode == MotionMode.On)
                        {
                            Check(await view.ExecuteScriptAsync("window.__sizeBefore=Number(el('PrimarySize').value);hoverWheel(el('PrimarySize').closest('.number-entry'));wheel(-120,'PrimarySize');Number(el('PrimarySize').value)===window.__sizeBefore") == "true",
                                "numeric fine tuning also waits for hover");
                            await Task.Delay(550);
                            Check(await view.ExecuteScriptAsync("wheel(-120,'PrimarySize');Number(el('PrimarySize').value)===window.__sizeBefore+0.5") == "true",
                                "hovered numeric input keeps its original fine-tuning step");
                            await view.ExecuteScriptAsync("wheel(120,'PrimarySize');hoverWheel(el('PrimarySize').closest('.number-entry'),false)");
                        }
                        await view.ExecuteScriptAsync("el('tab-display').click();el('tab-settings').click()");
                        await WaitFor("getComputedStyle(el('panel-settings')).transform==='none'");
                    }
                }
                await view.ExecuteScriptAsync("""
                    window.setMotion=mode=>{const slider=el('SettingsMotion');slider.valueAsNumber=mode;slider.dispatchEvent(new Event('input',{bubbles:true}))};
                    window.readerStage=id=>el(id).firstElementChild;
                    window.readerThumb=id=>el(id).parentElement.querySelector('.scroll-thumb');
                    window.releaseHighlight=()=>getComputedStyle(el('releaseVersionList'),'::before');
                    window.highlightAt=index=>{
                      const button=el('releaseVersionList').children[index],highlight=releaseHighlight();
                      const point=new DOMMatrix(highlight.transform);
                      return highlight.visibility==='visible' && Math.abs(point.e-button.offsetLeft)<1 && Math.abs(point.f-button.offsetTop)<1;
                    };
                    setMotion(1);
                    """);
                Check(await view.ExecuteScriptAsync("(()=>{el('changelog').click();return getComputedStyle(el('releases'),'::backdrop').backdropFilter==='blur(0px)'})()")=="true",
                    "blur backdrop starts clear before transitioning");
                await WaitFor("document.querySelectorAll('#releaseVersions button').length > 1");
                await WaitFor("highlightAt(0)");
                await WaitFor("getComputedStyle(el('releases'),'::backdrop').backdropFilter==='blur(7px)'");
                await Capture("releases");
                Check(await view.ExecuteScriptAsync("getComputedStyle(el('releases'),'::backdrop').backdropFilter.includes('blur')")=="true","blur behind modal");
                Check(await view.ExecuteScriptAsync("getComputedStyle(el('releases'),'::backdrop').transitionProperty.includes('backdrop-filter')")=="true","animated blur backdrop");
                Check(await view.ExecuteScriptAsync("getComputedStyle(el('releases')).animationName==='dialog-pop'")=="true","dialog entrance animation");
                Check(await view.ExecuteScriptAsync("!!document.querySelector('#releaseNotes li')") == "true", "web release list markup");
                await WaitFor("!readerStage('releaseReader').style.transform && !readerThumb('releaseReader').parentElement.hidden");
                Check(await view.ExecuteScriptAsync("window.__settingsY=el('content').scrollTop;wheel(180,'releaseReader');el('releaseReader').scrollTop===0") == "true",
                    "release notes follow the animated wheel target");
                await WaitFor("Math.abs(el('releaseReader').scrollTop-180)<2");
                await view.ExecuteScriptAsync("""
                    window.__releaseSquashed=false;
                    const thumb=readerThumb('releaseReader');
                    const watch=new MutationObserver(()=>{
                      if(thumb.classList.contains('squished')){window.__releaseSquashed=true;watch.disconnect()}
                    });
                    watch.observe(thumb,{attributes:true,attributeFilter:['class']});
                    for(let i=0;i<40;i++)wheel(140,'releaseReader');
                    """);
                await WaitFor("window.__releaseSquashed && !readerStage('releaseReader').style.transform && !readerThumb('releaseReader').classList.contains('squished') && el('releaseReader').scrollTop>=el('releaseReader').scrollHeight-el('releaseReader').clientHeight-2");
                Check(await view.ExecuteScriptAsync("el('content').scrollTop===window.__settingsY") == "true", "modal wheel leaves the settings page in place");
                Check(await view.ExecuteScriptAsync("el('releaseVersionList').children[1].click();el('releaseReader').scrollTop===0 && !!readerStage('releaseReader').style.filter && !!readerStage('releaseReader').style.transform && !highlightAt(1)") == "true",
                    "switching release versions resets the reader and uses the page transition");
                await WaitFor("highlightAt(1)");
                Check(await view.ExecuteScriptAsync("document.querySelector('#releaseHeading strong').textContent === document.querySelector('#releaseVersions button:nth-child(2)').firstChild.textContent") == "true", "web historical release");
                await WaitFor("!readerStage('releaseReader').style.transform && readerThumb('releaseReader').parentElement.hidden");
                await view.ExecuteScriptAsync("""
                    window.rapidRelease=null;
                    const buttons=el('releaseVersionList').children,stage=readerStage('releaseReader');
                    buttons[0].click();
                    requestAnimationFrame(()=>requestAnimationFrame(()=>{
                      const y=stageY(stage),highlight=new DOMMatrix(releaseHighlight().transform).f,blur=stage.style.filter;
                      buttons[1].click();
                      buttons[1].click();
                      rapidRelease=Math.abs(stageY(stage)-y)<1 && Math.abs(new DOMMatrix(releaseHighlight().transform).f-highlight)<1 && stage.style.filter===blur;
                    }));
                    """);
                await WaitFor("window.rapidRelease!==null");
                Check(await view.ExecuteScriptAsync("window.rapidRelease") == "true",
                    "rapid release version changes continue the current page and selection motion");
                await WaitFor("highlightAt(1) && !readerStage('releaseReader').style.transform");
                form.ClientSize = new Size(495, 560);
                await WaitFor("highlightAt(1) && el('releaseVersionList').children[1].offsetLeft>0");
                Check(await view.ExecuteScriptAsync("el('releaseVersionList').children[0].click();!highlightAt(0)") == "true",
                    "the version indicator slides horizontally in a narrow window");
                await WaitFor("highlightAt(0)");
                Check(await view.ExecuteScriptAsync("setMotion(2);el('releaseVersionList').children[1].click();highlightAt(1)") == "true",
                    "the version indicator lands immediately in reduced motion mode");
                await view.ExecuteScriptAsync("setMotion(1)");
                await Capture("narrow");
                Check(await view.ExecuteScriptAsync("(()=>{document.getElementById('releaseClose').click();const d=el('releases'),b=getComputedStyle(d,'::backdrop');return d.open&&d.classList.contains('dialog-closing')&&getComputedStyle(d).animationName==='dialog-out'&&b.transitionDuration.includes('0.19s')})()")=="true",
                    "closing dialog animates out with fading blur");
                await WaitFor("!document.getElementById('releases').open");
                await view.ExecuteScriptAsync("setMotion(0)");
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
                    "## 更新示例\n\n- 自动检查版本更新。\n- 优化本地更新日志缓存。" + longNotes);
                await view.ExecuteScriptAsync("setMotion(1);el('checkUpdates').click()");
                await WaitFor("document.querySelector('#updateOffer[open] #updateTitle')?.textContent === '发现新版本 v1.0.3' && !document.getElementById('releases').open && !!document.querySelector('#updateNotes li')");
                await WaitFor("!readerStage('updateReader').style.transform && !readerThumb('updateReader').parentElement.hidden");
                Check(await view.ExecuteScriptAsync("wheel(140,'updateReader');el('updateReader').scrollTop===0") == "true", "update offer shares animated wheel scrolling");
                await WaitFor("Math.abs(el('updateReader').scrollTop-140)<2");
                await Capture("new-version");
                Check(await view.ExecuteScriptAsync("setMotion(2);el('updateReader').scrollTop=0;wheel(120,'updateReader');Math.abs(el('updateReader').scrollTop-120)<2 && !readerStage('updateReader').style.transform && !readerStage('updateReader').style.filter") == "true",
                    "motion off scrolls release notes immediately");
                await view.ExecuteScriptAsync("document.dispatchEvent(new KeyboardEvent('keydown',{key:'Escape',cancelable:true}))");
                await WaitFor("!document.querySelector('dialog[open]') && !document.getElementById('app').inert");
                await view.ExecuteScriptAsync("setMotion(0)");
                await WaitFor("!el('app').classList.contains('dirty')");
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
                // The window can close and end the message loop before the script callback.
                retryStarted = true;
                await view.ExecuteScriptAsync("el('saveClose').click()");
            }
            catch (Exception ex) { error = ex; }
            finally { if (error != null) { session.Revert(); form.Close(); } }
        };
        using var open = new System.Windows.Forms.Timer { Interval = 1 };
        open.Tick += (_, _) => { open.Stop(); form.Present(); };
        open.Start();
        Application.Run(context);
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
        form.Shown += (_, _) => form.Opacity = 0;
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

            using var overlay = new OverlayWindow(new AppSettings { FontFamily = "Arial", Animate = false });
            var fallback = (IntPtr)typeof(OverlayWindow).GetField("_hwnd", Hidden)!.GetValue(overlay)!;
            var layout = new TaskbarLayoutInfo { TaskbarHwnd = bar, TaskbarRect = host.Rectangle,
                MonitorRect = host.Rectangle, GapRect = gap };
            overlay.SetLayout(layout);
            overlay.SetContent("steady test lyrics", "", animate: false);
            Wait(() => IsWindowVisible(Child()) && !IsWindowVisible(fallback),
                "normal desktop draws lyrics inside the taskbar before it is raised");
            var activeSurface = Child();
            overlay.ApplySettings(new AppSettings { Alignment = TextAlignment.Right, HorizontalOffset = -19,
                VerticalOffset = 2, LineSpacing = 1, LetterSpacing = 1.5f, SecondaryFontFamily = "Arial" });
            overlay.SetCover(new Bitmap(96, 96));
            overlay.SetContent("Another lyric with artwork", "Second line", animate: true);
            for (int i = 0; i < 8; i++)
            {
                var foreground = i % 2 == 0 ? bar : IntPtr.Zero;
                overlay.OnDesktopReordered(foreground);
                overlay.EnsureAboveTaskbar(foreground);
                Application.DoEvents();
                Check(Child() == activeSurface && IsWindowVisible(activeSurface) && !IsWindowVisible(fallback) &&
                    GetWindowRect(activeSurface, out var rect) && rect.Rectangle == gap,
                    "layout, cover and activation changes preserve the same taskbar child");
            }
            overlay.SetCover(null);
            overlay.SetContent("等待网易云音乐启动", "", animate: false);
            SetWindowPos(bar, Native.HWND_TOPMOST, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            overlay.OnDesktopReordered(bar);
            Check(Child() == activeSurface && IsWindowVisible(activeSurface) && !IsWindowVisible(fallback),
                "raising the taskbar keeps the same visible lyrics surface");
            overlay.SetSuppressed(true);
            Wait(() => !IsWindowVisible(activeSurface) && !IsWindowVisible(fallback), "fullscreen hides both surfaces");
            overlay.SetSuppressed(false);
            Wait(() => IsWindowVisible(Child()) && !IsWindowVisible(fallback), "lyrics return to the taskbar after fullscreen");
            overlay.SetLayout(new TaskbarLayoutInfo { TaskbarRect = host.Rectangle, MonitorRect = host.Rectangle, GapRect = gap });
            Wait(() => Child() == IntPtr.Zero && IsWindowVisible(fallback), "unavailable taskbar surface restores the fallback");
        }
        finally { DestroyWindow(bar); }
    }

    private static void CheckNativeLicenses()
    {
        using var form = new SettingsForm(new AppSettings());
        form.Show();
        var buttons = form.Controls.OfType<Button>().Where(b => b.Text == "查看").OrderBy(b => b.Top).ToArray();
        Check(buttons.Length == 2, "native settings expose both license dialogs");
        foreach (var (index, title) in new[] { (0, "GPLv3 许可证"), (1, "第三方许可证") })
        {
            string? caption = null, body = null;
            using var timer = new System.Windows.Forms.Timer { Interval = 50 };
            timer.Tick += (_, _) =>
            {
                var dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(f => f.Modal && f.Owner == form);
                if (dialog == null) return;
                timer.Stop();
                caption = dialog.Text;
                body = dialog.Controls.OfType<RichTextBox>().FirstOrDefault(t => t.ReadOnly)?.Text;
                dialog.Close();
            };
            timer.Start();
            buttons[index].PerformClick();
            Check(caption == title && body?.ReplaceLineEndings() == OpenSourceLicenses.Read(index == 1).ReplaceLineEndings(),
                $"native {title} shows complete read-only text");
        }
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
                CheckNativeLicenses();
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

                        // Clicking a taskbar thumbnail briefly activates Explorer's full-monitor host.
                        const string previewClass = "XamlExplorerHostIslandWindow";
                        WindowNative.WndProc previewProcedure = WindowNative.DefWindowProc;
                        var previewClassInfo = new WindowNative.WNDCLASSEX
                        {
                            cbSize = Marshal.SizeOf<WindowNative.WNDCLASSEX>(),
                            hInstance = WindowNative.GetModuleHandle(null),
                            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(previewProcedure),
                            lpszClassName = previewClass,
                        };
                        Check(WindowNative.RegisterClassEx(ref previewClassInfo) != 0, "register thumbnail island fixture");
                        var thumbnail = CreateWindowEx(Native.WS_EX_TOPMOST, previewClass, "", 0x80000000,
                            monitor.X, monitor.Y, monitor.Width, monitor.Height, 0, 0, previewClassInfo.hInstance, 0);
                        Check(thumbnail != IntPtr.Zero, "create full-monitor thumbnail host");
                        try
                        {
                            ShowWindow(thumbnail, Native.SW_SHOWNOACTIVATE);
                            overlay.SetSuppressed(IsFull(thumbnail));
                            Guard(thumbnail);
                            Check(IsWindowVisible(hwnd) && Bounds() == testGap,
                                "clicking a taskbar preview keeps the lyrics visible with fullscreen hiding enabled");

                            SetWindowPos(thumbnail, IntPtr.Zero, testGap.X, testGap.Y - 210, 150, 200,
                                Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
                            foreground = normal;
                            SetWindowPos(a, Native.HWND_TOPMOST, 0, 0, 0, 0, 0x13);
                            Check(TaskbarLayout.IsPreviewVisible(a) && !Above(a),
                                "visible thumbnail beside the bar is detected without foreground focus");
                            foreground = a;
                            signals.OnReorder(desktop, Native.OBJID_CLIENT);
                            Guard(a);
                            Check(!Above(a), "foreground repair keeps the fallback below the preview");
                            var resizedGap = Rectangle.Inflate(testGap, -10, 0);
                            Apply(real.TaskbarRect, resizedGap, real.Scale, a);
                            Check(IsWindowVisible(hwnd) && Bounds() == resizedGap && !Above(a),
                                "bounds updates keep the lyrics window visible inside the taskbar without reordering windows");

                            ShowWindow(thumbnail, Native.SW_HIDE);
                            Check(!TaskbarLayout.IsPreviewVisible(a), "hidden thumbnail does not block restoration");
                            signals.OnReorder(desktop, Native.OBJID_CLIENT);
                            Check(Above(a), "closing the preview restores the fallback");
                        }
                        finally
                        {
                            DestroyWindow(thumbnail);
                            GC.KeepAlive(previewProcedure);
                        }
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
