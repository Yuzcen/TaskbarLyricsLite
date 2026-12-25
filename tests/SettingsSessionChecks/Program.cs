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
edit.PrimarySize = 18;
edit.AutoStart = false;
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
Check(saved.PrimaryItalic && saved.PrimaryUnderline && saved.SecondaryBold && saved.PrimarySize == 18 && saved.FontFamily == "Arial",
    "commit persisted new styles");
session.Reset();
Check(session.Dirty && !live.PrimaryItalic && !live.AutoStart, "reset restores default styles and retains startup value");
session.Revert();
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
Check(live.Alignment == TextAlignment.Right && !live.AutoAvoid && live.EffectiveAlignment == TextAlignment.Center,
    "disabled avoidance retains original stored alignment");
Console.WriteLine($"PASS: {checks} settings transaction checks.");
Directory.Delete(root, recursive: true);
