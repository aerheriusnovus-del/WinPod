using System.Drawing.Drawing2D;
using Microsoft.Win32;

namespace AirToss;

internal sealed class TrayMenu : ToolStripDropDown
{
    readonly Func<Panel> readState;
    readonly Action<Command> run;
    readonly Action open, settings, quit;
    TrayPanel? panel;
    int panelDpi;
    bool panelDark;

    public TrayMenu(Func<Panel> readState, Action<Command> run, Action open, Action settings, Action quit)
    {
        this.readState = readState;
        this.run = run;
        this.open = open;
        this.settings = settings;
        this.quit = quit;
        AutoSize = false;
        LayoutStyle = ToolStripLayoutStyle.Flow;
        Padding = Padding.Empty;
        BackColor = TrayPanel.Surface;
        AccessibleName = "AirToss 快捷控制";
    }

    public void ShowAt(Point anchor)
    {
        bool darkNow = TrayPanel.IsDarkTheme();
        BackColor = TrayPanel.Surface;
        if (panel == null || panelDpi != DeviceDpi || panelDark != darkNow)
        {
            if (Items.Count > 0) Items[0].Dispose();
            panelDpi = DeviceDpi;
            panelDark = darkNow;
            panel = new TrayPanel(
                panelDpi,
                run,
                () => { Close(); open(); },
                () => { Close(); settings(); },
                () => { Close(); quit(); },
                () => { Close(); EditLatency(); },
                () => Close());
            var host = new ToolStripControlHost(panel)
            {
                AutoSize = false,
                Margin = Padding.Empty,
                Padding = Padding.Empty,
                Size = panel.Size
            };
            Items.Add(host);
            Size = panel.Size;
        }
        panel.ShowState(readState());
        var work = Screen.FromPoint(anchor).WorkingArea;
        int x = Math.Clamp(anchor.X, work.Left, Math.Max(work.Left, work.Right - Width));
        int y = anchor.Y + Height <= work.Bottom ? anchor.Y : Math.Max(work.Top, Math.Min(work.Bottom, anchor.Y) - Height);
        Show(new Point(x, y));
    }

    protected override Padding DefaultPadding => Padding.Empty;

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (Width < 24 || Height < 24) return;
        using var shape = new GraphicsPath();
        int radius = LogicalToDeviceUnits(10);
        shape.AddRoundedRectangle(ClientRectangle, new Size(radius, radius));
        Region = new Region(shape);
    }

    public void RefreshIfVisible()
    {
        if (Visible) panel?.ShowState(readState());
    }

    void EditLatency()
    {
        using var dialog = new Form
        {
            Text = "AirToss · 自定义延迟（ms）",
            StartPosition = FormStartPosition.CenterScreen,
            ClientSize = new Size(260, 94),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false
        };
        var input = new NumericUpDown
        {
            Minimum = 0,
            Maximum = 2000,
            Value = readState().Latency,
            Location = new Point(16, 14),
            Width = 225
        };
        var ok = new Button
        {
            Text = "应用",
            DialogResult = DialogResult.OK,
            Location = new Point(165, 53)
        };
        dialog.Controls.AddRange([input, ok]);
        dialog.AcceptButton = ok;
        if (dialog.ShowDialog() == DialogResult.OK)
        {
            run(new("latency", Value: (int)input.Value));
        }
    }
}

internal sealed class TrayPanel : UserControl
{
    internal static bool IsDarkTheme()
    {
        if (SystemInformation.HighContrast) return false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int v) return v == 0;
        }
        catch { }
        return false;
    }

    internal static Color Surface => SystemInformation.HighContrast ? SystemColors.Menu
        : IsDarkTheme() ? Color.FromArgb(32, 32, 34) : Color.FromArgb(245, 245, 247);
    internal static Color Ink => SystemInformation.HighContrast ? SystemColors.MenuText
        : IsDarkTheme() ? Color.FromArgb(242, 242, 247) : Color.FromArgb(28, 28, 30);
    internal static Color Muted => SystemInformation.HighContrast ? SystemColors.MenuText
        : IsDarkTheme() ? Color.FromArgb(152, 152, 159) : Color.FromArgb(99, 99, 102);
    internal static Color Accent => SystemInformation.HighContrast ? SystemColors.HotTrack
        : IsDarkTheme() ? Color.FromArgb(10, 132, 255) : Color.FromArgb(0, 113, 236);
    internal static Color Track => SystemInformation.HighContrast ? SystemColors.ControlDark
        : IsDarkTheme() ? Color.FromArgb(44, 44, 46) : Color.FromArgb(229, 229, 234);
    internal static Color HoverFill => IsDarkTheme() ? Color.FromArgb(54, 54, 58) : Color.FromArgb(230, 231, 235);
    internal static Color TileFill => SystemInformation.HighContrast ? SystemColors.Menu
        : IsDarkTheme() ? Color.FromArgb(46, 46, 50) : Color.FromArgb(229, 231, 235);
    internal static Color BorderLine => SystemInformation.HighContrast ? SystemColors.WindowFrame
        : IsDarkTheme() ? Color.FromArgb(58, 58, 61) : Color.FromArgb(216, 216, 220);
    internal static Color ActiveTabFill => IsDarkTheme() ? Color.FromArgb(62, 62, 66) : Color.White;
    internal static Color SwitchOffTrack => SystemInformation.HighContrast ? SystemColors.ControlDark
        : IsDarkTheme() ? Color.FromArgb(72, 72, 74) : Color.FromArgb(188, 190, 196);

    static readonly (int Ms, string Label, string Glyph)[] Presets =
    [
        (120, "游戏 · 低延迟", "\uE7FC"),
        (180, "观影 · 均衡", "\uE714"),
        (240, "听歌 · 日常", "\uE8D6"),
        (300, "稳妥 · 大缓冲", "\uE81C")
    ];

    readonly Font body, emphasis, small, symbols;
    readonly int dpi;
    readonly Action dismiss;
    readonly TrayButton playTab, delayTab, device, mute, mark;
    readonly Label level;
    readonly TrackBar slider;
    readonly Control[] playback, delays;
    readonly TrayButton[] choices = new TrayButton[Presets.Length];
    readonly TrayButton custom;
    bool delayPage;
    string? receiverId;
    bool connected;

    public TrayPanel(int dpi, Action<Command> run, Action open, Action settings, Action quit, Action editLatency, Action dismiss)
    {
        this.dpi = dpi;
        this.dismiss = dismiss;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        BackColor = Surface;
        Size = new Size(D(316), D(347));
        body = new("Microsoft YaHei UI", 9.75f);
        emphasis = new(body.FontFamily, 10.75f, FontStyle.Bold);
        small = new(body.FontFamily, 8.75f);
        symbols = new("Segoe MDL2 Assets", 12);

        Add(new Label { Text = "AirToss", Font = emphasis, ForeColor = Ink, TextAlign = ContentAlignment.MiddleLeft }, 16, 7, 200, 31);
        Button("设置", "\uE713", 269, 6, 32, 32, settings, TrayButtonKind.Icon);
        playTab = Button("播放", "", 15, 47, 142, 25, () => SelectPage(false), TrayButtonKind.Tab);
        delayTab = Button("延迟", "", 158, 47, 143, 25, () => SelectPage(true), TrayButtonKind.Tab);

        device = Button("HomePod", "\uE7F5", 9, 83, 298, 58, () =>
        {
            if (!connected && receiverId == null)
            {
                open();
                return;
            }
            dismiss();
            run(connected ? new("stop") : new("connect", receiverId));
        }, TrayButtonKind.Device);

        var volumeIcon = Add(new Label { Text = "\uE767", ForeColor = Muted, Font = symbols, TextAlign = ContentAlignment.MiddleCenter }, 17, 154, 33, 29);
        var volumeTitle = Add(new Label { Text = "音量", ForeColor = Ink, Font = body, TextAlign = ContentAlignment.MiddleLeft }, 60, 147, 104, 31);
        level = Add(new Label { ForeColor = Muted, Font = small, TextAlign = ContentAlignment.MiddleRight }, 214, 147, 74, 31);
        slider = Add(new TrackBar
        {
            Minimum = 0,
            Maximum = 100,
            TickStyle = TickStyle.None,
            AutoSize = false,
            AccessibleName = "HomePod 音量",
            BackColor = Surface
        }, 56, 177, 238, 30);
        slider.Scroll += (_, _) =>
        {
            level.Text = $"{slider.Value}%";
            run(new("volume", Value: slider.Value));
        };
        slider.MouseWheel += (_, e) =>
        {
            if (!slider.Enabled || e.Delta == 0)
            {
                return;
            }
            if (e is HandledMouseEventArgs handled)
            {
                handled.Handled = true;
            }
            int next = SliderWheelMath.StepInt(slider.Value, slider.Minimum, slider.Maximum, 2, e.Delta);
            if (next != slider.Value)
            {
                slider.Value = next;
                level.Text = $"{slider.Value}%";
                run(new("volume", Value: slider.Value));
            }
        };
        mark = Button("标记刚才的卡顿", "\uE7C1", 9, 220, 298, 42, () => { dismiss(); run(new("mark")); });
        playback = [device, volumeIcon, volumeTitle, level, slider, mark];

        for (int i = 0; i < Presets.Length; i++)
        {
            var preset = Presets[i];
            var choice = Button(
                preset.Label,
                preset.Glyph,
                9,
                80 + 37 * i,
                298,
                36,
                () => { dismiss(); run(new("latency", Value: preset.Ms)); },
                TrayButtonKind.Choice);
            choice.SetDetail("", $"{preset.Ms} ms", false);
            choices[i] = choice;
        }
        custom = Button("自定义延迟…", "\uE70F", 9, 229, 298, 36, editLatency, TrayButtonKind.Choice);
        delays = [.. choices, custom];
        mute = Button("静音", "\uE74F", 9, 273, 298, 32, () => run(new("mute")), TrayButtonKind.Switch);
        Button("打开主窗口", "\uE8A7", 9, 307, 170, 34, open);
        Button("退出", "\uE7E8", 231, 307, 76, 34, quit);
        SelectPage(false);
    }

    int D(int value) => (int)Math.Round(value * dpi / 96d);

    T Add<T>(T control, int x, int y, int w, int h) where T : Control
    {
        control.Bounds = new Rectangle(D(x), D(y), D(w), D(h));
        Controls.Add(control);
        return control;
    }

    TrayButton Button(string text, string glyph, int x, int y, int w, int h, Action click, TrayButtonKind kind = TrayButtonKind.Action)
    {
        var b = new TrayButton(text, glyph, kind, dpi, body, emphasis, small, symbols);
        b.Click += (_, _) => click();
        return Add(b, x, y, w, h);
    }

    void SelectPage(bool delay)
    {
        delayPage = delay;
        foreach (var item in playback) item.Visible = !delay;
        foreach (var item in delays) item.Visible = delay;
        playTab.SetDetail("", "", !delay);
        delayTab.SetDetail("", "", delay);
        Invalidate();
    }

    public void ShowState(Panel state)
    {
        string? id = state.Current ?? state.Last;
        var receiver = state.Devices.FirstOrDefault(d => d.Id == id) ?? (state.Devices.Length == 1 ? state.Devices[0] : null);
        receiverId = receiver?.Id;
        connected = state.Active;
        device.Text = receiver?.Name ?? "HomePod";
        string command = state.Active ? "断开连接" : "连接";
        string shortcut = state.HotkeyReady && state.Hotkey.Length > 0 ? "   " + Chord.Label(state.Hotkey) : "";
        device.SetDetail($"{state.Status} · {command}{shortcut}", "", state.Active);
        device.AccessibleName = $"{command} {device.Text}";
        mark.Enabled = state.Active;
        slider.Enabled = state.Volume.HasValue;
        if (state.Volume is int value && !slider.Capture) slider.Value = value;
        level.Text = state.Volume.HasValue ? $"{slider.Value}%" : "—";
        mute.Enabled = state.CanMute;
        mute.SetDetail("", "", state.Volume == 0);
        for (int i = 0; i < Presets.Length; i++)
        {
            choices[i].SetDetail("", $"{Presets[i].Ms} ms", state.Latency == Presets[i].Ms);
        }
        bool isCustom = !Presets.Any(preset => preset.Ms == state.Latency);
        custom.SetDetail("", isCustom ? $"{state.Latency} ms" : "", isCustom);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var track = new SolidBrush(Track);
        g.FillRoundedRectangle(track, new Rectangle(D(12), D(44), D(292), D(31)), new Size(D(10), D(10)));
        using var rule = new Pen(BorderLine);
        g.DrawLine(rule, 1, D(269), Width - 2, D(269));
        g.DrawRoundedRectangle(rule, new Rectangle(0, 0, Width - 1, Height - 1), new Size(D(10), D(10)));
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        if (key == Keys.Escape)
        {
            dismiss();
            return true;
        }
        if ((playTab.Focused || delayTab.Focused) && key is Keys.Left or Keys.Right)
        {
            SelectPage(!delayPage);
            (delayPage ? delayTab : playTab).Focus();
            return true;
        }
        return base.ProcessCmdKey(ref msg, key);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            body.Dispose();
            emphasis.Dispose();
            small.Dispose();
            symbols.Dispose();
        }
    }
}

internal enum TrayButtonKind { Action, Icon, Tab, Device, Choice, Switch }

internal sealed class TrayButton : Button
{
    readonly TrayButtonKind kind;
    readonly string glyph;
    readonly int dpi;
    readonly Font emphasis, small, symbols;
    string caption = "", value = "";
    bool selected, hover;

    public TrayButton(string text, string glyph, TrayButtonKind kind, int dpi, Font body, Font emphasis, Font small, Font symbols)
    {
        this.kind = kind;
        this.glyph = glyph;
        this.dpi = dpi;
        this.emphasis = emphasis;
        this.small = small;
        this.symbols = symbols;
        Text = text;
        AccessibleName = text;
        Font = body;
        TabStop = true;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseVisualStyleBackColor = false;
        DoubleBuffered = true;
    }

    public void SetDetail(string subtitle, string hint, bool on)
    {
        if (caption == subtitle && value == hint && selected == on) return;
        caption = subtitle;
        value = hint;
        selected = on;
        AccessibleDescription = string.Join(" ", new[] { caption, value, on ? "已选中" : "" }.Where(s => s.Length > 0));
        Invalidate();
    }

    int D(int value) => (int)Math.Round(value * dpi / 96d);
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }
    protected override void OnPaintBackground(PaintEventArgs pevent) { }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        bool hc = SystemInformation.HighContrast;
        bool tab = kind == TrayButtonKind.Tab;
        g.Clear(tab ? TrayPanel.Track : TrayPanel.Surface);
        bool lit = (tab && selected) || (Enabled && hover);
        Color ink = !Enabled ? SystemColors.GrayText : hc && lit ? SystemColors.HighlightText : TrayPanel.Ink;
        Color muted = !Enabled || (hc && lit) ? ink : TrayPanel.Muted;
        if (lit)
        {
            Color fill = hc ? SystemColors.Highlight : tab && selected ? TrayPanel.ActiveTabFill : TrayPanel.HoverFill;
            Round(fill, new Rectangle(0, 0, Width - 1, Height - 1), tab ? 8 : 7);
        }
        const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding;

        void TextAt(string? text, Font font, Color color, Rectangle rect, TextFormatFlags align = TextFormatFlags.Left) =>
            TextRenderer.DrawText(g, text, font, rect, color, flags | align);

        void Round(Color color, Rectangle rect, int radius)
        {
            using var brush = new SolidBrush(color);
            g.FillRoundedRectangle(brush, rect, new Size(D(radius), D(radius)));
        }

        if (tab || kind == TrayButtonKind.Icon)
        {
            TextAt(tab ? Text : glyph, tab ? Font : symbols, tab && selected ? ink : muted, ClientRectangle, TextFormatFlags.HorizontalCenter);
        }
        else
        {
            bool tile = kind is TrayButtonKind.Device or TrayButtonKind.Choice;
            int side = D(kind == TrayButtonKind.Device ? 34 : 26);
            var iconBox = new Rectangle(D(8), (Height - side) / 2, side, side);
            if (tile) Round(TrayPanel.TileFill, iconBox, 8);
            TextAt(glyph, symbols, tile && selected && !hc ? TrayPanel.Accent : muted, iconBox, TextFormatFlags.HorizontalCenter);
            int x = tile ? iconBox.Right + D(11) : D(36);
            if (kind == TrayButtonKind.Device)
            {
                TextAt(Text, emphasis, ink, new Rectangle(x, D(4), Width - x - D(25), D(25)));
                TextAt(caption, small, muted, new Rectangle(x, D(29), Width - x - D(22), D(23)));
                TextAt("›", emphasis, muted, new Rectangle(Width - D(23), 0, D(15), Height), TextFormatFlags.HorizontalCenter);
            }
            else
            {
                TextAt(Text, Font, ink, new Rectangle(x, 0, Width - x - D(kind == TrayButtonKind.Choice ? 92 : 5), Height));
                if (kind == TrayButtonKind.Choice)
                {
                    TextAt(value, small, selected && !hc ? TrayPanel.Accent : muted, new Rectangle(Width - D(94), 0, D(61), Height), TextFormatFlags.Right);
                    if (selected)
                    {
                        TextAt("\uE73E", symbols, hc ? ink : TrayPanel.Accent,
                            new Rectangle(Width - D(26), 0, D(18), Height), TextFormatFlags.HorizontalCenter);
                    }
                }
                if (kind == TrayButtonKind.Switch)
                {
                    var track = new Rectangle(Width - D(44), (Height - D(18)) / 2, D(34), D(18));
                    Round(selected && Enabled ? TrayPanel.Accent : TrayPanel.SwitchOffTrack, track, 9);
                    int knob = D(14), left = selected ? track.Right - knob - D(2) : track.Left + D(2);
                    using var fill = new SolidBrush(hc ? SystemColors.Window : Color.White);
                    g.FillEllipse(fill, left, (Height - knob) / 2, knob, knob);
                }
            }
        }
        if (Focused && ShowFocusCues)
        {
            ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -D(3), -D(3)), ink, TrayPanel.Surface);
        }
    }
}
