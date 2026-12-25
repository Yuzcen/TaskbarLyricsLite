using System.Drawing;

namespace TaskbarLyricsLite.UI;

/// <summary>All coordinates are physical screen pixels; all intervals are half-open.</summary>
internal static class TaskbarGap
{
    internal readonly record struct Measurement(Rectangle? Gap, string Source, bool Incomplete = false);

    internal static Measurement Resolve(Rectangle bar, IReadOnlyList<Rectangle>? controls, int minimum,
        Rectangle? previous, double scale, bool modern, Rectangle? rebar, Rectangle? tray,
        bool preferCenter = false, bool autoAvoid = true)
    {
        // The fixed-center mode intentionally ignores occupied regions, but still uses the measured
        // physical taskbar rectangle, not a hard-coded screen size.
        if (!autoAvoid) return new(bar.Width > 0 && bar.Height > 0 ? bar : null, "固定居中");
        // null = no trustworthy UIA snapshot. A measured layout with NO room is a final answer.
        if (controls != null) return new(Choose(bar, controls, minimum, previous, scale, preferCenter), "UIA");
        if (!modern && rebar.HasValue && tray.HasValue)
        {
            var gap = Legacy(bar, rebar, tray, minimum);
            if (preferCenter && gap is { } measured)
                gap = CenteredPart(bar, measured, minimum) ?? measured;
            return new(gap, "经典任务栏");
        }
        return new(null, "等待布局", Incomplete: true);
    }

    private static Rectangle? Choose(Rectangle bar, IReadOnlyList<Rectangle> occupied, int minimum,
        Rectangle? previous, double scale, bool preferCenter)
    {
        if (bar.IsEmpty || minimum <= 0) return null;
        var spans = new List<Rectangle>(occupied.Count);
        foreach (var rect in occupied)
        {
            var r = Rectangle.Intersect(bar, rect);
            if (r.Width > 0 && r.Height > 0) spans.Add(r);
        }
        if (spans.Count == 0) return null; // no observations is not an empty taskbar
        spans.Sort(static (a, b) => a.Left.CompareTo(b.Left));

        Rectangle? best = null, sameSide = null, centered = null;
        var anchor = previous is { } p ? p.Left + p.Width / 2 : (int?)null;
        void Consider(int left, int right)
        {
            if (right - left < minimum) return;
            var gap = Rectangle.FromLTRB(left, bar.Top, right, bar.Bottom);
            if (best == null || gap.Width > best.Value.Width) best = gap;
            if (anchor >= left && anchor < right) sameSide = gap;
            if (preferCenter && CenteredPart(bar, gap, minimum) is { } symmetric) centered = symmetric;
        }

        var cursor = bar.Left;
        foreach (var r in spans)
        {
            Consider(cursor, r.Left);
            cursor = Math.Max(cursor, r.Right);
        }
        Consider(cursor, bar.Right);

        // 居中是指任务栏物理中心，而不是某个非对称空档的中点。仅在没有足够宽的
        // 对称区域时，才降级为其他安全空档；之前的降级选择不能阻止恢复真正居中。
        if (centered is { } exact)
        {
            if (previous is { } oldCenter && oldCenter.Left + oldCenter.Right == bar.Left + bar.Right &&
                oldCenter.Width >= minimum && exact.Contains(oldCenter) && exact.Width - oldCenter.Width < 5 * scale)
                return oldCenter;
            return exact;
        }

        // 在居中布局的两个近似等宽空档间保留原侧。当前空档变窄时始终使用实测边界。
        if (sameSide is { } same && best is { } widest && widest.Width - same.Width <= 24 * scale)
            best = same;
        // 仅抑制已知安全的小幅扩张，绝不保留侵入按钮区域的旧边界。
        if (best is { } next && previous is { } old && next.Contains(old) && next.Width - old.Width < 5 * scale)
            return old;
        return best;
    }

    private static Rectangle? CenteredPart(Rectangle bar, Rectangle gap, int minimum)
    {
        // Twice the center preserves half-pixel centers on odd-width/negative-coordinate displays.
        var twiceCenter = bar.Left + bar.Right;
        var left = Math.Max(gap.Left, twiceCenter - gap.Right);
        var right = twiceCenter - left;
        return right - left >= minimum ? Rectangle.FromLTRB(left, bar.Top, right, bar.Bottom) : null;
    }

    // 没有 UIA 证据时，只允许用经典栏上两个真实、可见的边界之间的区域。
    // Windows 11 的 ReBarWindow32 可能比实际图标组短很多，不是安全边界。
    private static Rectangle? Legacy(Rectangle bar, Rectangle? rebar, Rectangle? tray, int minimum)
    {
        if (rebar is not { } rb || tray is not { } nt) return null;
        rb = Rectangle.Intersect(bar, rb);
        nt = Rectangle.Intersect(bar, nt);
        if (rb.Width <= 0 || rb.Height <= 0 || nt.Width <= 0 || nt.Height <= 0 ||
            nt.Left - rb.Right < minimum) return null;
        return Rectangle.FromLTRB(rb.Right, bar.Top, nt.Left, bar.Bottom);
    }

    // 自动隐藏时窗口本身仍可能是完整的 48px，仅 1–2px 真正在屏内。
    internal static bool IsExposed(Rectangle bar, Rectangle monitor, double scale)
    {
        var visible = Rectangle.Intersect(bar, monitor);
        var edge = Math.Ceiling(2 * scale); // tolerate a thin shell border outside the display
        return visible.Height >= Math.Ceiling(22 * scale) && visible.Width >= 3 * visible.Height &&
               visible.Width >= bar.Width - edge && visible.Height >= bar.Height - edge;
    }
}
