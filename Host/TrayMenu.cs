using System.Drawing.Drawing2D;

namespace WinPod;

internal sealed class TrayMenu : ToolStripDropDown
{
    readonly Func<Panel> readState;
    readonly Action<Command> run;
    readonly Action open, settings, quit;
    TrayPanel? panel;
    int panelDpi;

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
        AccessibleName = "WinPod 快捷控制";
    }

    public void ShowAt(Point anchor)
    {
        if (panel == null || panelDpi != DeviceDpi)
        {
            if (Items.Count > 0) Items[0].Dispose();
            panelDpi = DeviceDpi;
            panel = new TrayPanel(panelDpi, run, () => { Close(); open(); }, () => { Close(); settings(); },
                () => { Close(); quit(); }, () => { Close(); EditLatency(); }, () => Close());
            var host = new ToolStripControlHost(panel) { AutoSize = false, Margin = Padding.Empty, Padding = Padding.Empty, Size = panel.Size };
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
        using var dialog = new Form { Text = "WinPod · 自定义延迟（ms）", StartPosition = FormStartPosition.CenterScreen,
            ClientSize = new Size(260, 94), FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false };
        var input = new NumericUpDown { Minimum = 0, Maximum = 2000, Value = readState().Latency, Location = new Point(16, 14), Width = 225 };
        var ok = new Button { Text = "应用", DialogResult = DialogResult.OK, Location = new Point(165, 53) };
        dialog.Controls.AddRange([input, ok]);
        dialog.AcceptButton = ok;
        if (dialog.ShowDialog() == DialogResult.OK) run(new("latency", Value: (int)input.Value));
    }
}
