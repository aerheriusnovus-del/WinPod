using System.Drawing.Drawing2D;

namespace WinPod;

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
        this.kind = kind; this.glyph = glyph; this.dpi = dpi;
        this.emphasis = emphasis; this.small = small; this.symbols = symbols;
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
        caption = subtitle; value = hint; selected = on;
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
        bool lit = tab && selected || Enabled && hover;
        Color ink = !Enabled ? SystemColors.GrayText : hc && lit ? SystemColors.HighlightText : TrayPanel.Ink;
        Color muted = !Enabled || hc && lit ? ink : TrayPanel.Muted;
        if (lit)
        {
            Color fill = hc ? SystemColors.Highlight : tab && selected ? Color.White : Color.FromArgb(224, 225, 229);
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
            TextAt(tab ? Text : glyph, tab ? Font : symbols, tab && selected ? ink : muted, ClientRectangle, TextFormatFlags.HorizontalCenter);
        else
        {
            bool tile = kind is TrayButtonKind.Device or TrayButtonKind.Choice;
            int side = D(kind == TrayButtonKind.Device ? 34 : 26);
            var iconBox = new Rectangle(D(8), (Height - side) / 2, side, side);
            if (tile) Round(hc ? SystemColors.Menu : Color.FromArgb(222, 224, 228), iconBox, 8);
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
                    if (selected) TextAt("\uE73E", symbols, hc ? ink : TrayPanel.Accent,
                        new Rectangle(Width - D(26), 0, D(18), Height), TextFormatFlags.HorizontalCenter);
                }
                if (kind == TrayButtonKind.Switch)
                {
                    var track = new Rectangle(Width - D(44), (Height - D(18)) / 2, D(34), D(18));
                    Round(selected && Enabled ? TrayPanel.Accent : hc ? SystemColors.ControlDark : Color.FromArgb(188, 190, 196), track, 9);
                    int knob = D(14), left = selected ? track.Right - knob - D(2) : track.Left + D(2);
                    using var fill = new SolidBrush(hc ? SystemColors.Window : Color.White);
                    g.FillEllipse(fill, left, (Height - knob) / 2, knob, knob);
                }
            }
        }
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -D(3), -D(3)), ink, TrayPanel.Surface);
    }
}
