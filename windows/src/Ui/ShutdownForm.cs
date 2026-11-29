namespace FamilyScreenWarden.Ui;

/// <summary>"Turning off in 60 seconds": a grown-up turned the computer off from the parent console.</summary>
internal sealed class ShutdownForm : Form
{
    private readonly Label _text = new();

    public ShutdownForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        ShowInTaskbar = false;
        // A card along the top with a warning-coloured line under it.
        BackColor = Theme.Warn;
        Padding = new Padding(0, 0, 0, 2);
        var sc = Screen.PrimaryScreen ?? Screen.AllScreens[0];
        Bounds = new Rectangle(sc.Bounds.Left, sc.Bounds.Top, sc.Bounds.Width, 120);
        _text.Dock = DockStyle.Fill;
        _text.Font = Theme.Face(22, FontStyle.Bold);
        _text.ForeColor = Theme.Ink;
        _text.BackColor = Theme.Card;
        _text.TextAlign = ContentAlignment.MiddleCenter;
        Controls.Add(_text);
    }

    public void Render(int secondsLeft, string? reason = null)
    {
        _text.Text = reason == "bedtime"
            ? $"It's bedtime. This computer turns off in {secondsLeft} seconds.\nSave your game now. Good night!"
            : $"A grown-up is turning off this computer in {secondsLeft} seconds.\nSave your work now!";
        BackColor = reason == "bedtime" ? Theme.Peri : Theme.Warn;
        TopMost = true;
    }

    protected override bool ShowWithoutActivation => true;
}
