using Markdig;
using Markdig.Syntax;

namespace TaskbarLyricsLite.UI;

internal sealed class ReleaseDialog : Form
{
    private readonly Label _status = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
    private readonly DarkComboBox _versions = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "发布版本" };
    private readonly RichTextBox _notes = new()
    {
        ReadOnly = true, Multiline = true, DetectUrls = false, ScrollBars = RichTextBoxScrollBars.Vertical, Dock = DockStyle.Fill,
        BorderStyle = BorderStyle.None, BackColor = Color.FromArgb(24, 27, 32), ForeColor = Color.Gainsboro,
        AccessibleName = "更新说明"
    };
    private readonly Button _retry = new() { Text = "重新检查" };
    private readonly CancellationTokenSource _stop = new();

    internal static void Open(Form owner, PublishedRelease? update = null)
    {
        if (owner.IsDisposed || !owner.Visible) return;
        using var form = new ReleaseDialog(update);
        form.ShowDialog(owner);
    }

    internal ReleaseDialog(PublishedRelease? update = null)
    {
        Text = update == null ? "更新日志" : "发现新版本";
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = false;
        BackColor = Color.FromArgb(16, 18, 22);
        ForeColor = Color.WhiteSmoke;
        Font = new Font("Microsoft YaHei UI", 10);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        MinimumSize = new Size(460, 360);
        ClientSize = new Size(600, 490);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18, 10, 18, 14), ColumnCount = 1, RowCount = 5 };
        foreach (var h in new[] { 29, 38, 40, 0, 48 })
            layout.RowStyles.Add(h == 0 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, h));
        layout.Controls.Add(new Label { Text = $"任务栏歌词 Lite    当前版本 v{PublishedRelease.Current}",
            ForeColor = Color.Silver, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft });
        _status.Font = new Font(Font.FontFamily, 12, FontStyle.Bold);
        _status.ForeColor = Color.FromArgb(155, 182, 255);
        layout.Controls.Add(_status);
        if (update == null) layout.Controls.Add(_versions);
        else layout.Controls.Add(new Label { Text = update.Date, ForeColor = Color.Silver, Dock = DockStyle.Fill });
        var panel = new Panel { Padding = new Padding(12), Dock = DockStyle.Fill, BackColor = _notes.BackColor };
        panel.Controls.Add(_notes);
        layout.Controls.Add(panel);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 6, 0, 0) };
        var close = new Button { Text = update == null ? "关闭" : "暂不更新", DialogResult = DialogResult.Cancel };
        var open = new Button { Text = update == null ? "在 GitHub 查看" : "前往 GitHub 下载" };
        foreach (var button in new[] { close, open, _retry })
        {
            button.AutoSize = true;
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 0;
            button.BackColor = Color.FromArgb(46, 50, 62);
            button.Padding = new Padding(7, 1, 7, 1);
            actions.Controls.Add(button);
        }
        layout.Controls.Add(actions);
        Controls.Add(layout);
        CancelButton = close;
        _versions.SelectedIndexChanged += (_, _) =>
        {
            if (_versions.SelectedItem is PublishedRelease r)
                RenderNotes(r.Body);
        };
        open.Click += (_, _) =>
        {
            try { PublishedRelease.OpenPage(update ?? _versions.SelectedItem as PublishedRelease); }
            catch (Exception) { _status.Text = "无法启动浏览器，请检查默认浏览器设置"; }
        };
        if (update == null) Shown += async (_, _) => await RefreshAsync();
        else
        {
            _retry.Visible = false;
            _status.Text = $"发现新版本  {update.Tag}";
            RenderNotes(update.Body);
        }
        _retry.Click += async (_, _) => await RefreshAsync(true);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = 1;
        Native.DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
    }

    // WebView2 不可用时也按 Markdown 块排版，不把远端内容作为 RTF 执行。
    private void RenderNotes(string body)
    {
        _notes.Clear();
        using var heading = new Font(Font.FontFamily, 12, FontStyle.Bold);
        using var code = new Font(FontFamily.GenericMonospace, Font.Size);
        foreach (var block in Markdown.Parse(body).Descendants<LeafBlock>())
        {
            var title = block is HeadingBlock;
            string text = block is CodeBlock snippet ? snippet.Lines.ToString() :
                Markdown.ToPlainText(body[block.Span.Start..(block.Span.End + 1)]).Trim();
            if (block.Parent is ListItemBlock item)
                text = (item.Parent is ListBlock { IsOrdered: true } ? $"{item.Order}. " : "•  ") + text;
            if (title && _notes.TextLength > 0) _notes.AppendText("\n");
            _notes.SelectionFont = title ? heading : block is CodeBlock ? code : Font;
            _notes.SelectionColor = title ? Color.WhiteSmoke : Color.Gainsboro;
            _notes.AppendText(text + "\n");
        }
        _notes.Select(0, 0);
        _notes.ScrollToCaret();
    }

    private void ShowHistory(ReleaseCache.Snapshot data)
    {
        var list = data.Items;
        var selected = _versions.SelectedItem as PublishedRelease;
        _versions.Items.Clear();
        _notes.Clear();
        if (list.Length == 0) { _status.Text = data.Error ?? "暂未找到正式版"; return; }
        _versions.Items.AddRange(list);
        _versions.SelectedIndex = Math.Max(0, Array.FindIndex(list, r => r.Tag == selected?.Tag));
        _status.Text = data.Error != null ? "暂时无法刷新，正在显示缓存" : list[0].Status(PublishedRelease.Current);
    }

    private async Task RefreshAsync(bool refresh = false)
    {
        _retry.Enabled = false;
        _status.Text = "正在查询 GitHub 正式版…";
        var token = _stop.Token;
        try
        {
            var cache = ReleaseCache.Shared;
            var old = cache.Cached;
            if (old.Items.Length != 0) ShowHistory(old);
            var fresh = await cache.HistoryAsync(refresh).WaitAsync(token);
            if (!token.IsCancellationRequested && (old.Items.Length == 0 || fresh != old)) ShowHistory(fresh);
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            _status.Text = PublishedRelease.ErrorText(ex);
        }
        finally { if (!token.IsCancellationRequested) _retry.Enabled = true; }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_stop.IsCancellationRequested) { _stop.Cancel(); _stop.Dispose(); }
        base.Dispose(disposing);
    }
}
