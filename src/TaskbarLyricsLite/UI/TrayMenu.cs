using System.Drawing.Drawing2D;

namespace TaskbarLyricsLite.UI;

internal sealed class TrayMenu : ContextMenuStrip
{
    // Match the settings page's select popover, including its hover and checked colors.
    private static readonly Color Surface = Color.FromArgb(37, 45, 56);
    private static readonly Color Border = Color.FromArgb(83, 98, 119);
    private static readonly Color TextColor = Color.FromArgb(220, 228, 239);
    private static readonly Color MutedText = Color.FromArgb(165, 177, 193);
    private static readonly Color ActiveText = Color.FromArgb(241, 245, 255);
    private static readonly Color Accent = Color.FromArgb(155, 182, 255);
    private static readonly Color Divider = Color.FromArgb(60, 72, 89);
    private static readonly Color HoverStart = Color.FromArgb(60, 73, 92);
    private static readonly Color HoverEnd = Color.FromArgb(52, 65, 83);
    private static readonly Color CheckedStart = Color.FromArgb(66, 95, 141);
    private static readonly Color CheckedEnd = Color.FromArgb(53, 76, 117);
    private static readonly Color Pressed = Color.FromArgb(44, 55, 72);
    private const int MenuWidth = 320;
    private const int CornerRadius = 8;
    private const int RowInset = 6;
    private const int TextInset = 16;
    private int _layoutDpi;
    private bool _usesNativeCorners;

    public TrayMenu()
    {
        ShowImageMargin = false;
        ShowCheckMargin = false;
        Font = new Font("Microsoft YaHei UI", 9.5f);
        BackColor = Surface;
        ForeColor = TextColor;
        Renderer = new TrayMenuRenderer();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        const int DWMWA_BORDER_COLOR = 34;
        int rounded = 2; // DWMWCP_ROUND
        int noSystemBorder = unchecked((int)0xFFFFFFFE);
        _usesNativeCorners = Native.DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref rounded, sizeof(int)) == 0;
        Native.DwmSetWindowAttribute(Handle, DWMWA_BORDER_COLOR, ref noSystemBorder, sizeof(int));
        UpdateCornerRegion();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        UpdateCornerRegion();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        if (_layoutDpi != DeviceDpi)
        {
            _layoutDpi = DeviceDpi;
            SuspendLayout();
            MinimumSize = MaximumSize = new Size(Scale(MenuWidth), 0);
            foreach (ToolStripItem item in Items) SizeItem(item);
            ResumeLayout(false);
        }
        base.OnLayout(e);
    }

    protected override void OnItemAdded(ToolStripItemEventArgs e)
    {
        if (e.Item is { } item) SizeItem(item);
        base.OnItemAdded(e);
    }

    private void SizeItem(ToolStripItem item)
    {
        item.AutoSize = false;
        item.Size = new Size(Scale(MenuWidth), Scale(item is ToolStripSeparator ? 9 : 31));
    }

    private void UpdateCornerRegion()
    {
        if (!IsHandleCreated || _usesNativeCorners || Width <= 0 || Height <= 0) return;
        using var path = ToggleSwitch.Rounded(ClientRectangle, Scale(CornerRadius));
        var previous = Region;
        Region = new Region(path);
        previous?.Dispose();
    }

    private int Scale(int pixels) => LogicalToDeviceUnits(pixels);

    private sealed class TrayMenuRenderer : ToolStripRenderer
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            using var fill = new SolidBrush(Surface);
            e.Graphics.FillRectangle(fill, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            if (e.ToolStrip is not TrayMenu menu) return;
            var bounds = new RectangleF(.5f, .5f, menu.Width - 1f, menu.Height - 1f);
            using var path = ToggleSwitch.Rounded(bounds, menu.Scale(CornerRadius));
            using var pen = new Pen(Border);
            var smoothing = e.Graphics.SmoothingMode;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.DrawPath(pen, path);
            e.Graphics.SmoothingMode = smoothing;
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Enabled || e.ToolStrip is not TrayMenu menu) return;
            bool isChecked = e.Item is ToolStripMenuItem { Checked: true };
            var smoothing = e.Graphics.SmoothingMode;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

            if (e.Item.Selected || e.Item.Pressed)
            {
                var inset = menu.Scale(RowInset);
                var row = new Rectangle(inset, menu.Scale(1), e.Item.Width - inset * 2, e.Item.Height - menu.Scale(2));
                using var path = ToggleSwitch.Rounded(row, menu.Scale(5));
                using Brush fill = e.Item.Pressed ? new SolidBrush(Pressed) :
                    new LinearGradientBrush(row, isChecked ? CheckedStart : HoverStart,
                        isChecked ? CheckedEnd : HoverEnd, 12f);
                e.Graphics.FillPath(fill, path);
            }

            if (isChecked)
            {
                float x = e.Item.Width - menu.Scale(28);
                float y = e.Item.Height / 2f;
                using var pen = new Pen(e.Item.Selected ? ActiveText : Accent, menu.Scale(1) * 1.6f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                    LineJoin = LineJoin.Round,
                };
                e.Graphics.DrawLines(pen, [
                    new PointF(x, y),
                    new PointF(x + menu.Scale(3), y + menu.Scale(3)),
                    new PointF(x + menu.Scale(9), y - menu.Scale(3)),
                ]);
            }
            e.Graphics.SmoothingMode = smoothing;
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            if (e.ToolStrip is not TrayMenu menu) return;
            var rightInset = e.Item.Enabled ? 38 : TextInset;
            var bounds = new Rectangle(menu.Scale(TextInset), 0, e.Item.Width - menu.Scale(TextInset + rightInset), e.Item.Height);
            var color = !e.Item.Enabled ? MutedText : e.Item.Selected ? ActiveText : TextColor;
            var flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.PreserveGraphicsClipping |
                (e.TextFormat & TextFormatFlags.HidePrefix);
            TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, bounds, color, flags);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            if (e.ToolStrip is not TrayMenu menu) return;
            using var pen = new Pen(Divider);
            var inset = menu.Scale(13);
            e.Graphics.DrawLine(pen, inset, e.Item.Height / 2, e.Item.Width - inset, e.Item.Height / 2);
        }
    }
}
