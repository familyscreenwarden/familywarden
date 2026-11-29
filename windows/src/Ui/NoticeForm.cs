using System.Media;
using FamilyScreenWarden.Core;

namespace FamilyScreenWarden.Ui;

/// <summary>A small message in the corner ("10 minutes left"). A closed program gets an "Ask a grown-up" button.</summary>
internal sealed class NoticeForm : Form
{
    private readonly System.Windows.Forms.Timer _close = new();

    public NoticeForm(string text, AskInfo? ask = null)
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        ShowInTaskbar = false;
        // The card look: the form's own colour is the 1-pixel line, the label and button sit inside it.
        BackColor = Theme.Line;
        Size = new Size(400, ask == null ? 96 : 150);
        var wa = Screen.PrimaryScreen!.WorkingArea;
        Location = new Point(wa.Right - Width - 16, wa.Bottom - Height - 16);
        var l = new Label
        {
            Text = text,
            Bounds = new Rectangle(1, 1, Width - 2, Height - 2),
            BackColor = Theme.Card,
            Font = Theme.Face(14, FontStyle.Bold),
            ForeColor = Theme.Ink,
            Padding = new Padding(16, 0, 16, 0),
            TextAlign = ContentAlignment.MiddleLeft,
        };
        Controls.Add(l);
        l.Click += (_, _) => Close();
        if (ask != null)
        {
            var b = new Button
            {
                Text = "Ask a grown-up",
                Bounds = new Rectangle(16, 90, Width - 32, 44),
                Font = Theme.Face(13, FontStyle.Bold),
                FlatStyle = FlatStyle.Flat,
                BackColor = Theme.Accent,
                ForeColor = Theme.AccentInk,
                Cursor = Cursors.Hand,
            };
            b.FlatAppearance.BorderSize = 0;
            b.Click += async (_, _) =>
            {
                b.Enabled = false;
                b.Text = "Asking…";
                var reply = await PipeClient.Ask(new PipeRequest { Cmd = "ask", Ask = ask }, 25_000);
                l.Text = reply?.Message ?? "Couldn't ask. Try again in a moment.";
                l.ForeColor = reply?.Ok == true ? Theme.Ink : Theme.Warn;
                l.Font = Theme.Face(12, FontStyle.Bold);
                b.Visible = false;
                Height = 96;
                l.Height = 94;
                l.TextAlign = ContentAlignment.MiddleLeft;
                l.Padding = new Padding(16, 0, 16, 0);
                Location = new Point(wa.Right - Width - 16, wa.Bottom - Height - 16);
                RestartClose(7000);
            };
            Controls.Add(b);
            b.BringToFront();
            l.TextAlign = ContentAlignment.TopLeft;
            l.Padding = new Padding(16, 18, 16, 0);
        }
        _close.Tick += (_, _) => { _close.Stop(); Close(); };
        RestartClose(ask == null ? 9000 : 20000);
    }

    private void RestartClose(int ms)
    {
        _close.Stop();
        _close.Interval = ms;
        _close.Start();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x08000000 | 0x00000080; // no activate, tool window
            return cp;
        }
    }

    public static void Pop(string text, AskInfo? ask = null)
    {
        try { SystemSounds.Asterisk.Play(); } catch { }
        new NoticeForm(text, ask).Show();
    }
}
