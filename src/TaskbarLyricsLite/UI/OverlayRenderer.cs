using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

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
    public float PadDip { get; init; } = 14f;
    public float SlideDip { get; init; } = 9f;

    public static OverlayStyle Create(AppSettings settings, float scale)
    {
        // Settings store points at 96 DPI. Convert to physical pixels once; a Point font
        // with a pre-scaled size would be scaled again by a high-DPI Graphics surface.
        const float pointToDip = 96f / 72f;
        var primaryFont = CreateFont(settings.FontFamily, settings.PrimarySize * pointToDip * scale,
            ComposeFontStyle(settings.PrimaryBold, settings.PrimaryItalic, settings.PrimaryUnderline));
        var secondaryFont = CreateFont(settings.FontFamily, settings.SecondarySize * pointToDip * scale,
            ComposeFontStyle(settings.SecondaryBold, settings.SecondaryItalic, settings.SecondaryUnderline));

        return new OverlayStyle
        {
            PrimaryFont = primaryFont,
            SecondaryFont = secondaryFont,
            PrimaryColor = ColorUtil.Parse(settings.PrimaryColor, Color.White),
            SecondaryColor = ColorUtil.Parse(settings.SecondaryColor, Color.White),
            SecondaryOpacity = settings.SecondaryOpacity / 100.0,
            Alignment = settings.EffectiveAlignment,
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

    public static void Draw(Graphics g, float width, float height, OverlayStyle style, in OverlayFrame frame, bool preview = false)
    {
        var saved = g.Save();
        g.PageUnit = GraphicsUnit.Pixel;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = preview ? TextRenderingHint.AntiAliasGridFit : TextRenderingHint.AntiAlias;

        var pad = style.PadDip * style.Scale;
        var avail = Math.Max(10f, width - pad * 2);

        if (frame.PrevOpacity > 0.004f)
            DrawPair(g, height, pad, avail, style, frame.PrevPrimary, frame.PrevSecondary, frame.PrevOpacity, frame.PrevOffsetX, 0);

        if (frame.CurOpacity > 0.004f)
            DrawPair(g, height, pad, avail, style, frame.CurPrimary, frame.CurSecondary, frame.CurOpacity, frame.CurOffsetX, frame.CurAgeSec);

        g.Restore(saved);
    }

    private static void DrawPair(
        Graphics g, float height, float pad, float avail, OverlayStyle style,
        string primary, string secondary, float opacity, float offsetX, double ageSec)
    {
        var primaryHeight = style.PrimaryFont.GetHeight(g);
        var hasSecondary = !string.IsNullOrEmpty(secondary);
        var secondaryHeight = hasSecondary ? style.SecondaryFont.GetHeight(g) : 0f;

        var total = primaryHeight + secondaryHeight;
        var top = (height - total) / 2f - 1.5f * style.Scale;

        DrawLine(g, primary, style.PrimaryFont, style.PrimaryColor, 255, pad, avail, top, primaryHeight, opacity, offsetX, ageSec, style);
        if (hasSecondary)
        {
            DrawLine(g, secondary, style.SecondaryFont, style.SecondaryColor,
                (int)Math.Round(255 * style.SecondaryOpacity), pad, avail, top + primaryHeight, secondaryHeight,
                opacity, offsetX, ageSec, style);
        }
    }

    private static void DrawLine(
        Graphics g, string text, Font font, Color color, int baseAlpha,
        float pad, float avail, float top, float lineHeight,
        float opacity, float offsetX, double ageSec, OverlayStyle style)
    {
        if (string.IsNullOrEmpty(text)) return;

        var textWidth = MeasureWidth(g, text, font);
        float x;
        if (textWidth <= avail)
        {
            x = style.Alignment switch
            {
                TextAlignment.Left => pad,
                TextAlignment.Right => pad + (avail - textWidth),
                _ => pad + (avail - textWidth) / 2f,
            };
        }
        else
        {
            x = pad - MarqueeShift(textWidth, avail, ageSec, style);
        }

        var alpha = (int)Math.Clamp(baseAlpha * opacity, 0, 255);
        if (alpha <= 0) return;

        using var brush = new SolidBrush(Color.FromArgb(alpha, color.R, color.G, color.B));
        g.SetClip(new RectangleF(pad, top, avail, lineHeight), CombineMode.Replace);
        g.DrawString(text, font, brush, x + offsetX, top, Typographic);
        g.SetClip(new RectangleF(0, 0, 1e6f, 1e6f), CombineMode.Replace);
    }

    public static float MeasureWidth(Graphics g, string text, Font font)
        => g.MeasureString(text, font, int.MaxValue, Typographic).Width;

    /// <summary>当前内容是否有任意一行超出可用宽度（需要持续刷新做滚动）。</summary>
    public static bool HasOverflow(Graphics g, OverlayStyle style, float width, string primary, string secondary)
    {
        var pad = style.PadDip * style.Scale;
        var avail = Math.Max(10f, width - pad * 2);
        if (!string.IsNullOrEmpty(primary) && MeasureWidth(g, primary, style.PrimaryFont) > avail) return true;
        if (!string.IsNullOrEmpty(secondary) && MeasureWidth(g, secondary, style.SecondaryFont) > avail) return true;
        return false;
    }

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
