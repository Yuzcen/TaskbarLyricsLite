using System.Drawing;
using System.Drawing.Imaging;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;
using TaskbarLyricsLite;
using TaskbarLyricsLite.UI;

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
        CheckProbeAsync().GetAwaiter().GetResult();
        CheckSettings();
        CheckRenderer();
        if (args.Contains("--isolated-desktop")) CheckNative();
        Console.WriteLine($"PASS: {_checks} Windows settings, renderer{(args.Contains("--isolated-desktop") ? ", taskbar and native popup" : "")} checks.");
        return 0;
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
                IntPtr Fake() => CreateWindowEx(0, "STATIC", "layout-test owner", 0x80000000,0,0,1,1,0,0,0,0);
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
                        Check(!Above(a),"late taskbar promotion covers the independent overlay");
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
