using FamilyScreenWarden.Core;
using Microsoft.Win32;

namespace FamilyScreenWarden.Ui;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        // The setup wizard: the installer's last step, or --setup (or --pair, the same thing) to change things later.
        // It runs as a grown-up; from a normal account Windows asks for an administrator first.
        if (args.Contains("--setup") || args.Contains("--pair"))
        {
            if (!SetupWizard.IsAdmin())
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Application.ExecutablePath, string.Join(" ", args.Select(a => "\"" + a.Replace("\"", "") + "\""))) { UseShellExecute = true, Verb = "runas" }); }
                catch { MessageBox.Show("Family Screen Warden setup needs a grown-up's administrator account.", "Family Screen Warden", MessageBoxButtons.OK, MessageBoxIcon.Information); }
                return;
            }
            Application.Run(new SetupWizard(args));
            return;
        }
        using var mutex = new Mutex(true, "ScreenWardenUi-" + System.Diagnostics.Process.GetCurrentProcess().SessionId, out var first);
        if (!first) return;
        Application.Run(new Tray(args.Contains("--shell")));
    }
}

/// <summary>Lives in the kid's session: a tray icon, corner messages, the lock screen.</summary>
internal sealed class Tray : ApplicationContext
{
    private readonly NotifyIcon _icon = new();
    // The quiet remote-desktop indicator: its own tray icon while a parent is connected. It is driven only by the
    // service's status reply (the live helper), never by any setting, so there is no way to switch it off (REMOTE.md §3).
    private readonly NotifyIcon _remoteIcon = new();
    private bool _remoteOn;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    private readonly ToolStripMenuItem _left = new("…") { Enabled = false };
    private readonly List<LockForm> _locks = new();
    private bool _screenLocked;
    private long _lastNotice = -1;
    private bool _busy;
    private Form? _codeDialog;
    private ShutdownForm? _off;
    private LauncherHost? _launcher;
    private LauncherView? _view;
    private DateTime _viewAt = DateTime.MinValue;
    private TimerPill? _pill;
    private readonly bool _shell;
    private DateTime? _noService;
    private bool _explorerStarted;

    private void StartExplorer()
    {
        _explorerStarted = true;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { UseShellExecute = false }); }
        catch { }
    }

    public Tray(bool shell = false)
    {
        _shell = shell;
        SystemEvents.SessionSwitch += (_, e) =>
        {
            if (e.Reason == SessionSwitchReason.SessionLock) _screenLocked = true;
            if (e.Reason == SessionSwitchReason.SessionUnlock) _screenLocked = false;
        };
        var menu = new ContextMenuStrip();
        menu.Items.Add(_left);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Enter a code…", null, (_, _) => OpenCodeDialog());
        _icon.Icon = Theme.AppIcon() ?? SystemIcons.Shield;
        _icon.Text = "Family Screen Warden";
        _icon.ContextMenuStrip = menu;
        _icon.Visible = true;
        _icon.DoubleClick += (_, _) => OpenCodeDialog();
        // The remote-session indicator (hidden until a parent connects). Same Warden shield; its own tooltip.
        _remoteIcon.Icon = Theme.AppIcon() ?? SystemIcons.Shield;
        _remoteIcon.Text = "A parent is connected to this PC · Screen Warden";
        _remoteIcon.Visible = false;
        _timer.Tick += async (_, _) => await Poll();
        _timer.Start();
    }

    /// <summary>Shows or hides the quiet indicator: a tray icon for the whole session and a start toast. There is no
    /// setting that turns it off — it follows the service's live-helper flag and nothing else (REMOTE.md §3).</summary>
    private void ShowRemote(bool on)
    {
        if (on == _remoteOn) return;
        _remoteOn = on;
        if (on)
        {
            _remoteIcon.Visible = true;
            NoticeForm.Pop("A parent connected to this PC.");
        }
        else
        {
            _remoteIcon.Visible = false;
        }
    }

    private static List<int>? SafeWindowPids() { try { return Win32.WindowPids(); } catch { return null; } }

    private async Task Poll()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var reply = await PipeClient.Ask(new PipeRequest { Cmd = "status", Locked = _screenLocked, IdleSeconds = Win32.IdleSeconds(), Foreground = ForegroundExe(), WindowPids = SafeWindowPids() }, 2500);
            var s = reply?.Status;
            if (s == null)
            {
                _left.Text = "Waiting for the Screen Warden service…";
                HideLocks();
                // Started as the kid's desktop but the service isn't answering: don't leave a black screen.
                _noService ??= DateTime.UtcNow;
                if (_shell && !_explorerStarted && (DateTime.UtcNow - _noService.Value).TotalSeconds > 30) StartExplorer();
                return;
            }
            _noService = null;
            // The launcher's data (apps, chores, chat…): every 3 seconds.
            LauncherView? fresh = null;
            if ((DateTime.UtcNow - _viewAt).TotalSeconds >= 3)
            {
                _viewAt = DateTime.UtcNow;
                var lr = await PipeClient.Ask(new PipeRequest { Cmd = "launcher" }, 8000);
                if (lr?.Launcher != null) _view = fresh = lr.Launcher;
            }
            var wantLauncher = _view?.Settings.Enabled == true && s.State != "unpaired";
            if (wantLauncher && _launcher == null) _launcher = new LauncherHost();
            else if (!wantLauncher && _launcher != null)
            {
                _launcher.Dispose();
                _launcher = null;
                if (_shell) StartExplorer(); // turned off while it was the desktop: bring the Windows desktop back
            }
            else if (!wantLauncher && _shell && _view != null && !_explorerStarted) StartExplorer();
            _launcher?.Update(s, fresh ?? _view);
            // Launcher off: a small always-on-top timer in the corner instead.
            var wantPill = _launcher == null || !_launcher.Visible;
            if (wantPill && s.State is "ok" or "pass" or "paused") { _pill ??= new TimerPill(); _pill.Render(s); if (!_pill.Visible) _pill.Show(); }
            else if (_pill != null && _pill.Visible) _pill.Hide();
            Update(s);
            ShowRemote(reply!.Remote);
        }
        finally { _busy = false; }
    }

    private void Update(StatusDto s)
    {
        _left.Text = s.State switch
        {
            "locked" => s.LockReason == "parent" ? "Locked by a grown-up" : "Time's up for today",
            "paused" => "Clock paused by a grown-up",
            "pass" => $"Unlocked: {Theme.Span(s.PassSecondsLeft)} left",
            "unpaired" => "Not set up yet",
            _ => $"Computer time left: {Theme.Span(s.GeneralSecondsLeft)}",
        };
        var tip = _left.Text + (s.Offline ? " (offline)" : "");
        _icon.Text = tip.Length > 60 ? tip[..60] : tip;

        // Corner messages: new ones only (never replay old ones after a restart).
        var maxId = s.Notices.Count > 0 ? s.Notices.Max(n => n.Id) : 0;
        if (_lastNotice < 0) _lastNotice = maxId;
        foreach (var n in s.Notices.Where(n => n.Id > _lastNotice).OrderBy(n => n.Id)) NoticeForm.Pop(n.Text, n.Ask);
        if (maxId > _lastNotice) _lastNotice = maxId;

        if (s.State == "locked") ShowLocks(s); else HideLocks();
        // Turning off: a big countdown on top of everything.
        if (s.ShutdownSecondsLeft is { } left)
        {
            if (_off is not { IsDisposed: false }) { _off = new ShutdownForm(); _off.Show(); }
            _off.Render(left, s.ShutdownReason);
        }
        else if (_off is { IsDisposed: false }) { _off.Close(); _off = null; }
    }

    private static string? ForegroundExe()
    {
        try
        {
            Win32.GetWindowThreadProcessId(Win32.GetForegroundWindow(), out var pid);
            if (pid == 0) return null;
            using var p = System.Diagnostics.Process.GetProcessById((int)pid);
            return Path.GetFileName(p.MainModule?.FileName);
        }
        catch { return null; }
    }

    private void ShowLocks(StatusDto s)
    {
        _codeDialog?.Close();
        if (_locks.Count == 0)
        {
            var primary = Screen.PrimaryScreen ?? Screen.AllScreens[0];
            // With the launcher on, it shows the lock on the main screen itself (in the kid's chosen look).
            foreach (var sc in Screen.AllScreens)
                if (_launcher == null || !_launcher.Visible || sc.DeviceName != primary.DeviceName) _locks.Add(new LockForm(sc, sc.DeviceName == primary.DeviceName));
            foreach (var f in _locks) f.Show();
            var main = _locks.FirstOrDefault(f => f.Code != null);
            if (main?.Code != null)
            {
                main.Code.Done += st => { if (st != null && st.State != "locked") HideLocks(); };
                main.Activate();
                main.Code.FocusBox();
            }
        }
        foreach (var f in _locks)
        {
            f.TopMost = true;
            f.Render(s);
        }
    }

    private void HideLocks()
    {
        foreach (var f in _locks) { f.AllowClose = true; f.Close(); f.Dispose(); }
        _locks.Clear();
    }

    private void OpenCodeDialog()
    {
        if (_codeDialog is { IsDisposed: false }) { _codeDialog.Activate(); return; }
        var f = new Form
        {
            Text = "Family Screen Warden",
            Icon = Theme.AppIcon(),
            StartPosition = FormStartPosition.CenterScreen,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            BackColor = Theme.Bg,
            ClientSize = new Size(520, 250),
            TopMost = true,
        };
        var panel = new CodePanel { Location = new Point(30, 30) };
        panel.Done += _ => f.Close();
        f.Controls.Add(panel);
        _codeDialog = f;
        f.Show();
        panel.FocusBox();
    }
}
