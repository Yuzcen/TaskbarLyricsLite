using System.Drawing;
using TaskbarLyricsLite.UI;

static Rectangle Row(int left, int right, int y = 1032, int height = 48) =>
    Rectangle.FromLTRB(left, y, right, y + height);
var bar = Row(0, 1920);
var tray = Row(1503, 1920);
var rebar = Row(55, 319); // Win11 compatibility HWND: actual UIA app buttons may extend to x=495 or farther.
int count = 0;
void Expect<T>(string name, T actual, T expected)
{
    if (!EqualityComparer<T>.Default.Equals(actual, expected))
        throw new InvalidOperationException($"{name}: expected {expected}, got {actual}.");
    count++;
}
TaskbarGap.Measurement Measure(Rectangle[]? controls, Rectangle? prev = null, bool modern = true,
    double scale = 1) => TaskbarGap.Resolve(bar, controls, (int)Math.Ceiling(140 * scale), prev, scale, modern, rebar, tray);

var left = Measure([Row(0, 99), Row(99, 495), tray]);
Expect("left-aligned taskbar", left.Gap, Row(495, 1503));
Expect("new app must shrink immediately", Measure([Row(0, 539), tray], left.Gap).Gap, Row(539, 1503));
Expect("tray extends left", Measure([Row(0, 495), Row(1471, 1920)], left.Gap).Gap, Row(495, 1471));
Expect("taskbar reordered", Measure([tray, Row(99, 495), Row(0, 143), Row(99, 143)]).Gap, left.Gap);
Expect("other row ignored", Measure([Row(0, 495), Row(500, 1500, 800), tray]).Gap, left.Gap);
Expect("clip at edges", Measure([Row(-100, 450), Row(1400, 2200)]).Gap, Row(450, 1400));
Expect("center-aligned wider left", Measure([Row(700, 1000), tray]).Gap, Row(0, 700));
Expect("widgets change usable left", Measure([Row(0, 350), Row(700, 1000), tray]).Gap, Row(1000, 1503));
Expect("near tie keeps previous side", Measure([Row(500, 995), tray], Row(0, 500)).Gap, Row(0, 500));
Expect("material difference switches side", Measure([Row(500, 970), tray], Row(0, 500)).Gap, Row(970, 1503));
Expect("tiny safe expansion stays still", Measure([Row(0, 492), tray], left.Gap).Gap, left.Gap);
Expect("tiny unsafe shift cannot stay", Measure([Row(0, 498), tray], left.Gap).Gap, Row(498, 1503));
Expect("exact minimum at 150% DPI", Measure([Row(0, 1293), tray], scale: 1.5).Gap, Row(1293, 1503));
Expect("below scaled minimum", Measure([Row(0, 1294), tray], scale: 1.5).Gap, null);

var crowded = Measure([Row(0, 1450), tray], left.Gap, modern: false);
Expect("full UIA never falls back into controls", crowded.Gap, null);
Expect("confirmed no room is not a transient UIA failure", crowded.Incomplete, false);
var unavailable = Measure(null);
Expect("Win11 partial native proxy is not a fallback", unavailable.Gap, null);
Expect("retry incomplete snapshot", unavailable.Incomplete, true);
Expect("bounded classic fallback", Measure(null, modern: false).Gap, Row(319, 1503));
Expect("missing classic left edge hides", TaskbarGap.Resolve(bar, null, 140, null, 1, false, null, tray).Gap, null);
Expect("crowded classic fallback hides", TaskbarGap.Resolve(bar, null, 140, null, 1, false, Row(0, 1480), tray).Gap, null);
Expect("legacy tray wrong row", TaskbarGap.Resolve(bar, null, 140, null, 1, false, rebar, Row(1503, 1920, 5)).Gap, null);
Expect("negative coordinates", TaskbarGap.Resolve(Row(-1920, 0), [Row(-1920, -1500), Row(-400, 0)], 140, null, 1, true, null, null).Gap, Row(-1500, -400));

var monitor = new Rectangle(0, 0, 1920, 1080);
Expect("expanded taskbar", TaskbarGap.IsExposed(bar, monitor, 1), true);
Expect("thin shell border", TaskbarGap.IsExposed(Row(-1, 1921, 1033), monitor, 1), true);
Expect("auto-hide offscreen except 2px", TaskbarGap.IsExposed(Row(0, 1920, 1078), monitor, 1), false);
Expect("collapsed thin bar", TaskbarGap.IsExposed(Row(0, 1920, 1078, 2), monitor, 1), false);
Expect("vertical bar not supported", TaskbarGap.IsExposed(new Rectangle(0,0,48,1080), monitor, 1), false);

// Property check: any returned interval must be on the taskbar, meet the minimum
// and never intersect an observed control, including after a previously valid gap changes.
var rng = new Random(1041);
Rectangle? previous = null;
for (int i = 0; i < 1500; i++)
{
    var occupied = Enumerable.Range(0, rng.Next(1, 18))
        .Select(_ => { var start = rng.Next(-100, 1900); return Row(start, start + rng.Next(1, 460)); })
        .Append(tray).ToArray();
    var gap = Measure(occupied, previous).Gap;
    if (gap is { } g && (!bar.Contains(g) || g.Width < 140 || occupied.Any(o => o.IntersectsWith(g))))
        throw new InvalidOperationException($"Collision in generated case {i}");
    previous = gap;
}
Console.WriteLine($"PASS: {count} layout regressions plus 1500 overlap checks.");
