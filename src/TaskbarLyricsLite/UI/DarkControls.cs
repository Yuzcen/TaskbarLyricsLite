using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace TaskbarLyricsLite.UI;

/// <summary>深色主题的小开关（替代系统 CheckBox，避免深色背景上对比度不一致）。</summary>
public sealed class ToggleSwitch : Control
{
    private bool _checked;
    private bool _hover;

    public event EventHandler? CheckedChanged;

    public ToggleSwitch()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.SupportsTransparentBackColor | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        Size = new Size(44, 24);
        BackColor = Color.Transparent;
        Cursor = Cursors.Hand;
        TabStop = true;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Checked
    {
        get => _checked;
        set
        {
            if (_checked == value) return;
            _checked = value;
            Invalidate();
            CheckedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        Focus();
        Checked = !Checked;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode != Keys.Space) return;
        Checked = !Checked;
        e.Handled = true;
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hover = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = false;
        Invalidate();
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var track = new Rectangle(0, 0, Width - 1, Height - 1);
        var trackColor = _checked
            ? (_hover ? Color.FromArgb(92, 154, 255) : Color.FromArgb(76, 141, 255))
            : (_hover ? Color.FromArgb(80, 80, 94) : Color.FromArgb(62, 62, 74));
        using (var path = Rounded(track, Height / 2f))
        using (var brush = new SolidBrush(trackColor))
            g.FillPath(brush, path);

        var diameter = Height - 6;
        var knobX = _checked ? Width - diameter - 3 : 3;
        using (var knob = new SolidBrush(Color.White))
            g.FillEllipse(knob, knobX, 3, diameter, diameter);

        if (Focused)
        {
            using var pen = new Pen(Color.FromArgb(170, 170, 200, 255), 1.5f);
            using var path = Rounded(new Rectangle(1, 1, Width - 3, Height - 3), (Height - 2) / 2f);
            g.DrawPath(pen, path);
        }
    }

    internal static GraphicsPath Rounded(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        var d = Math.Min(radius * 2, Math.Min(rect.Width, rect.Height));
        if (d <= 0.5f)
        {
            path.AddRectangle(rect);
            return path;
        }

        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

/// <summary>深色下拉框。</summary>
public sealed class DarkComboBox : ComboBox
{
    private static readonly Color FieldColor = Color.FromArgb(42, 42, 50);
    private static readonly Color TextColor = Color.FromArgb(240, 240, 245);

    public DarkComboBox()
    {
        DropDownStyle = ComboBoxStyle.DropDownList;
        FlatStyle = FlatStyle.Flat;
        DrawMode = DrawMode.OwnerDrawFixed;
        ItemHeight = 24;
        BackColor = FieldColor;
        ForeColor = TextColor;
        IntegralHeight = false;
        DropDownHeight = 220;
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0)
        {
            e.DrawBackground();
            return;
        }

        var selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
        var focused = (e.State & DrawItemState.ComboBoxEdit) == 0;
        var back = selected && focused ? Color.FromArgb(54, 82, 150) : FieldColor;
        using (var brush = new SolidBrush(back))
            e.Graphics.FillRectangle(brush, e.Bounds);

        var text = GetItemText(Items[e.Index]);
        TextRenderer.DrawText(
            e.Graphics, text, Font,
            new Rectangle(e.Bounds.X + 8, e.Bounds.Y, e.Bounds.Width - 8, e.Bounds.Height),
            TextColor,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
    }
}

/// <summary>颜色选择按钮：左侧色块，右侧十六进制颜色值。</summary>
public sealed class ColorButton : Control
{
    private static readonly Color FieldColor = Color.FromArgb(42, 42, 50);
    private static readonly Color HoverColor = Color.FromArgb(54, 54, 64);
    private static readonly Color TextColor = Color.FromArgb(240, 240, 245);

    private Color _swatch = Color.White;
    private bool _hover;

    public ColorButton()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.SupportsTransparentBackColor | ControlStyles.ResizeRedraw, true);
        Size = new Size(224, 28);
        BackColor = Color.Transparent;
        Cursor = Cursors.Hand;
        TabStop = true;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color SwatchColor
    {
        get => _swatch;
        set
        {
            _swatch = value;
            Invalidate();
        }
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hover = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = false;
        Invalidate();
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        Invalidate();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is Keys.Space or Keys.Enter) OnClick(EventArgs.Empty);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var bounds = new RectangleF(0, 0, Width - 1, Height - 1);
        using (var path = ToggleSwitch.Rounded(bounds, 6f))
        using (var brush = new SolidBrush(_hover ? HoverColor : FieldColor))
            g.FillPath(brush, path);

        // 色块
        var swatchRect = new Rectangle(8, (Height - 16) / 2, 40, 16);
        using (var path = ToggleSwitch.Rounded(swatchRect, 4f))
        using (var brush = new SolidBrush(_swatch))
            g.FillPath(brush, path);
        using (var pen = new Pen(Color.FromArgb(90, 255, 255, 255), 1f))
        using (var path = ToggleSwitch.Rounded(swatchRect, 4f))
            g.DrawPath(pen, path);

        var hex = $"#{_swatch.R:X2}{_swatch.G:X2}{_swatch.B:X2}";
        TextRenderer.DrawText(
            g, hex, Font, new Rectangle(58, 0, Width - 66, Height), TextColor,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix);

        if (Focused)
        {
            using var pen = new Pen(Color.FromArgb(170, 120, 165, 255), 1.5f);
            using var path = ToggleSwitch.Rounded(new RectangleF(0.75f, 0.75f, Width - 2.5f, Height - 2.5f), 6f);
            g.DrawPath(pen, path);
        }
    }
}
