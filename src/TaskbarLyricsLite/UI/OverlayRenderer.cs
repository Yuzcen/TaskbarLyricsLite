using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;

namespace TaskbarLyricsLite.UI;

/// <summary>按当前设置与 DPI 缩放生成的绘制样式。</summary>
public sealed class OverlayStyle : IDisposable
{
    public required Font PrimaryFont { get; init; }
    public required Font SecondaryFont { get; init; }
    public Color PrimaryColor { get; init; }
    public Color SecondaryColor { get; init; }
    public double SecondaryOpacity { get; init; }
    public TextAlignment Alignment { get; init; }
    public float Scale { get; init; }
    internal bool ShowCover { get; init; }
    internal float OffsetX { get; init; }
    internal float OffsetY { get; init; }
    internal float LineSpacing { get; init; }
    internal float LetterSpacing { get; init; }
    // 正在切换的两对歌词。长句滚动时不再逐帧拆分、测量每个字。
    private readonly OverlayRenderer.TextRun?[] _runs = new OverlayRenderer.TextRun?[4];
    private int _nextRun;

    internal OverlayRenderer.TextRun Measure(Graphics g, string text, Font font)
    {
        foreach (var run in _runs)
            if (run != null && run.Font == font && run.Text == text) return run;
        var next = new OverlayRenderer.TextRun(g, text, font, LetterSpacing);
        _runs[_nextRun] = next;
        _nextRun = (_nextRun + 1) % _runs.Length;
        return next;
    }
    public float PadDip { get; init; } = 14f;
    public float SlideDip { get; init; } = 9f;

    public static OverlayStyle Create(AppSettings settings, float scale)
    {
        // Settings store points at 96 DPI. Convert to physical pixels once; a Point font
        // with a pre-scaled size would be scaled again by a high-DPI Graphics surface.
        const float pointToDip = 96f / 72f;
        var primaryFont = CreateFont(settings.FontFamily, settings.PrimarySize * pointToDip * scale,
            ComposeFontStyle(settings.PrimaryBold, settings.PrimaryItalic, settings.PrimaryUnderline));
        var secondaryFont = CreateFont(settings.SecondaryFontFamily, settings.SecondarySize * pointToDip * scale,
            ComposeFontStyle(settings.SecondaryBold, settings.SecondaryItalic, settings.SecondaryUnderline));

        return new OverlayStyle
        {
            PrimaryFont = primaryFont,
            SecondaryFont = secondaryFont,
            PrimaryColor = ColorUtil.Parse(settings.PrimaryColor, Color.White),
            SecondaryColor = ColorUtil.Parse(settings.SecondaryColor, Color.White),
            SecondaryOpacity = settings.SecondaryOpacity / 100.0,
            Alignment = settings.EffectiveAlignment,
            ShowCover = settings.EffectiveCover,
            OffsetX = settings.HorizontalOffset * scale,
            OffsetY = settings.VerticalOffset * scale,
            LineSpacing = settings.LineSpacing * scale,
            LetterSpacing = settings.LetterSpacing * scale,
            Scale = scale,
        };
    }

    public static FontStyle ComposeFontStyle(bool bold, bool italic, bool underline)
        => (bold ? FontStyle.Bold : FontStyle.Regular) |
           (italic ? FontStyle.Italic : FontStyle.Regular) |
           (underline ? FontStyle.Underline : FontStyle.Regular);

    private static Font CreateFont(string requested, float physicalSize, FontStyle style)
    {
        // Some installed families lack one or more faces; retain the requested
        // typography by trying a capable UI family rather than losing B/I/U.
        foreach (var name in new[] { requested, "Microsoft YaHei UI", "Segoe UI", "Arial" }.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                using var family = new FontFamily(name);
                return new Font(family, physicalSize, style, GraphicsUnit.Pixel);
            }
            catch (ArgumentException)
            {
                // The family/face is unavailable; continue with a safe fallback.
            }
        }

        return new Font(FontFamily.GenericSansSerif, physicalSize, style, GraphicsUnit.Pixel);
    }

    public void Dispose()
    {
        PrimaryFont.Dispose();
        SecondaryFont.Dispose();
    }
}

public struct OverlayFrame
{
    public string PrevPrimary;
    public string PrevSecondary;
    public string CurPrimary;
    public string CurSecondary;
    public float PrevOpacity;
    public float CurOpacity;
    public float PrevOffsetX;
    public float CurOffsetX;
    /// <summary>当前内容已经显示的秒数，用于长句滚动。</summary>
    public double CurAgeSec;
    public Bitmap? Cover;
}

/// <summary>
/// 双行歌词绘制：主歌词在上，译文/下一句在下；支持左右/居中对齐、超长句往返滚动、切行滑动淡入淡出。
/// 任务栏覆盖层与设置窗口的预览共用这套绘制逻辑。
/// </summary>
public static class OverlayRenderer
{
    private static readonly StringFormat Typographic = CreateFormat();

    private static StringFormat CreateFormat()
    {
        var format = (StringFormat)StringFormat.GenericTypographic.Clone();
        format.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.NoClip | StringFormatFlags.MeasureTrailingSpaces;
        format.Trimming = StringTrimming.None;
        return format;
    }

    internal sealed class TextRun
    {
        internal readonly Font Font;
        internal readonly string Text;
        internal readonly float Width;
        private readonly (string Text, float X, float Width)[]? _elements;

        internal TextRun(Graphics g, string text, Font font, float spacing)
        {
            Font = font;
            Text = text;
            if (text.Length == 0) return;
            if (spacing == 0)
            {
                Width = MeasureWidth(g, text, font);
                return;
            }

            // 按字素簇排版，保留代理对、组合附标和含连接符的表情。
            var boundaries = StringInfo.ParseCombiningCharacters(text);
            _elements = new (string, float, float)[boundaries.Length];
            for (var i = 0; i < boundaries.Length; i++)
            {
                var end = i + 1 < boundaries.Length ? boundaries[i + 1] : text.Length;
                var element = text[boundaries[i]..end];
                var w = MeasureWidth(g, element, font);
                _elements[i] = (element, Width, w);
                Width += i + 1 < boundaries.Length ? Math.Max(0, w + spacing) : w;
            }
        }

        internal void Draw(Graphics g, Brush brush, float x, float y, float available)
        {
            if (_elements == null)
            {
                g.DrawString(Text, Font, brush, x, y, Typographic);
                return;
            }
            foreach (var element in _elements)
            {
                var start = x + element.X;
                if (start > available + Font.Size) break;
                if (start + element.Width >= -Font.Size)
                    g.DrawString(element.Text, Font, brush, start, y, Typographic);
            }
        }
    }

    internal readonly record struct Layout(RectangleF Cover, RectangleF Text, float Fit, float SecondTop,
        TextRun Primary, TextRun Secondary)
    {
        public bool Overflow => Math.Max(Primary.Width, Secondary.Width) * Fit > Text.Width + 0.01f;
    }

    internal static Layout Measure(Graphics g, float width, float height, OverlayStyle style,
        string primary, string secondary, bool hasCover)
    {
        var main = style.Measure(g, primary ?? "", style.PrimaryFont);
        var sub = style.Measure(g, secondary ?? "", style.SecondaryFont);
        var mainHeight = main.Font.GetHeight(96f);
        var secondTop = mainHeight + style.LineSpacing;
        var naturalHeight = sub.Text.Length == 0 ? mainHeight : secondTop + sub.Font.GetHeight(96f);
        // 字号过大时等比收进任务栏，单行不留第二行的行距。
        var fit = Math.Min(1f, height / naturalHeight);
        var textHeight = naturalHeight * fit;
        var pad = Math.Min(style.PadDip * style.Scale, width / 8f);
        var available = width - 2 * pad;
        var side = Math.Min(36 * style.Scale, height - 8 * style.Scale);
        var gap = 8 * style.Scale;
        if (!style.ShowCover || !hasCover || side < 14 * style.Scale || available - side - gap < 64 * style.Scale)
            side = gap = 0;
        var textWidth = Math.Min(available - side - gap, Math.Max(main.Width, sub.Width) * fit);
        var groupWidth = textWidth + side + gap;
        var groupHeight = Math.Max(textHeight, side);
        var anchor = style.Alignment switch
        {
            TextAlignment.Left => pad,
            TextAlignment.Right => width - pad - groupWidth,
            _ => (width - groupWidth) / 2f,
        };
        var left = Math.Clamp(anchor + style.OffsetX, 0, Math.Max(0, width - groupWidth));
        var top = Math.Clamp((height - groupHeight) / 2f + style.OffsetY, 0, Math.Max(0, height - groupHeight));
        var right = style.Alignment == TextAlignment.Right;
        // 封面固定在对齐侧的外缘，切行、长句滚动都不会带着封面左右跳。
        var cover = side > 0 ? new RectangleF(right ? left + textWidth + gap : left,
            top + (groupHeight - side) / 2f, side, side) : RectangleF.Empty;
        var textTop = Math.Clamp(top + (groupHeight - textHeight) / 2f - 1.5f * style.Scale, 0, Math.Max(0, height - textHeight));
        var text = new RectangleF(right ? left : left + side + gap, textTop, textWidth, textHeight);
        return new Layout(cover, text, fit, secondTop, main, sub);
    }

    public static void Draw(Graphics g, float width, float height, OverlayStyle style, in OverlayFrame frame, bool preview = false)
    {
        if (width <= 0 || height <= 0) return;
        var saved = g.Save();
        try
        {
            g.PageUnit = GraphicsUnit.Pixel;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = preview ? TextRenderingHint.AntiAliasGridFit : TextRenderingHint.AntiAlias;
            g.SetClip(new RectangleF(0, 0, width, height), CombineMode.Intersect);
            var current = Measure(g, width, height, style, frame.CurPrimary, frame.CurSecondary, frame.Cover != null);
            if (!current.Cover.IsEmpty)
            {
                var clip = g.Save();
                using var path = ToggleSwitch.Rounded(current.Cover, 4 * style.Scale);
                g.SetClip(path, CombineMode.Intersect);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(frame.Cover!, current.Cover);
                g.Restore(clip);
                // 大偏移触发边界限位时，上一句与当前句的起点可能不同。
                g.ExcludeClip(Rectangle.Ceiling(current.Cover));
            }

            if (frame.PrevOpacity > 0.004f)
            {
                var previous = Measure(g, width, height, style, frame.PrevPrimary, frame.PrevSecondary, frame.Cover != null);
                DrawPair(g, previous, style, frame.PrevOpacity, frame.PrevOffsetX, 0);
            }
            if (frame.CurOpacity > 0.004f)
                DrawPair(g, current, style, frame.CurOpacity, frame.CurOffsetX, frame.CurAgeSec);
        }
        finally { g.Restore(saved); }
    }

    private static void DrawPair(Graphics g, Layout layout, OverlayStyle style, float opacity, float slide, double age)
    {
        if (layout.Text.Width <= 0) return;
        var saved = g.Save();
        g.TranslateTransform(layout.Text.Left, layout.Text.Top);
        g.ScaleTransform(layout.Fit, layout.Fit);
        var available = layout.Text.Width / layout.Fit;
        var extra = layout.Overflow ? 0 : 4 * style.Scale / layout.Fit;
        g.SetClip(new RectangleF(-extra, -1, available + extra * 2, layout.Text.Height / layout.Fit + 2), CombineMode.Intersect);
        DrawLine(layout.Primary, 0, style.PrimaryColor, 1);
        DrawLine(layout.Secondary, layout.SecondTop, style.SecondaryColor, style.SecondaryOpacity);
        g.Restore(saved);

        void DrawLine(TextRun run, float top, Color color, double strength)
        {
            var alpha = (int)Math.Clamp(255 * opacity * strength, 0, 255);
            if (run.Text.Length == 0 || alpha <= 0) return;
            var spare = available - run.Width;
            var x = spare < 0 ? -MarqueeShift(run.Width, available, age, style) :
                style.Alignment switch { TextAlignment.Right => spare, TextAlignment.Center => spare / 2, _ => 0 };
            using var brush = new SolidBrush(Color.FromArgb(alpha, color));
            run.Draw(g, brush, x + slide / layout.Fit, top, available);
        }
    }

    public static float MeasureWidth(Graphics g, string text, Font font)
        => g.MeasureString(text, font, int.MaxValue, Typographic).Width;

    private static float MarqueeShift(float textWidth, float avail, double ageSec, OverlayStyle style)
    {
        var overflow = textWidth - avail;
        if (overflow <= 0) return 0;
        var speed = 36f * style.Scale; // 像素/秒
        const double startHold = 1.4;
        const double endHold = 1.2;
        var scroll = overflow / speed;
        var cycle = startHold + scroll + endHold;
        if (ageSec <= startHold) return 0;
        var t = ageSec % cycle;
        if (t < startHold) return 0;
        if (t < startHold + scroll) return (float)((t - startHold) * speed);
        return overflow;
    }
}
