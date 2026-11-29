using FamilyScreenWarden.Core;

namespace FamilyScreenWarden.Ui;

/// <summary>Covers a screen when the day's time is up. The main one has the code box; the others just cover.</summary>
internal sealed class LockForm : Form
{
    public bool AllowClose;
    private readonly Label _title = new();
    private readonly Label _sub = new();
    private readonly Label _clock = new();
    private readonly CodePanel? _code;

    public LockForm(Screen screen, bool main)
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Bounds = screen.Bounds;
        TopMost = true;
        ShowInTaskbar = false;
        BackColor = Theme.Bg;
        KeyPreview = true;
        if (!main) return;

        _title.Font = Theme.Face(40, FontStyle.Bold);
        _title.ForeColor = Theme.Ink;
        _title.TextAlign = ContentAlignment.MiddleCenter;
        _sub.Font = Theme.Face(18);
        _sub.ForeColor = Theme.Muted;
        _sub.TextAlign = ContentAlignment.MiddleCenter;
        _clock.Font = Theme.Face(64, FontStyle.Bold);
        _clock.ForeColor = Theme.Good;
        _clock.TextAlign = ContentAlignment.MiddleCenter;
        _code = new CodePanel();
        Controls.AddRange(new Control[] { _title, _sub, _clock, _code });
        Resize += (_, _) => Layout2();
        Layout2();
    }

    public CodePanel? Code => _code;

    private void Layout2()
    {
        var w = ClientSize.Width;
        var h = ClientSize.Height;
        _title.Bounds = new Rectangle(0, h / 2 - 260, w, 80);
        _sub.Bounds = new Rectangle(0, h / 2 - 170, w, 100);
        _clock.Bounds = new Rectangle(0, h / 2 - 60, w, 100);
        if (_code != null) _code.Location = new Point((w - _code.Width) / 2, h / 2 + 70);
    }

    public void Render(StatusDto s)
    {
        var kid = string.IsNullOrEmpty(s.Kid) ? "" : $", {s.Kid}";
        if (s.LockReason == "bedtime")
        {
            _title.Text = $"Good night{kid}";
            var back = s.BedtimeUntil is { } u ? $"The computer opens again at {u.ToLocalTime():h:mm tt}." : "The computer opens again in the morning.";
            _sub.Text = back + "\nSleep well! A grown-up's emergency code opens it before then.";
        }
        else if (s.LockReason == "parent")
        {
            _title.Text = $"A grown-up locked this computer{kid}";
            _sub.Text = "It opens again when a grown-up unlocks it in the parent console.\nA reward code works too.";
        }
        else
        {
            _title.Text = $"Time is up for today{kid}";
            var back = s.DayEndsAt is { } d ? $"Your time comes back at {d.ToLocalTime():h:mm tt}." : "Your time comes back tomorrow.";
            _sub.Text = back + "\nSave what you were doing and say goodnight to the computer.";
        }
        _clock.Text = DateTime.Now.ToString("h:mm tt");
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!AllowClose) e.Cancel = true;
        base.OnFormClosing(e);
    }

    protected override bool ShowWithoutActivation => false;
}
