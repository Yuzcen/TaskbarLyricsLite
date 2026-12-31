using System.Drawing;
using TaskbarLyricsLite;
using TaskbarLyricsLite.UI;

var checks = 0;
void Check(bool condition, string label)
{
    if (!condition) throw new InvalidOperationException(label);
    ++checks;
}
var root = Path.Combine(Path.GetTempPath(), "TaskbarLyricsSettingsSessionTests_" + Guid.NewGuid().ToString("N"));
AppPaths.ConfigureIsolation(root);
var initial = new AppSettings { AutoAvoid = false, Alignment = TextAlignment.Right, AutoStart = true };
Check(SettingsStore.TrySave(initial, out _), "initial persisted configuration");
var live = initial.Clone();
int liveCalls = 0, saveCalls = 0;
bool fail = false;
var session = new SettingsEditSession(initial, s => { live = s; liveCalls++; }, s =>
{
    saveCalls++;
    if (fail) return "disk failure";
    return SettingsStore.TrySave(s, out var error) ? null : error;
});
var edit = session.Draft.Clone();
edit.PrimaryItalic = true;
edit.PrimaryUnderline = true;
edit.SecondaryBold = true;
edit.FontFamily = "Arial";
edit.SecondaryFontFamily = "Segoe UI";
edit.LineSpacing = 3;
edit.LetterSpacing = 1.5f;
edit.HorizontalOffset = 18;
edit.VerticalOffset = -2;
edit.ManualAlignment = TextAlignment.Left;
edit.ShowCover = false;
edit.PrimarySize = 18;
edit.AutoStart = false;
edit.AutoCheckUpdates = false;
session.Preview(edit);
Check(session.Dirty && live.PrimaryItalic && live.PrimaryUnderline && live.SecondaryBold && live.PrimarySize == 18,
    "preview reaches actual runtime callback");
Check(!SettingsStore.Load().PrimaryItalic && SettingsStore.Load().AutoStart && saveCalls == 0, "preview never persists");
session.Preview(edit);
Check(liveCalls == 1, "duplicate preview no redundant runtime work");
fail = true;
Check(session.Commit(edit) == "disk failure" && session.Dirty && session.Baseline.AutoStart,
    "failed save preserves confirmed baseline and dirty state");
Check(SettingsStore.Load().AutoStart && !SettingsStore.Load().PrimaryItalic, "failed save does not replace disk baseline");
fail = false;
Check(session.Commit(edit) == null && !session.Dirty && !session.Baseline.AutoStart, "successful commit advances baseline");
var saved = SettingsStore.Load();
Check(!saved.AutoCheckUpdates, "explicit update opt-out persisted");
Check(saved is { SecondaryFontFamily: "Segoe UI", HorizontalOffset: 18, VerticalOffset: -2, LineSpacing: 3,
    LetterSpacing: 1.5f, ShowCover: false, EffectiveAlignment: TextAlignment.Left }, "saved independent layout and spacing");
Check(saved.PrimaryItalic && saved.PrimaryUnderline && saved.SecondaryBold && saved.PrimarySize == 18 && saved.FontFamily == "Arial",
    "commit persisted new styles");
session.Reset();
Check(live is { VerticalOffset: 0, HorizontalOffset: 0, LetterSpacing: 0, LineSpacing: 0, EffectiveCover: false,
    ShowCover: true, ManualAlignment: TextAlignment.Center }, "layout reset");
Check(live.AutoCheckUpdates, "reset enables update checks");
Check(session.Dirty && !live.PrimaryItalic && !live.AutoStart, "reset restores default styles and retains startup value");
session.Revert();
Check(SettingsEditSession.Same(live, saved), "revert restores both fonts, offsets, spacing and cover");
Check(!session.Dirty && live.PrimaryItalic && live.PrimarySize == 18, "revert restores exact baseline");
edit = session.Draft.Clone(); edit.PrimarySize = 22; edit.ShowLyrics = false;
session.Preview(edit);
Check(session.External(s => s.AutoStart = true) == null && session.Dirty, "external tray command preserves pending edits");
Check(live.AutoStart && live.PrimarySize == 22 && !live.ShowLyrics, "external update applies to live draft");
saved = SettingsStore.Load();
Check(saved.AutoStart && saved.PrimarySize == 18 && saved.ShowLyrics, "external action saves only requested field");
Check(session.External(s => s.ShowLyrics = false) == null && !session.Baseline.ShowLyrics && !live.ShowLyrics,
    "same-field tray action applies identical intended value to baseline and draft");
session.Revert();
Check(!session.Dirty && !live.ShowLyrics && live.AutoStart && live.PrimarySize == 18,
    "revert preserves externally confirmed actions");
fail = true;
Check(session.External(s => s.AutoStart = false) != null && live.AutoStart && session.Baseline.AutoStart,
    "external failure leaves committed and live state untouched");
var normalized = session.Draft.Clone(); normalized.PrimarySize = 100; normalized.SecondaryOpacity = 3;
session.Preview(normalized);
Check(live.PrimarySize == 30 && live.SecondaryOpacity == 10, "native normalization clamps invalid values");
session.Revert();
Check(live.Alignment == TextAlignment.Right && !live.AutoAvoid && live.EffectiveAlignment == TextAlignment.Left,
    "disabled avoidance uses separate manual alignment");
// A captioned maximized window has a hidden resize frame outside its monitor work area.
foreach (var dpi in new[] { 96, 120, 144, 168, 192 })
{
    Check(SettingsWindowChromeGeometry.ResizeGrip(dpi) == dpi / 24, $"resize grip at {dpi} DPI");
    var edge = dpi / 12;
    foreach (var monitorOrigin in new[] { new Point(0, 0), new Point(-2560, 120), new Point(1920, -1080) })
    foreach (var taskbar in new[] { "bottom", "top", "left", "right" })
    {
        var monitor = new Rectangle(monitorOrigin.X, monitorOrigin.Y, 1920, 1080);
        var work = taskbar switch
        {
            "bottom" => new Rectangle(monitor.Left, monitor.Top, monitor.Width, monitor.Height - 48),
            "top" => new Rectangle(monitor.Left, monitor.Top + 48, monitor.Width, monitor.Height - 48),
            "left" => new Rectangle(monitor.Left + 48, monitor.Top, monitor.Width - 48, monitor.Height),
            _ => new Rectangle(monitor.Left, monitor.Top, monitor.Width - 48, monitor.Height)
        };
        var proposed = Rectangle.Inflate(work, edge, edge);
        Check(SettingsWindowChromeGeometry.MaximizedClient(proposed, work) == work,
            $"maximized client at {dpi} DPI / {monitorOrigin} / {taskbar}");
        Check(SettingsWindowChromeGeometry.MaximizedClient(work, work) == work, "already-correct maximized client");
    }
}
var offMonitor = new Rectangle(-1000, -1000, 400, 300);
Check(SettingsWindowChromeGeometry.MaximizedClient(offMonitor, new Rectangle(0, 0, 1920, 1032)) == offMonitor,
    "safe fallback if proposed monitor work area does not intersect");
Console.WriteLine($"PASS: {checks} settings transaction and window chrome geometry checks.");
Directory.Delete(root, recursive: true);
