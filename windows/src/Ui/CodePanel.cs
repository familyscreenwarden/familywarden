using FamilyScreenWarden.Core;

namespace FamilyScreenWarden.Ui;

/// <summary>Type a reward code (adds time) or, for a grown-up, an emergency unlock code.</summary>
internal sealed class CodePanel : Panel
{
    private readonly TextBox _box = new();
    private readonly Button _go = new();
    private readonly Label _msg = new();
    private readonly LinkLabel _toggle = new();
    private bool _grownUp;
    public event Action<StatusDto?>? Done;

    public CodePanel()
    {
        BackColor = Color.Transparent;
        Size = new Size(460, 190);
        _box.Font = Theme.Face(22, FontStyle.Bold);
        _box.TextAlign = HorizontalAlignment.Center;
        _box.CharacterCasing = CharacterCasing.Upper;
        _box.MaxLength = 12;
        _box.Bounds = new Rectangle(0, 0, 460, 52);
        _box.BackColor = Theme.Inset;
        _box.ForeColor = Theme.Ink;
        _box.BorderStyle = BorderStyle.FixedSingle;
        _box.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; _ = Submit(); } };
        _go.Bounds = new Rectangle(0, 62, 460, 46);
        _go.Font = Theme.Face(14, FontStyle.Bold);
        _go.FlatStyle = FlatStyle.Flat;
        _go.FlatAppearance.BorderSize = 0;
        _go.BackColor = Theme.Accent;
        _go.ForeColor = Theme.AccentInk;
        _go.Cursor = Cursors.Hand;
        _go.Click += async (_, _) => await Submit();
        _msg.Bounds = new Rectangle(0, 116, 460, 30);
        _msg.Font = Theme.Face(12);
        _msg.ForeColor = Theme.Muted;
        _msg.TextAlign = ContentAlignment.MiddleCenter;
        _toggle.Bounds = new Rectangle(0, 152, 460, 28);
        _toggle.Font = Theme.Face(11);
        _toggle.LinkColor = Theme.Muted;
        _toggle.ActiveLinkColor = Theme.Ink;
        _toggle.TextAlign = ContentAlignment.MiddleCenter;
        _toggle.LinkClicked += (_, _) => { _grownUp = !_grownUp; _box.Text = ""; _msg.Text = ""; Refresh2(); };
        Controls.AddRange(new Control[] { _box, _go, _msg, _toggle });
        Refresh2();
    }

    private void Refresh2()
    {
        _go.Text = _grownUp ? "Unlock (grown-up code)" : "Add my time";
        _toggle.Text = _grownUp ? "Back to my code" : "A grown-up? Enter an unlock code";
        _msg.Text = _grownUp ? "Type the 8-digit code from the parent console." : "Type your reward code (like ABCD-2345).";
        _box.MaxLength = _grownUp ? 9 : 12;
    }

    public void FocusBox() => _box.Focus();

    private async Task Submit()
    {
        var code = _box.Text.Trim();
        if (code.Length == 0) return;
        _go.Enabled = false;
        _msg.ForeColor = Theme.Muted;
        _msg.Text = "Checking…";
        var reply = await PipeClient.Ask(new PipeRequest { Cmd = _grownUp ? "unlock" : "redeem", Code = code }, 25000);
        _go.Enabled = true;
        if (reply == null) { _msg.ForeColor = Theme.Warn; _msg.Text = "Can't reach the Screen Warden service."; return; }
        _msg.ForeColor = reply.Ok ? Theme.Good : Theme.Warn;
        _msg.Text = reply.Message ?? (reply.Ok ? "Done" : "That didn't work.");
        if (reply.Ok) { _box.Text = ""; Done?.Invoke(reply.Status); }
    }
}
