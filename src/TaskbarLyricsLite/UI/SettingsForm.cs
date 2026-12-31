using System.Drawing.Text;
using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace TaskbarLyricsLite.UI;

/// <summary>设置窗口（深色主题）：所有改动即时生效并写入配置。</summary>
public sealed class SettingsForm : Form
{
    private static readonly Color TextColor = Color.FromArgb(238, 238, 244);
    private static readonly Color LabelColor = Color.FromArgb(203, 203, 214);
    private static readonly Color AccentColor = Color.FromArgb(122, 167, 255);
    private static readonly Color FieldColor = Color.FromArgb(42, 42, 50);

    internal static string[] FontChoices()
    {
        var common = new[] { "Microsoft YaHei UI", "Microsoft YaHei", "DengXian", "SimHei", "SimSun", "KaiTi", "Segoe UI", "Arial" };
        try
        {
            using var installed = new InstalledFontCollection();
            // Keep familiar choices first, then installed family names; the current value is always preserved.
            return common.Concat(installed.Families.Select(f => f.Name).OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (Exception ex)
        {
            Log.Warn("无法枚举系统字体: " + ex.Message);
            return common;
        }
    }

    private AppSettings _settings;
    private bool _suppress;

    private readonly PreviewPanel _preview;
    private readonly ToggleSwitch _tglShow = new();
    private readonly ToggleSwitch _tglTitle = new();
    private readonly ToggleSwitch _tglAnim = new();
    private readonly ToggleSwitch _tglAvoid = new();
    private readonly ToggleSwitch _tglCover = new();
    private readonly ToggleSwitch _tglBoldP = new();
    private readonly ToggleSwitch _tglBoldS = new();
    private readonly ToggleSwitch _tglItalicP = new();
    private readonly ToggleSwitch _tglItalicS = new();
    private readonly ToggleSwitch _tglUnderlineP = new();
    private readonly ToggleSwitch _tglUnderlineS = new();
    internal event Action? ManualCheckStarted;
    private readonly ToggleSwitch _tglAutoCheck = new();
    private readonly ToggleSwitch _tglAutoStart = new();
    private readonly ToggleSwitch _tglFullscreen = new();

    private readonly DarkComboBox _cmbSecondary = new();
    private readonly DarkComboBox _cmbFont = new();
    private readonly DarkComboBox _cmbSubFont = new();
    private readonly DarkComboBox _cmbAlign = new();

    private readonly NumericUpDown _numSizeP;
    private readonly NumericUpDown _numSizeS;
    private readonly NumericUpDown _numOpacity;
    private readonly NumericUpDown _numOffset;
    private readonly NumericUpDown _numX, _numY, _numLine, _numLetter;

    private readonly ColorButton _btnColorP = new();
    private readonly ColorButton _btnColorS = new();
    private readonly ToolTip _tooltip = new();

    private Color _primaryColor = Color.White;
    private Color _secondaryColor = Color.White;

    /// <summary>用户在界面上修改了设置（已做范围修正）。</summary>
    public event Action<AppSettings>? SettingsChanged;

    public SettingsForm(AppSettings settings)
    {
        _settings = settings.Clone();

        Text = "任务栏歌词 Lite · 设置";
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = true;
        KeyPreview = true;
        BackColor = Color.FromArgb(27, 27, 32);
        ForeColor = TextColor;
        Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Regular, GraphicsUnit.Point);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        ClientSize = new Size(520, 790);
        AutoScroll = true;
        DoubleBuffered = true;

        try
        {
            using var iconStream = typeof(SettingsForm).Assembly.GetManifestResourceStream("TaskbarLyricsLite.app.ico");
            if (iconStream != null) Icon = new Icon(iconStream);
        }
        catch
        {
            // 忽略图标加载失败
        }

        _preview = new PreviewPanel { Location = new Point(24, 18), Size = new Size(472, 76) };
        Controls.Add(_preview);

        _numSizeP = MakeNumeric(6m, 30m, 0.5m, 1);
        _numSizeS = MakeNumeric(6m, 26m, 0.5m, 1);
        _numOpacity = MakeNumeric(10m, 100m, 5m, 0);
        _numOffset = MakeNumeric(-5000m, 5000m, 50m, 0);
        _numX = MakeNumeric(-600, 600, 1, 0);
        _numY = MakeNumeric(-24, 24, 1, 0);
        _numLine = MakeNumeric(-6, 12, 0.5m, 1);
        _numLetter = MakeNumeric(-1, 6, 0.5m, 1);

        _cmbSecondary.Items.AddRange(new object[]
        {
            "译文优先，否则显示下一句", "仅显示译文", "仅显示下一句", "不显示次行",
        });
        _cmbAlign.Items.AddRange(new object[] { "左对齐", "居中", "右对齐" });
        var fonts = FontChoices();
        _cmbFont.Items.AddRange(fonts);
        _cmbSubFont.Items.AddRange(fonts);
        foreach (var cmb in new[] { _cmbSecondary, _cmbFont, _cmbSubFont, _cmbAlign })
        {
            cmb.Size = new Size(250, 26);
            cmb.Font = Font;
            Controls.Add(cmb);
        }

        foreach (var tgl in new[] { _tglShow, _tglTitle, _tglAnim, _tglAvoid, _tglCover, _tglBoldP, _tglItalicP, _tglUnderlineP, _tglBoldS, _tglItalicS, _tglUnderlineS, _tglAutoCheck, _tglAutoStart, _tglFullscreen })
        {
            tgl.Size = new Size(44, 24);
            Controls.Add(tgl);
            tgl.CheckedChanged += (_, _) => ApplyFromControls();
        }

        foreach (var num in new[] { _numSizeP, _numSizeS, _numOpacity, _numOffset, _numX, _numY, _numLine, _numLetter })
        {
            Controls.Add(num);
            num.ValueChanged += (_, _) => ApplyFromControls();
        }

        _btnColorP.Size = new Size(250, 28);
        _btnColorS.Size = new Size(250, 28);
        Controls.Add(_btnColorP);
        Controls.Add(_btnColorS);
        _btnColorP.Click += (_, _) => PickColor(true);
        _btnColorS.Click += (_, _) => PickColor(false);

        _cmbSecondary.SelectedIndexChanged += (_, _) => ApplyFromControls();
        _cmbFont.SelectedIndexChanged += (_, _) => ApplyFromControls();
        _cmbSubFont.SelectedIndexChanged += (_, _) => ApplyFromControls();
        _cmbAlign.SelectedIndexChanged += (_, _) => ApplyFromControls();

        BuildLayout();

        FormClosing += (_, e) =>
        {
            if (e.CloseReason != CloseReason.UserClosing) return;
            e.Cancel = true;
            Hide();
        };

        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
            {
                Hide();
                e.Handled = true;
            }
        };

        UpdateSettings(_settings);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // Win11 深色标题栏
        try
        {
            var on = 1;
            if (Native.DwmSetWindowAttribute(Handle, 20, ref on, sizeof(int)) != 0)
                Native.DwmSetWindowAttribute(Handle, 19, ref on, sizeof(int));
        }
        catch
        {
            // 旧系统不支持时忽略
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        FitToWorkingArea();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible && IsHandleCreated) BeginInvoke(FitToWorkingArea);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        if (IsHandleCreated) BeginInvoke(FitToWorkingArea);
    }

    private void FitToWorkingArea()
    {
        // A 790-DIP form may be taller than a 1080p screen at 150–200% scaling.
        // Keep all rows reachable by scrolling instead of placing settings below the screen.
        var work = Screen.FromControl(this).WorkingArea;
        var scale = DeviceDpi / 96f;
        var ideal = SizeFromClientSize(new Size((int)Math.Ceiling(520 * scale), (int)Math.Ceiling(790 * scale)));
        var size = new Size(Math.Min(ideal.Width, work.Width), Math.Min(ideal.Height, work.Height));
        SetBounds(Math.Clamp(Left, work.Left, work.Right - size.Width),
            Math.Clamp(Top, work.Top, work.Bottom - size.Height), size.Width, size.Height);
    }

    private void BuildLayout()
    {
        var y = 112;
        y = AddSection("歌词显示", y);
        y = AddRow("显示歌词", _tglShow, y, "在任务栏上显示当前播放的歌词。");
        y = AddRow("自动避让", _tglAvoid, y, "关闭时按整条任务栏对齐，可能覆盖图标，但不会拦截点击。");
        y = AddRow("对齐方式", _cmbAlign, y, "居中优先使用任务栏物理中线，左右对齐时封面和歌词一起排列。");
        y = AddRow("显示歌曲封面", _tglCover, y, "仅靠左或靠右时可用，居中或没有封面时不占位。");
        y = AddRow("水平偏移（像素）", _numX, y, "负值向左，正值向右，随 DPI 缩放。");
        y = AddRow("垂直偏移（像素）", _numY, y, "负值向上，正值向下，随 DPI 缩放。");
        var resetPosition = MakeButton("位置归零", false);
        resetPosition.Size = new Size(110, 28);
        resetPosition.Click += (_, _) =>
        {
            _suppress = true;
            try { _numX.Value = _numY.Value = 0; }
            finally { _suppress = false; }
            ApplyFromControls();
        };
        Controls.Add(resetPosition);
        y = AddRow("重置歌词位置", resetPosition, y);
        y = AddRow("显示歌名开场", _tglTitle, y, "第一句歌词出现前，显示歌名与歌手。关闭后在第一句之前直接显示第一句歌词。");
        y = AddRow("切行切换动画", _tglAnim, y, "歌词切换时淡入并轻微横向滑动。");
        y = AddRow("次行显示", _cmbSecondary, y, "第二行显示什么：译文优先时，没有译文的歌曲自动显示下一句歌词。");

        y += 12;
        y = AddSection("字体与颜色", y);
        y = AddRow("主歌词字体", _cmbFont, y);
        y = AddRow("副歌词字体", _cmbSubFont, y);
        y = AddRow("行距（像素）", _numLine, y, "在原行距上微调，仅对双行生效。");
        y = AddRow("字距（像素）", _numLetter, y, "微调两行歌词的字符间距。");
        y = AddRow("主歌词字号", _numSizeP, y, "单位 pt，会随显示器 DPI 自动缩放。");
        y = AddRow("次行字号", _numSizeS, y, "单位 pt，会随显示器 DPI 自动缩放。");
        y = AddRow("主歌词加粗", _tglBoldP, y);
        y = AddRow("主歌词斜体", _tglItalicP, y);
        y = AddRow("主歌词下划线", _tglUnderlineP, y);
        y = AddRow("次行加粗", _tglBoldS, y);
        y = AddRow("次行斜体", _tglItalicS, y);
        y = AddRow("次行下划线", _tglUnderlineS, y);
        y = AddRow("主歌词颜色", _btnColorP, y, "点击选择颜色。");
        y = AddRow("次行颜色", _btnColorS, y, "点击选择颜色。");
        y = AddRow("次行透明度", _numOpacity, y, "数值越低则次行越透明，100 为完全不透明（%）。");

        y += 12;
        y = AddSection("同步与行为", y);
        y = AddRow("歌词偏移（毫秒）", _numOffset, y, "正值让歌词提前出现，负值让歌词延后出现。一般保持 0 即可。");
        y = AddRow("开机自启", _tglAutoStart, y, "登录 Windows 后自动启动（写入当前用户启动项，不需要管理员权限）。");
        y = AddRow("全屏应用时隐藏", _tglFullscreen, y, "检测到全屏应用或游戏时暂时隐藏任务栏歌词。");

        y = AddSection("版本与更新", y + 12);
        var check = MakeButton("检查更新", false);
        var history = MakeButton("更新日志", false);
        check.Size = history.Size = new Size(108, 30);
        check.Click += async (_, _) =>
        {
            check.Enabled = false;
            check.Text = "检查中…";
            ManualCheckStarted?.Invoke();
            try
            {
                var latest = await PublishedRelease.CheckAsync(CancellationToken.None);
                if (!Visible || IsDisposed) return;
                if (latest != null) ReleaseDialog.Open(this, latest);
                else MessageBox.Show(this, PublishedRelease.UpToDate, "检查更新");
            }
            catch (Exception ex)
            {
                if (Visible && !IsDisposed) MessageBox.Show(this, PublishedRelease.ErrorText(ex), "检查更新");
            }
            finally
            {
                if (!check.IsDisposed) { check.Enabled = true; check.Text = "检查更新"; }
            }
        };
        history.Click += (_, _) => ReleaseDialog.Open(this);
        Controls.AddRange(new Control[] { check, history });
        y = AddRow($"当前版本 v{PublishedRelease.Current}", check, y);
        y = AddRow("自动检查版本更新", _tglAutoCheck, y + 6, "启动后和每隔 24 小时检查，仅发现新版本时提醒。");
        y = AddRow("查看各版本的发布说明", history, y + 6);

        y = AddSection("开源许可", y + 12);
        var projectLicense = MakeButton("查看", false);
        var thirdPartyLicense = MakeButton("查看", false);
        projectLicense.Size = thirdPartyLicense.Size = new Size(108, 30);
        projectLicense.Click += (_, _) => ShowLicense("GPLv3 许可证", thirdParty: false);
        thirdPartyLicense.Click += (_, _) => ShowLicense("第三方许可证", thirdParty: true);
        Controls.AddRange(new Control[] { projectLicense, thirdPartyLicense });
        y = AddRow("GPLv3 许可证", projectLicense, y);
        y = AddRow("第三方许可证", thirdPartyLicense, y + 6);

        var footerY = y + 12;
        AutoScrollMinSize = new Size(0, footerY + 54);
        var btnLogs = MakeButton("打开日志", false);
        btnLogs.Location = new Point(24, footerY);
        btnLogs.Size = new Size(112, 30);
        btnLogs.Click += (_, _) => OpenLogs();
        Controls.Add(btnLogs);

        var btnDefault = MakeButton("恢复默认", false);
        btnDefault.Location = new Point(ClientSize.Width - 24 - 96 - 8 - 108, footerY);
        btnDefault.Size = new Size(108, 30);
        btnDefault.Click += (_, _) => ResetToDefaults();
        Controls.Add(btnDefault);

        var btnDone = MakeButton("完成", true);
        btnDone.Location = new Point(ClientSize.Width - 24 - 96, footerY);
        btnDone.Size = new Size(96, 30);
        btnDone.Click += (_, _) => Hide();
        Controls.Add(btnDone);
    }

    private void ShowLicense(string title, bool thirdParty)
    {
        using var dialog = new Form
        {
            Text = title,
            StartPosition = FormStartPosition.CenterParent,
            ShowInTaskbar = false,
            MinimizeBox = false,
            ClientSize = new Size(610, 470),
            MinimumSize = new Size(350, 260),
            AutoScaleMode = AutoScaleMode.Dpi,
            AutoScaleDimensions = new SizeF(96, 96),
            BackColor = BackColor,
            Font = Font,
            Padding = new Padding(14),
        };
        var text = new RichTextBox
        {
            Text = OpenSourceLicenses.Read(thirdParty),
            AccessibleName = title,
            ReadOnly = true,
            DetectUrls = false,
            Dock = DockStyle.Fill,
            ScrollBars = RichTextBoxScrollBars.Vertical,
            BorderStyle = BorderStyle.None,
            BackColor = FieldColor,
            ForeColor = TextColor,
        };
        var close = MakeButton("关闭", false);
        close.DialogResult = DialogResult.Cancel;
        close.Size = new Size(92, 30);
        var footer = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 40,
            FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(0, 5, 0, 0),
        };
        footer.Controls.Add(close);
        dialog.Controls.Add(text);
        dialog.Controls.Add(footer);
        dialog.CancelButton = close;
        dialog.ShowDialog(this);
    }

    private int AddSection(string title, int y)
    {
        var label = new Label
        {
            Text = title,
            Location = new Point(24, y),
            AutoSize = true,
            ForeColor = AccentColor,
            Font = new Font(Font, FontStyle.Bold),
        };
        Controls.Add(label);
        return y + 30;
    }

    private int AddRow(string label, Control control, int y, string? tip = null)
    {
        var lbl = new Label
        {
            Text = label,
            Location = new Point(24, y + 4),
            AutoSize = true,
            ForeColor = LabelColor,
        };
        Controls.Add(lbl);

        var right = ClientSize.Width - 24;
        var controlY = y + (30 - control.Height) / 2;
        control.Location = new Point(right - control.Width, controlY);
        control.AccessibleName = label;
        if (control is ToggleSwitch) control.AccessibleRole = AccessibleRole.CheckButton;
        if (!string.IsNullOrEmpty(tip))
        {
            _tooltip.SetToolTip(lbl, tip);
            _tooltip.SetToolTip(control, tip);
            control.AccessibleDescription = tip;
        }

        return y + 30;
    }

    private NumericUpDown MakeNumeric(decimal min, decimal max, decimal increment, int decimals)
    {
        return new NumericUpDown
        {
            Minimum = min,
            Maximum = max,
            Increment = increment,
            DecimalPlaces = decimals,
            Width = 110,
            Height = 26,
            AutoSize = false,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = FieldColor,
            ForeColor = TextColor,
            Font = Font,
            TextAlign = HorizontalAlignment.Right,
        };
    }

    private Button MakeButton(string text, bool primary)
    {
        var button = new Button
        {
            Text = text,
            FlatStyle = FlatStyle.Flat,
            Font = new Font(Font, primary ? FontStyle.Bold : FontStyle.Regular),
            Cursor = Cursors.Hand,
            BackColor = primary ? Color.FromArgb(64, 128, 244) : Color.FromArgb(46, 46, 56),
            ForeColor = TextColor,
            TabStop = true,
        };
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(84, 146, 255) : Color.FromArgb(58, 58, 70);
        button.FlatAppearance.MouseDownBackColor = primary ? Color.FromArgb(62, 124, 234) : Color.FromArgb(48, 48, 58);
        return button;
    }

    /// <summary>由外部同步设置（托盘切换等）后刷新界面。</summary>
    public void UpdateSettings(AppSettings settings)
    {
        var s = settings.Clone();
        s.Normalize();
        _settings = s;

        _suppress = true;
        try
        {
            _primaryColor = ColorUtil.Parse(s.PrimaryColor, Color.White);
            _secondaryColor = ColorUtil.Parse(s.SecondaryColor, Color.White);
            _btnColorP.SwatchColor = _primaryColor;
            _btnColorS.SwatchColor = _secondaryColor;

            _tglShow.Checked = s.ShowLyrics;
            _tglTitle.Checked = s.ShowTitleCard;
            _tglAnim.Checked = s.Animate;
            _tglAvoid.Checked = s.AutoAvoid;
            _tglBoldP.Checked = s.PrimaryBold;
            _tglBoldS.Checked = s.SecondaryBold;
            _tglItalicP.Checked = s.PrimaryItalic;
            _tglItalicS.Checked = s.SecondaryItalic;
            _tglUnderlineP.Checked = s.PrimaryUnderline;
            _tglUnderlineS.Checked = s.SecondaryUnderline;
            _tglAutoStart.Checked = s.AutoStart;
            _tglAutoCheck.Checked = s.AutoCheckUpdates;
            _tglFullscreen.Checked = s.HideWhenFullscreen;

            _cmbSecondary.SelectedIndex = (int)s.Secondary;
            _cmbAlign.SelectedIndex = (int)s.EffectiveAlignment;
            UpdateCoverSwitch(s);
            SelectFont(_cmbFont, s.FontFamily);
            SelectFont(_cmbSubFont, s.SecondaryFontFamily);
            _numX.Value = s.HorizontalOffset;
            _numY.Value = s.VerticalOffset;
            _numLine.Value = (decimal)s.LineSpacing;
            _numLetter.Value = (decimal)s.LetterSpacing;

            _numSizeP.Value = Clamp((decimal)s.PrimarySize, _numSizeP);
            _numSizeS.Value = Clamp((decimal)s.SecondarySize, _numSizeS);
            _numOpacity.Value = Clamp(s.SecondaryOpacity, _numOpacity);
            _numOffset.Value = Clamp(s.LyricOffsetMs, _numOffset);
        }
        finally
        {
            _suppress = false;
        }

        _preview.UpdateSettings(s.Clone());
    }

    private static void SelectFont(ComboBox box, string family)
    {
        if (!box.Items.Contains(family)) box.Items.Add(family);
        box.SelectedItem = family;
    }

    private void UpdateCoverSwitch(AppSettings s)
    {
        _tglCover.Enabled = s.EffectiveAlignment != TextAlignment.Center;
        _tglCover.Checked = s.EffectiveCover;
    }

    private static decimal Clamp(decimal value, NumericUpDown control)
    {
        if (value < control.Minimum) return control.Minimum;
        if (value > control.Maximum) return control.Maximum;
        return value;
    }

    private void ApplyFromControls()
    {
        if (_suppress) return;

        var s = _settings.Clone();
        s.ShowLyrics = _tglShow.Checked;
        s.ShowTitleCard = _tglTitle.Checked;
        s.Animate = _tglAnim.Checked;
        s.AutoAvoid = _tglAvoid.Checked;
        s.PrimaryBold = _tglBoldP.Checked;
        s.SecondaryBold = _tglBoldS.Checked;
        s.PrimaryItalic = _tglItalicP.Checked;
        s.SecondaryItalic = _tglItalicS.Checked;
        s.PrimaryUnderline = _tglUnderlineP.Checked;
        s.SecondaryUnderline = _tglUnderlineS.Checked;
        s.AutoStart = _tglAutoStart.Checked;
        s.AutoCheckUpdates = _tglAutoCheck.Checked;
        s.HideWhenFullscreen = _tglFullscreen.Checked;
        s.Secondary = (SecondaryMode)Math.Clamp(_cmbSecondary.SelectedIndex, 0, 3);
        if (s.AutoAvoid == _settings.AutoAvoid)
        {
            var alignment = (TextAlignment)Math.Clamp(_cmbAlign.SelectedIndex, 0, 2);
            if (s.AutoAvoid) s.Alignment = alignment;
            else s.ManualAlignment = alignment;
        }
        if (_tglCover.Enabled) s.ShowCover = _tglCover.Checked;
        _suppress = true;
        try
        {
            _cmbAlign.SelectedIndex = (int)s.EffectiveAlignment;
            UpdateCoverSwitch(s);
        }
        finally { _suppress = false; }
        s.SecondaryFontFamily = _cmbSubFont.SelectedItem as string ?? s.SecondaryFontFamily;
        s.HorizontalOffset = (int)_numX.Value;
        s.VerticalOffset = (int)_numY.Value;
        s.LineSpacing = (float)_numLine.Value;
        s.LetterSpacing = (float)_numLetter.Value;
        s.FontFamily = _cmbFont.SelectedItem as string ?? "Microsoft YaHei UI";
        s.PrimarySize = (float)_numSizeP.Value;
        s.SecondarySize = (float)_numSizeS.Value;
        s.SecondaryOpacity = (int)_numOpacity.Value;
        s.LyricOffsetMs = (int)_numOffset.Value;
        s.PrimaryColor = ColorUtil.ToHex(_primaryColor);
        s.SecondaryColor = ColorUtil.ToHex(_secondaryColor);
        s.Normalize();

        _settings = s;
        _preview.UpdateSettings(s.Clone());
        SettingsChanged?.Invoke(s.Clone());
    }

    private void PickColor(bool primary)
    {
        using var dialog = new ColorDialog
        {
            FullOpen = true,
            AnyColor = true,
            Color = primary ? _primaryColor : _secondaryColor,
            CustomColors = new[] { Color.White.ToArgb() },
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        if (primary)
        {
            _primaryColor = dialog.Color;
            _btnColorP.SwatchColor = dialog.Color;
        }
        else
        {
            _secondaryColor = dialog.Color;
            _btnColorS.SwatchColor = dialog.Color;
        }

        ApplyFromControls();
    }

    private void ResetToDefaults()
    {
        var defaults = new AppSettings { AutoStart = _settings.AutoStart };
        defaults.Normalize();
        UpdateSettings(defaults);
        SettingsChanged?.Invoke(defaults.Clone());
    }

    private static void OpenLogs()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.LogsDir);
            Process.Start(new ProcessStartInfo("explorer.exe", AppPaths.LogsDir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn("打开日志目录失败: " + ex.Message);
        }
    }

    /// <summary>顶部预览面板：模拟任务栏底色，展示当前字体/颜色/对齐效果。</summary>
    private sealed class PreviewPanel : Control
    {
        private AppSettings _settings = new();

        public PreviewPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                     ControlStyles.ResizeRedraw, true);
            BackColor = Color.FromArgb(20, 20, 25);
        }

        public void UpdateSettings(AppSettings settings)
        {
            _settings = settings;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);

            var scale = DeviceDpi / 96f;
            var board = new RectangleF(1f, 1f, Width - 3f, Height - 3f);
            using (var path = ToggleSwitch.Rounded(board, 10f * scale))
            using (var fill = new SolidBrush(Color.FromArgb(38, 38, 46)))
            using (var border = new Pen(Color.FromArgb(56, 56, 68), 1f))
            {
                g.FillPath(fill, path);
                g.DrawPath(border, path);
            }

            using var style = OverlayStyle.Create(_settings, scale);
            using var sample = _settings.ShowLyrics && _settings.EffectiveCover ? PreviewCover() : null;
            var innerPad = 8f * scale;
            var frame = new OverlayFrame
            {
                CurPrimary = _settings.ShowLyrics ? "沿着微光前行" : "",
                Cover = sample,
                CurSecondary = !_settings.ShowLyrics || _settings.Secondary == SecondaryMode.None ? "" :
                    _settings.Secondary == SecondaryMode.NextOnly ? "让风带走喧嚣" : "Follow the quiet light",
                CurOpacity = 1f,
            };

            var state = g.Save();
            g.SetClip(new RectangleF(innerPad, innerPad, Width - innerPad * 2, Height - innerPad * 2));
            g.TranslateTransform(innerPad, innerPad);
            OverlayRenderer.Draw(g, Width - innerPad * 2, Height - innerPad * 2, style, frame, preview: true);
            g.Restore(state);
        }

        private static Bitmap PreviewCover()
        {
            var tile = new Bitmap(72, 72);
            using var g = Graphics.FromImage(tile);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var sky = new LinearGradientBrush(new Rectangle(0, 0, 72, 72), Color.FromArgb(63, 94, 159),
                Color.FromArgb(248, 177, 141), 75f);
            g.FillRectangle(sky, 0, 0, 72, 72);
            g.FillEllipse(Brushes.Cornsilk, 39, 16, 16, 16);
            using var hill = new SolidBrush(Color.FromArgb(42, 60, 91));
            g.FillPolygon(hill, new Point[] { new(0, 44), new(21, 31), new(53, 51), new(72, 41), new(72, 72), new(0, 72) });
            return tile;
        }
    }
}
