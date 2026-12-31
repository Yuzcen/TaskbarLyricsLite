using System.Drawing.Imaging;
using TaskbarLyricsLite;
using TaskbarLyricsLite.UI;

int checks = 0;
void Check(bool passed, string message)
{
    if (!passed) throw new Exception(message);
    ++checks;
}

var root = Path.Combine(Path.GetTempPath(), "TaskbarLyricsLite-SettingsModelChecks-" + Guid.NewGuid().ToString("N"));
var productionConfig = AppPaths.ConfigDir;
var productionData = AppPaths.DataDir;
AppPaths.ConfigureIsolation(root);
Check(AppPaths.IsIsolated && AppPaths.ConfigDir != productionConfig && AppPaths.DataDir != productionData, "isolation differs from production");
Check(AppPaths.SettingsFile.StartsWith(root) && AppPaths.LyricsCacheFile.StartsWith(root) && AppPaths.LogFile.StartsWith(root), "all paths isolated");
try
{
    Directory.CreateDirectory(AppPaths.ConfigDir);
    File.WriteAllText(AppPaths.SettingsFile, """
        {
          "ShowLyrics": false, "IncludeOtherPlayers": true, "ShowTitleCard": false,
          "Animate": false, "Secondary": "NextOnly",
          "FontFamily": "Segoe UI", "PrimarySize": 16.5, "SecondarySize": 11,
          "PrimaryBold": false, "SecondaryBold": true,
          "PrimaryColor": "#abc123", "SecondaryColor": "#ddccbb", "SecondaryOpacity": 35,
          "Alignment": "Right", "LyricOffsetMs": -123, "HideWhenFullscreen": false, "AutoStart": true
        }
        """);
    var old = SettingsStore.Load();
    Check(old.AutoCheckUpdates, "missing update preference defaults on");
    Check(old.SettingsMotion == MotionMode.System, "legacy motion follows Windows");
    old.SettingsMotion = MotionMode.On;
    Check(!old.ShowLyrics && !old.ShowTitleCard && !old.Animate, "legacy bools");
    Check(old.Secondary == SecondaryMode.NextOnly, "legacy mode");
    Check(old.FontFamily == "Segoe UI" && old.PrimarySize == 16.5f && old.SecondarySize == 11f, "legacy font sizes");
    Check(old.SecondaryFontFamily == "Segoe UI" && old.EffectiveCover, "legacy font copied, cover available on right");
    old.FontFamily = "Arial";
    Check(old.SecondaryFontFamily == "Segoe UI", "editing the main font does not change the migrated secondary font");
    Check(!old.PrimaryBold && old.SecondaryBold && !old.PrimaryItalic && !old.PrimaryUnderline &&
          !old.SecondaryItalic && !old.SecondaryUnderline, "legacy B/I/U defaults");
    Check(old.PrimaryColor == "#ABC123" && old.SecondaryColor == "#DDCCBB" && old.SecondaryOpacity == 35, "legacy color fields");
    Check(old.Alignment == TaskbarLyricsLite.TextAlignment.Right && old.EffectiveAlignment == old.Alignment && old.AutoAvoid, "legacy alignment and avoidance default");
    Check(old.LyricOffsetMs == -123 && !old.HideWhenFullscreen && old.AutoStart, "legacy system and synchronization");
    old.PrimaryItalic = true;
    old.PrimaryUnderline = true;
    old.SecondaryItalic = true;
    old.SecondaryUnderline = false;
    old.AutoAvoid = false;
    Check(old.EffectiveAlignment == TaskbarLyricsLite.TextAlignment.Center, "avoidance disabled centers while retaining preference");
    Check(!old.EffectiveCover && old.ShowCover, "center hides cover without erasing preference");
    old.ManualAlignment = TaskbarLyricsLite.TextAlignment.Left;
    old.HorizontalOffset = 32;
    old.VerticalOffset = -2;
    old.LineSpacing = -1.5f;
    old.LetterSpacing = 2.5f;
    Check(SettingsStore.TrySave(old, out var error) && error is null, "save succeeds");
    Check(!File.ReadAllText(AppPaths.SettingsFile).Contains("IncludeOtherPlayers"), "legacy player opt-in is ignored");
    var newer = SettingsStore.Load();
    Check(newer is { FontFamily: "Arial", SecondaryFontFamily: "Segoe UI", HorizontalOffset: 32, VerticalOffset: -2,
        LineSpacing: -1.5f, LetterSpacing: 2.5f, EffectiveAlignment: TaskbarLyricsLite.TextAlignment.Left, EffectiveCover: true },
        "independent font families, position, spacing and manual alignment survive reload");
    Check(newer.SettingsMotion == MotionMode.On && !newer.Animate, "independent settings motion saved");
    newer.SettingsMotion = (MotionMode)999;
    newer.Normalize();
    Check(newer.SettingsMotion == MotionMode.System, "invalid motion mode follows Windows");
    Check(newer.PrimaryItalic && newer.PrimaryUnderline && newer.SecondaryItalic && !newer.SecondaryUnderline, "B/I/U persisted separately");
    Check(!newer.AutoAvoid && newer.Alignment == TaskbarLyricsLite.TextAlignment.Right, "stored alignment retained");
    Check(newer.PrimaryColor == old.PrimaryColor && newer.LyricOffsetMs == old.LyricOffsetMs && newer.AutoStart == old.AutoStart, "existing fields roundtrip");
    newer.AutoAvoid = true;
    Check(newer.EffectiveAlignment == TaskbarLyricsLite.TextAlignment.Right, "setting re-enable restores user alignment");
    var before = File.ReadAllText(AppPaths.SettingsFile);
    using (var occupied = new FileStream(AppPaths.SettingsFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    {
        Check(!SettingsStore.TrySave(new AppSettings(), out error) && !string.IsNullOrWhiteSpace(error), "locked destination reports write failure");
    }
    Check(File.ReadAllText(AppPaths.SettingsFile) == before, "failed save retains committed data");
    Check(!Directory.EnumerateFiles(AppPaths.ConfigDir, "*.tmp").Any(), "save temporary files cleaned");
    var invalid = new AppSettings
    {
        HorizontalOffset = int.MaxValue, VerticalOffset = -300, LetterSpacing = float.NaN, LineSpacing = float.NegativeInfinity,
        ManualAlignment = (TaskbarLyricsLite.TextAlignment)99, SecondaryFontFamily = " ",
        FontFamily = " ", PrimarySize = float.NaN, SecondarySize = float.PositiveInfinity,
        SecondaryColor = "wrong", SecondaryOpacity = -1, LyricOffsetMs = 9000,
        Alignment = (TaskbarLyricsLite.TextAlignment)99, Secondary = (SecondaryMode)99
    };
    invalid.Normalize();
    Check(invalid is { HorizontalOffset: 600, VerticalOffset: -24, LineSpacing: 0, LetterSpacing: 0,
        ManualAlignment: TaskbarLyricsLite.TextAlignment.Center, SecondaryFontFamily: "Microsoft YaHei UI" }, "invalid layout defaults");
    Check(invalid.FontFamily == "Microsoft YaHei UI" && invalid.PrimarySize == 10.5f && invalid.SecondarySize == 9, "non-finite normalized");
    Check(invalid.SecondaryColor == "#FFFFFF" && invalid.SecondaryOpacity == 10 && invalid.LyricOffsetMs == 5000, "bounds normalized");
    Check(invalid.Alignment == TaskbarLyricsLite.TextAlignment.Center && invalid.Secondary == SecondaryMode.TranslationThenNext, "invalid enum normalized");

    foreach (var font in new[] { "Segoe UI", "Definitely absent TaskbarFont ModelTest" })
    foreach (var scale in new[] { 1f, 1.25f, 1.5f, 1.75f, 2f })
    for (int primary = 0; primary < 8; primary++)
    for (int secondary = 0; secondary < 8; secondary++)
    {
        var cfg = new AppSettings
        {
            FontFamily = font, PrimarySize = 16.5f, SecondarySize = 9.5f,
            PrimaryBold = (primary & 1) != 0, PrimaryItalic = (primary & 2) != 0, PrimaryUnderline = (primary & 4) != 0,
            SecondaryBold = (secondary & 1) != 0, SecondaryItalic = (secondary & 2) != 0, SecondaryUnderline = (secondary & 4) != 0,
            SecondaryColor = "#123456", SecondaryOpacity = 45
        };
        using var style = OverlayStyle.Create(cfg, scale);
        var p = OverlayStyle.ComposeFontStyle(cfg.PrimaryBold, cfg.PrimaryItalic, cfg.PrimaryUnderline);
        var s = OverlayStyle.ComposeFontStyle(cfg.SecondaryBold, cfg.SecondaryItalic, cfg.SecondaryUnderline);
        Check(style.PrimaryFont.Style == p && style.SecondaryFont.Style == s, "all style flags applied independently");
        Check(style.PrimaryFont.Unit == GraphicsUnit.Pixel && Math.Abs(style.PrimaryFont.Size - 16.5f * (96f/72f) * scale) < 0.01f, "primary DPI applied once");
        Check(style.SecondaryFont.Unit == GraphicsUnit.Pixel && Math.Abs(style.SecondaryFont.Size - 9.5f * (96f/72f) * scale) < 0.01f, "secondary DPI applied once");
        Check(style.SecondaryColor.ToArgb() == Color.FromArgb(0x12, 0x34, 0x56).ToArgb() && Math.Abs(style.SecondaryOpacity - .45) < .001, "style color and alpha");
    }

    // Check actual rendered pixels, not just FontStyle properties.
    var renderCfg = new AppSettings { FontFamily = "Segoe UI", PrimaryBold = false, PrimarySize = 15, SecondarySize = 12,
        PrimaryColor = "#FFFFFF", SecondaryColor = "#A0D1FF", SecondaryOpacity = 65 };
    using var plain = Render(renderCfg);
    renderCfg.PrimaryUnderline = true;
    using var underline = Render(renderCfg);
    Check(DiffPixels(plain, underline) > 30, "primary underline changes actual rendered pixels");
    renderCfg.PrimaryUnderline = false;
    renderCfg.SecondaryItalic = true;
    using var italic = Render(renderCfg);
    Check(DiffPixels(plain, italic) > 30, "secondary italic changes actual rendered pixels");
    renderCfg.SecondaryItalic = false;
    renderCfg.PrimaryBold = true;
    using var bold = Render(renderCfg);
    Check(DiffPixels(plain, bold) > 30, "primary bold changes actual rendered pixels");
    // Actual native fallback controls and live settings callback (no shown window).
    Exception? fallbackError = null;
    var sta = new Thread(() =>
    {
        try
        {
            var cfg = new AppSettings { AutoAvoid = false, Alignment = TaskbarLyricsLite.TextAlignment.Right };
            using var form = new SettingsForm(cfg);
            AppSettings? changed = null;
            form.SettingsChanged += s => changed = s;
            ToggleSwitch Switch(string name) => form.Controls.OfType<ToggleSwitch>().Single(c => c.AccessibleName == name);
            Check(form.Controls.OfType<ToggleSwitch>().Count() == 14 &&
                  !form.Controls.OfType<ToggleSwitch>().Any(c => c.AccessibleName == "同时识别其他播放器"),
                  "native settings omit the retired multi-player option");
            Check(Switch("自动检查版本更新").Checked, "automatic update default on");
            Switch("自动检查版本更新").Checked = false;
            Check(changed?.AutoCheckUpdates == false, "automatic check toggle applied");
            Switch("显示歌词").Checked = false;
            Check(changed is { ShowLyrics: false }, "fallback show lyrics applied");
            Switch("主歌词斜体").Checked = true;
            Switch("主歌词下划线").Checked = true;
            Switch("次行加粗").Checked = true;
            Switch("次行斜体").Checked = true;
            Switch("次行下划线").Checked = true;
            Check(changed is { PrimaryItalic: true, PrimaryUnderline: true, SecondaryBold: true, SecondaryItalic: true, SecondaryUnderline: true }, "all native B/I/U edits carried through");
            Switch("自动避让").Checked = true;
            Check(changed!.EffectiveAlignment == TaskbarLyricsLite.TextAlignment.Right, "fallback restores alignment");
            Check(Switch("显示歌曲封面").Enabled && Switch("显示歌曲封面").Checked, "side alignment enables artwork");
            form.Controls.OfType<ComboBox>().Single(c => c.AccessibleName == "副歌词字体").SelectedItem = "Arial";
            form.Controls.OfType<NumericUpDown>().Single(c => c.AccessibleName == "垂直偏移（像素）").Value = -3;
            Check(changed is { SecondaryFontFamily: "Arial", VerticalOffset: -3, LyricOffsetMs: 0 }, "fallback layout edited");
            Check(form.AutoScroll && form.AutoScrollMinSize.Height > form.ClientSize.Height, "native footer reachable by scrolling");
            var reset = form.Controls.OfType<Button>().Single(b => b.Text == "恢复默认");
            // Invoke OnClick without changing foreground window.
            typeof(Button).GetMethod("OnClick", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .Invoke(reset, new object[] { EventArgs.Empty });
            Check(changed is { ShowLyrics: true, PrimaryBold: true, PrimaryItalic: false, PrimaryUnderline: false, SecondaryBold: false, SecondaryItalic: false, SecondaryUnderline: false }, "fallback reset new font fields and old fields");
            Check(!Switch("显示歌曲封面").Enabled && !Switch("显示歌曲封面").Checked && changed!.VerticalOffset == 0 &&
                changed.SecondaryFontFamily == changed.FontFamily, "center hides cover and reset restores both fonts");
        }
        catch (Exception ex) { fallbackError = ex; }
    });
    sta.SetApartmentState(ApartmentState.STA);
    sta.Start();
    sta.Join();
    if (fallbackError is not null) throw fallbackError;
    Console.WriteLine($"Settings model checks passed: {checks}");
}
finally
{
    // Unique directory created above; never touch user's normal profile.
    if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
}

static Bitmap Render(AppSettings settings)
{
    using var style = OverlayStyle.Create(settings, 1);
    var bitmap = new Bitmap(400, 80, PixelFormat.Format32bppArgb);
    using var graphics = Graphics.FromImage(bitmap);
    graphics.Clear(Color.Black);
    var frame = new OverlayFrame { CurPrimary = "Quiet light", CurSecondary = "Follow the quiet light", CurOpacity = 1 };
    OverlayRenderer.Draw(graphics, bitmap.Width, bitmap.Height, style, frame);
    return bitmap;
}

static int DiffPixels(Bitmap a, Bitmap b)
{
    int count = 0;
    for (int y=0; y<a.Height; y++)
        for (int x=0;x<a.Width;x++)
            if (a.GetPixel(x,y).ToArgb() != b.GetPixel(x,y).ToArgb()) ++count;
    return count;
}
