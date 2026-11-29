using FamilyScreenWarden.Core;

namespace FamilyScreenWarden.Ui;

/// <summary>
/// A small "1 h 10 min left" that always stays on top, in the corner above the clock (when the launcher is off, or a
/// grown-up opened the Windows desktop). It can be dragged anywhere; clicks never go to it by accident.
/// </summary>
internal sealed class TimerPill : Form
{
    private readonly Label _text = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Theme.Good, BackColor = Theme.Card, Font = Theme.Face(11, FontStyle.Bold) };
    private Point? _drag;

    public TimerPill()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        Size = new Size(160, 36);
        // The card look: a 1-pixel line (the form's own colour) around the card-coloured label.
        BackColor = Theme.Line;
        Padding = new Padding(1);
        Opacity = 0.96;
        Controls.Add(_text);
        var wa = (Screen.PrimaryScreen ?? Screen.AllScreens[0]).WorkingArea;
        Location = new Point(wa.Right - Width - 12, wa.Bottom - Height - 12);
        Region = Region.FromHrgn(CreateRoundRectRgn(0, 0, Width + 1, Height + 1, 20, 20));
        _text.MouseDown += (_, e) => _drag = e.Location;
        _text.MouseMove += (_, e) => { if (_drag is { } d && e.Button == MouseButtons.Left) Location = new Point(Location.X + e.X - d.X, Location.Y + e.Y - d.Y); };
        _text.MouseUp += (_, _) => _drag = null;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE; return cp; }
    }

    public void Render(StatusDto s)
    {
        _text.Text = s.State switch
        {
            "paused" => "Clock paused",
            "pass" => "Unlocked · " + Theme.Span(s.PassSecondsLeft),
            _ => Theme.Span(s.GeneralSecondsLeft) + " left",
        };
        // Ten minutes left: the warning colour.
        var low = s.State == "ok" && s.GeneralSecondsLeft <= 600;
        _text.ForeColor = low ? Theme.Warn : Theme.Good;
        BackColor = low ? Theme.Warn : Theme.Line;
        if (!TopMost) TopMost = true;
    }

    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    private static extern IntPtr CreateRoundRectRgn(int l, int t, int r, int b, int w, int h);
}
