using System.Diagnostics;
using FamilyScreenWarden.Core;

namespace FamilyScreenWarden.Service;

/// <summary>What the kids on one PC share: updates, app installs, and the PC's steady clock.</summary>
internal sealed class Shared
{
    // Our own steady clock, so changing the computer's clock does nothing (the server's time corrects it at every sync).
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly DateTimeOffset _anchor = DateTimeOffset.UtcNow;
    public DateTimeOffset MonoNow() => _anchor + _clock.Elapsed;
    public readonly Updater Updater = new();
    /// <summary>Apps a parent installs from the parent console (winget), one at a time for the whole PC.</summary>
    public readonly AppInstaller Installer = new();
    /// <summary>A grown-up pressed "Update now" in a launcher's PIN menu.</summary>
    public bool ForceUpdate;
}

/// <summary>
/// One kid's Windows account on this PC: counts their time, applies their rules, talks to the server as their computer
/// and answers their lock screen and launcher. (Worker runs one of these per kid.)
/// </summary>
internal sealed class KidWorker
{
    private readonly object _gate = new();
    private readonly Shared _shared;
    private DateTimeOffset MonoNow() => _shared.MonoNow();
    private readonly Config _cfg;
    private readonly KidLink _link;
    private Engine _engine = new();
    private readonly WardenApi _api;
    private int? _kidSession;
    private DateTime _uiSeen = DateTime.MinValue;
    private bool _uiLocked;
    private bool _offline;
    private bool _syncedOnce;
    private DateTime _lastUiLaunch = DateTime.MinValue;
    private DateTime _lastDisconnect = DateTime.MinValue;
    private DateTime _lastInstalled = DateTime.MinValue;
    private readonly Dictionary<string, DateTime> _killNotices = new();
    private string _lastSeen = "";
    private bool? _lastLocked;
    private string? _lastOffSeen;
    private int _unlockFailures;
    private DateTime _unlockBlockedUntil = DateTime.MinValue;
    private LauncherInfo? _launcherInfo;
    private DateTime _launcherAt = DateTime.MinValue;
    private DateTimeOffset? _desktopUntil;
    private int _uiIdle;
    private string? _foreground;
    // Programs that own a window on the kid's screen (the launcher sends these with its status).
    private HashSet<int> _windowPids = new();
    private DateTime _windowPidsAt = DateTime.MinValue;
    private string? _fgKey, _fgName;
    private List<string> _runningKeys = new();
    private bool _kidActive;
    private string? _kidSid;
    private int _pinFailures;
    private DateTime _pinBlockedUntil = DateTime.MinValue;

    private string? _lockdownSid;
    private string? _lockdownDone;
    private readonly HashSet<string> _bedWarned = new();
    private DateTime _lastShellKill = DateTime.MinValue;
    // "Browse folders" and installs a parent asked for: answers to send with the next check-in.
    private object? _browseResult;
    private string? _browseDone;
    private readonly List<AppInstaller.Result> _installResults = new();
    private bool _fast;
    // Remote desktop: runs the screen-sharing helper while a parent has a session open (windows/REMOTE.md).
    private readonly RemoteDesktop _remote;

    public KidWorker(Config cfg, KidLink link, Shared shared)
    {
        _cfg = cfg;
        _link = link;
        _shared = shared;
        _remote = new RemoteDesktop(link.WindowsUser);
        _engine = new Engine(StateStore.Load(link.StateFile));
        // A saved bedtime shutdown countdown (an older state file) is dropped: bedtime is a good-night screen, not a shutdown.
        if (_engine.State.ShutdownId == "bedtime") { _engine.State.ShutdownAt = null; _engine.State.ShutdownId = null; }
        _api = new WardenApi(cfg.ServerUrl, link.Token);
        Filter = new KidFilter(ProxyRules, host => { lock (_gate) _engine.NoteBlockedSite(host, MonoNow()); }, () => { lock (_gate) return _engine.State.Snap?.SafeSearch; }, () => { lock (_gate) return _engine.State.Snap?.Web; });
    }

    public string WindowsUser => _link.WindowsUser;
    /// <summary>The kid's Windows session right now (signed in or disconnected), or null.</summary>
    public int? KidSession => _kidSession;
    /// <summary>Signed in, at the screen, and using it (not locked, not idle for 10 minutes).</summary>
    public bool InUse => _kidActive && !_uiLocked && _uiIdle < 600;
    public Snapshot? Snap { get { lock (_gate) return _engine.State.Snap; } }
    public WardenApi Api => _api;
    public KidFilter Filter { get; }

    public void SaveState() { lock (_gate) StateStore.Save(_link.StateFile, _engine.State); }

    /// <summary>Ends any live remote-desktop session (the service is stopping or the PC is shutting down).</summary>
    public void StopRemote() => _remote.Stop();

    private (bool BlockAll, IReadOnlyList<SiteRule> Sites, TimeSpan Now) ProxyRules()
    {
        lock (_gate)
        {
            var now = MonoNow();
            var st = _engine.Status(now);
            var sites = _engine.State.Snap?.Sites ?? new List<SiteRule>();
            return (st.State == "locked", sites, _engine.TrueNow(now).ToLocalTime().TimeOfDay);
        }
    }

    // ---------------------------------------------------------------- the clock and the rules
    /// <summary>Called every second by the Worker (dt: seconds since the last call, 0 after sleep).</summary>
    public void Step(double dt)
    {
        var session = Sessions.Find(_link.WindowsUser, out var signedIn);
        _kidSession = session?.Id;
        // End any remote session if the kid has signed out or switched away (the helper needs the live desktop).
        _remote.OnSession(_kidSession);
        // Say once (and again when it changes) whether the kid's account is signed in, so the log shows a name mismatch.
        var seen = session != null ? $"found:{session.Id}" : "missing:" + string.Join(",", signedIn);
        if (seen != _lastSeen)
        {
            _lastSeen = seen;
            Log.Write(session != null
                ? $"{_link.WindowsUser} is signed in (session {session.Id})"
                : $"{_link.WindowsUser} isn't signed in. Signed in now: {(signedIn.Count > 0 ? string.Join(", ", signedIn) : "nobody")}");
        }
        var uiFresh = (DateTime.UtcNow - _uiSeen).TotalSeconds < 10;
        var now = MonoNow();

        List<Classified> procs = new();
        List<ProcInfo> raw = new();
        Snapshot? snap0;
        lock (_gate) snap0 = _engine.State.Snap;
        if (session != null)
        {
            raw = Sessions.ProcessesIn(session.Id);
            if (snap0 != null) procs = ProcessPolicy.ClassifyAll(raw, snap0.Apps, Paths.SystemRoot);
        }
        _kidActive = session is { Active: true };

        StatusDto status;
        lock (_gate)
        {
            var before = _engine.Status(now);
            var running = procs
                .Where(c => c.Verdict == Verdict.AllowBudgeted && c.Rule != null && !before.BlockedAppKeys.Contains(c.Rule.Key))
                .Select(c => c.Rule!.Key).Distinct().ToList();
            var allowed = procs
                .Where(c => c.Verdict == Verdict.Allow && c.Rule != null && !before.BlockedAppKeys.Contains(c.Rule.Key))
                .Select(c => c.Rule!.Key).Distinct().ToList();
            var interactive = session is { Active: true } && !(uiFresh && _uiLocked);
            var fg = uiFresh && _foreground != null ? procs.FirstOrDefault(c => c.Proc.Name == AppKeys.ExeName(_foreground)) : null;
            var fgFree = fg?.Rule is { Free: true } && fg.Verdict == Verdict.Allow;
            _fgKey = fg?.Rule?.Key;
            _fgName = fg?.Rule?.Name;
            _runningKeys = running.Concat(allowed).Distinct().ToList();
            _engine.Tick(now, dt, new TickInput { Interactive = interactive, SessionPresent = session != null, RunningBudgeted = running, RunningAllowed = allowed, ForegroundFree = fgFree });
            status = _engine.Status(now, _offline);
        }
        // Turning off: the warning is over.
        DateTimeOffset? offAt;
        lock (_gate) offAt = _engine.State.ShutdownAt;
        if (offAt is { } when && now >= when)
        {
            lock (_gate)
            {
                _engine.State.ShutdownAt = null;
                StateStore.Save(_link.StateFile, _engine.State);
            }
            Log.Write(_engine.State.ShutdownReason == "bedtime" ? $"Turning off: it's {_link.WindowsUser}'s bedtime" : "Turning off (asked in the parent console)");
            Sessions.Shutdown();
            return;
        }
        if (session == null || _engine.State.Snap == null) return;
        var snapNow = _engine.State.Snap;

        // Bedtime: warn at 10 and 5 minutes, then turn off (again if it's turned on before bedtime ends).
        Bedtime(snapNow, session, now);

        // Close what isn't allowed. Only programs with a window on the screen: background helpers (game services,
        // Xbox, drivers, remote support) keep running. Without fresh window info from the launcher, close as before.
        var windowsKnown = (DateTime.UtcNow - _windowPidsAt).TotalSeconds < 30;
        foreach (var c in procs)
        {
            var block = c.Verdict == Verdict.Block
                || (status.State == "locked" && c.Verdict != Verdict.Ignore)
                || (c.Verdict is Verdict.AllowBudgeted or Verdict.Allow && c.Rule != null && status.BlockedAppKeys.Contains(c.Rule.Key));
            if (!block) continue;
            if (windowsKnown && !_windowPids.Contains(c.Proc.Pid)) continue;
            var label = c.Rule?.Name ?? FileLabel(c.Proc.Path, c.Proc.Name);
            if (_link.ObserveOnly) { Log.Write($"Would close {c.Proc.Name} ({c.Proc.Path})"); continue; }
            if (Sessions.Kill(c.Proc.Pid))
            {
                Log.Write($"Closed {c.Proc.Name} ({c.Proc.Path})");
                // Not allowed at all (not just out of time): remember it and offer "Ask a grown-up".
                var notAllowed = c.Verdict == Verdict.Block;
                if (notAllowed) lock (_gate) _engine.NoteBlocked(c.Proc.Name, c.Proc.Path, label, now);
                if (status.State != "locked" && (!_killNotices.TryGetValue(label, out var t) || (DateTime.UtcNow - t).TotalMinutes > 30))
                {
                    _killNotices[label] = DateTime.UtcNow;
                    var ask = notAllowed ? new AskInfo { Exe = c.Proc.Name, Path = c.Proc.Path, Name = label } : null;
                    lock (_gate) _engine.AddNotice(notAllowed ? $"{label} isn't allowed yet." : $"{label} isn't allowed right now.", now, ask);
                }
            }
        }

        // PowerShell is off for the kid (Windows' own block only covers starting it from Explorer).
        if (snapNow.Lockdown.CommandLine && !_link.ObserveOnly && _desktopUntil == null)
        {
            foreach (var p in raw.Where(p => Lockdown.Shells.Contains(p.Name)))
            {
                if (!Sessions.Kill(p.Pid) || (DateTime.UtcNow - _lastShellKill).TotalSeconds < 30) continue;
                _lastShellKill = DateTime.UtcNow;
                Log.Write($"Closed {p.Name} (Command Prompt & PowerShell are blocked for {_link.WindowsUser})");
            }
        }

        // The launcher instead of the Windows desktop (unless a grown-up opened the desktop for a while).
        var kiosk = KioskWanted(now);
        ApplyKiosk(session, raw, kiosk);
        ApplyLockdown(snapNow);

        // Keep the lock screen program (and the launcher) running in the kid's session.
        if (session.Active && !raw.Any(p => p.Name == "screenwardenui.exe") && (DateTime.UtcNow - _lastUiLaunch).TotalSeconds > 8)
        {
            _lastUiLaunch = DateTime.UtcNow;
            Sessions.LaunchUi(session.Id, kiosk ? "--shell" : "");
        }
        // Locked and the lock screen is gone: send the kid to the Windows sign-in screen instead.
        if (status.State == "locked" && session.Active && !uiFresh && (DateTime.UtcNow - _uiSeen).TotalSeconds > 20 && (DateTime.UtcNow - _lastDisconnect).TotalSeconds > 20)
        {
            _lastDisconnect = DateTime.UtcNow;
            Log.Write("Locked without the lock screen: disconnecting the session");
            if (!_link.ObserveOnly) Sessions.Disconnect(session.Id);
        }
    }

    // ---------------------------------------------------------------- the server
    public async Task SyncLoop(CancellationToken ct)
    {
        var first = true;
        while (!ct.IsCancellationRequested)
        {
            await SyncOnce(ct);
            // Waiting for a grown-up's answer: check every 10 seconds so the kid hears back quickly.
            bool waiting, countingDown;
            lock (_gate) { waiting = _engine.State.Asked.Count > 0; countingDown = _engine.State.ShutdownAt != null; }
            // Turning off: every 4 seconds, so "Don't turn off" gets here in time. Otherwise every 20 seconds.
            // A parent browsing this PC's folders or installing an app: every 2 seconds.
            await Task.Delay(TimeSpan.FromSeconds(_fast ? 2 : countingDown ? 4 : (first && _offline) || waiting ? 10 : 20), ct);
            first = false;
        }
    }

    private async Task SyncOnce(CancellationToken ct)
    {
        try
        {
            (string Day, int General, Dictionary<string, int> Apps) usage;
            List<long> unlocks;
            List<object> blocked;
            List<object> blockedSites;
            string? ack;
            lock (_gate)
            {
                blockedSites = _engine.State.BlockedSites.OrderByDescending(x => x.Value).Select(x => (object)new { host = x.Key, at = x.Value.ToString("o") }).ToList();
                // Only turn-offs from the server are told back (bedtime is the computer's own).
                ack = _engine.State.ShutdownId != null && !_engine.State.ShutdownAcked && Guid.TryParse(_engine.State.ShutdownId, out _) ? _engine.State.ShutdownId : null;
                usage = _engine.UsageToReport();
                unlocks = _engine.State.PendingUnlocks.ToList();
                blocked = _engine.State.Blocked.OrderByDescending(x => x.Value.At)
                    .Select(x => (object)new { exe = x.Key, path = x.Value.Path, name = x.Value.Name, at = x.Value.At.ToString("o") }).ToList();
            }
            List<InstalledApp>? installed = null;
            if ((DateTime.UtcNow - _lastInstalled).TotalHours >= 6)
            {
                installed = await Task.Run(() => Installed.Scan(_link.WindowsUser), ct);
            }
            var hasDay = !string.IsNullOrEmpty(usage.Day);
            object live;
            lock (_gate)
            {
                var st = _engine.Status(MonoNow(), _offline);
                live = new
                {
                    state = _kidSession == null ? "signed-out" : _uiLocked ? "screen-locked" : st.State,
                    foreground = _fgKey,
                    foregroundName = _fgName,
                    running = _runningKeys,
                    launcher = _engine.State.Snap?.Launcher.Enabled == true && _desktopUntil == null,
                    observeOnly = _link.ObserveOnly,
                    idleSeconds = _uiIdle,
                };
            }
            object? browseOut;
            List<AppInstaller.Result> installOut;
            lock (_gate) { browseOut = _browseResult; installOut = _installResults.ToList(); }
            var extra = new Dictionary<string, object?>
            {
                ["browseResult"] = browseOut,
                ["installResults"] = installOut.Count > 0 ? installOut.Select(r => new { id = r.Id, status = r.Status, message = r.Message }).ToArray() : null,
            };
            var snap = await _api.Sync(Paths.Version, hasDay ? usage : null, installed, unlocks, ct, blocked, blockedSites, ack, live, extra);
            lock (_gate)
            {
                if (ReferenceEquals(_browseResult, browseOut)) _browseResult = null;
                _installResults.RemoveAll(installOut.Contains);
            }
            HandleRequests(snap);
            var startOff = false;
            lock (_gate)
            {
                if (ack != null && ack == _engine.State.ShutdownId) _engine.State.ShutdownAcked = true;
                if (snap.Shutdown is { } off && !string.IsNullOrEmpty(off.Id))
                {
                    startOff = _engine.StartShutdown(off.Id, MonoNow());
                    if (!startOff && off.Id != _lastOffSeen) Log.Write($"Turn off {off.Id} was already handled here");
                    _lastOffSeen = off.Id;
                }
                if (!string.IsNullOrEmpty(snap.ShutdownCancel) && _engine.CancelShutdown(snap.ShutdownCancel, MonoNow()))
                    Log.Write("Turn off stopped in the parent console");
                if (snap.Locked != _lastLocked)
                {
                    Log.Write(snap.Locked ? "Locked by a grown-up in the parent console" : (_lastLocked == true ? "Unlocked in the parent console" : "Not locked"));
                    _lastLocked = snap.Locked;
                }
                if (hasDay) _engine.MarkReported(usage.Day, usage.General, usage.Apps);
                _engine.State.PendingUnlocks.RemoveAll(unlocks.Contains);
                _engine.ApplySnapshot(snap, MonoNow());
                StateStore.Save(_link.StateFile, _engine.State);
            }
            if (snap.WatchOnly is { } watch && watch != _link.ObserveOnly)
            {
                _link.ObserveOnly = watch;
                lock (_cfg) _cfg.Save();
                Log.Write(watch ? $"Only watching {_link.WindowsUser} now (switched in the parent console)" : $"The rules are on for {_link.WindowsUser} now (switched in the parent console)");
            }
            if (installed != null) _lastInstalled = DateTime.UtcNow;
            if (startOff)
            {
                Log.Write("Turn off asked in the parent console: shutting down in 60 seconds");
                _ = Task.Run(() => SyncOnce(CancellationToken.None)); // tell the server it's happening
            }
            if (_offline || !_syncedOnce) Log.Write(_syncedOnce ? $"Back online ({_link.WindowsUser})" : $"{_link.WindowsUser}: connected to Family Screen Warden (app {Paths.Version})");
            _syncedOnce = true;
            _offline = false;
        }
        catch (WardenApiException e)
        {
            if (!e.Reached) { if (!_offline) Log.Write("Can't reach Family Screen Warden; using the last rules"); _offline = true; }
            else Log.Write($"Family Screen Warden answered: {e.Message}");
        }
        catch (Exception e) when (e is not OperationCanceledException) { Log.Write("Sync failed: " + e.Message); _offline = true; }
    }


    // ---------------------------------------------------------------- the server asks: list a folder, install an app
    private void HandleRequests(Snapshot snap)
    {
        _fast = snap.FastSync;
        // Remote desktop: start the helper when a parent has opened a session, ignoring a SessionId already running.
        _remote.Apply(snap.Remote, _kidSession);
        if (snap.Browse is { } b && b.Id != _browseDone)
        {
            _browseDone = b.Id;
            _ = Task.Run(() =>
            {
                var (path, entries, error) = FolderList.List(b.Path);
                var result = new { id = b.Id, path, entries = entries.Select(e => new { name = e.Name, kind = e.Kind, label = e.Label }).ToArray(), error };
                lock (_gate) _browseResult = result;
                _ = SyncOnce(CancellationToken.None); // answer right away
            });
        }
        foreach (var i in snap.Installs)
            _shared.Installer.Add(i.Id, i.Name, i.WingetId, r =>
            {
                lock (_gate) _installResults.Add(r);
                if (r.Status != "installing") _lastInstalled = DateTime.MinValue; // tell the server what's installed now
                _ = SyncOnce(CancellationToken.None);
            });
    }

    // ---------------------------------------------------------------- launcher, updates
    private bool KioskWanted(DateTimeOffset now)
    {
        if (_desktopUntil is { } until && now >= until) { _desktopUntil = null; Log.Write("The grown-up's desktop time is over: back to the launcher"); }
        lock (_gate) return _engine.State.Snap?.Launcher.Enabled == true && _desktopUntil == null && !_link.ObserveOnly;
    }

    private void ApplyKiosk(KidSession session, List<ProcInfo> raw, bool kiosk)
    {
        _kidSid ??= Kiosk.SidOf(_link.WindowsUser);
        if (_kidSid == null) return;
        // Windows starts the launcher at the next sign-in (only grown-ups' desktop time skips it, for this sign-in).
        bool wantSetting;
        lock (_gate) wantSetting = _engine.State.Snap?.Launcher.Enabled == true && !_link.ObserveOnly; // "only watch": no launcher yet
        var on = Kiosk.IsOn(_kidSid);
        if (on != null && on != wantSetting && Kiosk.Set(_kidSid, wantSetting))
            Log.Write(wantSetting ? "Launcher turned on for " + _link.WindowsUser : "Launcher turned off for " + _link.WindowsUser);
        if (_link.ObserveOnly || !session.Active) return;
        // Right now: no Explorer (desktop, taskbar, Start) in the kid's session while the launcher is on.
        var explorers = raw.Where(p => p.Name == "explorer.exe").ToList();
        if (kiosk && explorers.Count > 0)
        {
            foreach (var p in explorers) Sessions.Kill(p.Pid);
            Log.Write("Closed the Windows desktop: the launcher is on");
            _lastUiLaunch = DateTime.MinValue; // start the launcher right away
        }
    }

    /// <summary>Every 15 seconds: the launcher extras (chores, family chat), every minute while the kid is signed in.</summary>
    public async Task Upkeep(CancellationToken ct)
    {
        if (_kidSession != null && Snap != null && (DateTime.UtcNow - _launcherAt).TotalSeconds >= 60) await RefreshLauncher(ct);
    }

    /// <summary>Bedtime: corner messages 10 and 5 minutes before. At bedtime the engine's status turns "locked" (reason
    /// "bedtime"): the good-night screen covers everything and apps are closed, but the PC stays on.</summary>
    private void Bedtime(Snapshot snap, KidSession session, DateTimeOffset now)
    {
        var bt = snap.Bedtime;
        if (bt == null || !session.Active || _link.ObserveOnly || _desktopUntil != null) return;
        DateTimeOffset t;
        lock (_gate) t = _engine.TrueNow(now);
        if (t >= bt.Until) return;
        var left = (bt.At - t).TotalMinutes;
        if (left > 0)
        {
            foreach (var w in bt.WarnMinutes.OrderBy(x => x))
            {
                if (left > w) continue;
                if (_bedWarned.Add($"{bt.At:o}/{w}"))
                    lock (_gate) _engine.AddNotice($"Bedtime in {Math.Max(1, (int)Math.Ceiling(left))} minutes. Save your game and finish up!", now);
                break;
            }
            return;
        }
        if (_bedWarned.Add($"{bt.At:o}/now")) Log.Write($"Bedtime for {_link.WindowsUser}: the good-night screen is on until {bt.Until.ToLocalTime():h:mm tt}");
    }

    /// <summary>The lock-downs from the parent console, in the kid's own registry (while it's loaded).</summary>
    private void ApplyLockdown(Snapshot snap)
    {
        _lockdownSid ??= Kiosk.SidOf(_link.WindowsUser);
        if (_lockdownSid == null) return;
        // "Only watch": nothing locked down yet.
        var want = _link.ObserveOnly ? new LockdownInfo { TaskManager = false, Settings = false, Store = false, CommandLine = false } : snap.Lockdown;
        var key = Json.To(want);
        if (key == _lockdownDone) return;
        if (Lockdown.Current(_lockdownSid) == key || Lockdown.Apply(_lockdownSid, want))
        {
            if (_lockdownDone != null || Lockdown.Current(_lockdownSid) != key) Log.Write($"Lock-downs for {_link.WindowsUser}: {key}");
            _lockdownDone = key;
        }
    }

    private async Task RefreshLauncher(CancellationToken ct)
    {
        try
        {
            var info = await _api.Launcher(ct);
            lock (_gate) { _launcherInfo = info; _launcherAt = DateTime.UtcNow; }
        }
        catch (WardenApiException e) { _launcherAt = DateTime.UtcNow.AddSeconds(-30); if (e.Reached) Log.Write("Launcher info: " + e.Message); }
    }

    private LauncherView LauncherNow()
    {
        lock (_gate)
        {
            var s = _engine.State.Snap;
            return new LauncherView
            {
                ServerUrl = _cfg.ServerUrl,
                // "Only watch" (the first day): no launcher yet, just the normal desktop and the timer.
                Settings = s == null ? new LauncherSettings() : new LauncherSettings { Enabled = s.Launcher.Enabled && !_link.ObserveOnly, Layout = s.Launcher.Layout, Theme = s.Launcher.Theme, LookLocked = s.Launcher.LookLocked },
                Apps = s == null ? new List<AppRule>() : s.Apps.Where(a => a.Allowed && a.Category != "system").ToList(),
                Sites = s?.Sites.Where(x => !string.IsNullOrEmpty(x.Tile)).ToList() ?? new List<SiteRule>(),
                Info = _launcherInfo,
                DesktopUntil = _desktopUntil,
                AppVersion = Paths.Version,
                UpdateWaiting = _shared.Updater.Waiting,
            };
        }
    }

    /// <summary>A grown-up's PIN (checked by the server), or an emergency unlock code when the server can't be reached.</summary>
    private async Task<(bool Ok, string Message)> GrownUp(string? pin)
    {
        if (DateTime.UtcNow < _pinBlockedUntil) return (false, "Too many wrong tries. Wait a few minutes.");
        var p = (pin ?? "").Trim();
        if (p.Length == 0) return (false, "Type the PIN.");
        bool ok;
        try { ok = await _api.CheckPin(p); }
        catch (WardenApiException)
        {
            lock (_gate) ok = UnlockCodes.TryMatch(_link.Secret, p, _engine.State.HighestUnlock, voided: _engine.State.VoidUnlocks) != null;
            if (!ok) return (false, "Can't reach Family Screen Warden. Use an emergency code from the parent console instead.");
        }
        if (!ok)
        {
            if (++_pinFailures >= 5) { _pinBlockedUntil = DateTime.UtcNow.AddMinutes(5); _pinFailures = 0; }
            return (false, "That PIN isn't right.");
        }
        _pinFailures = 0;
        return (true, "");
    }

    // ---------------------------------------------------------------- the lock screen asks
    public async Task<PipeReply> HandlePipe(PipeRequest r)
    {
        switch (r.Cmd)
        {
            case "status":
                _uiSeen = DateTime.UtcNow;
                _uiLocked = r.Locked;
                if (r.IdleSeconds is { } idle) _uiIdle = idle;
                _foreground = r.Foreground;
                if (r.WindowPids != null) { _windowPids = new HashSet<int>(r.WindowPids); _windowPidsAt = DateTime.UtcNow; }
                // Remote is true whenever the helper is live, so the kid's session always shows the quiet indicator;
                // there is no setting, env var or registry value that can change this (REMOTE.md §3).
                lock (_gate) return new PipeReply { Ok = true, Status = _engine.Status(MonoNow(), _offline), Remote = _remote.Active };

            case "note":
                if (!string.IsNullOrWhiteSpace(r.Text)) Log.Write($"{_link.WindowsUser}: {r.Text[..Math.Min(r.Text.Length, 300)]}");
                return new PipeReply { Ok = true };

            case "ask":
                if (r.Ask == null || string.IsNullOrWhiteSpace(r.Ask.Exe)) return new PipeReply { Ok = false, Message = "Can't ask from here." };
                try
                {
                    var res = await _api.Request(r.Ask);
                    if (res.Id != null && res.Status is "sent" or "pending") lock (_gate) _engine.State.Asked[res.Id] = r.Ask.Exe;
                    Log.Write($"Asked a grown-up about {r.Ask.Exe}: {res.Status}");
                    return new PipeReply { Ok = res.Status is "sent" or "pending" or "allowed", Message = res.Message };
                }
                catch (WardenApiException e) { return new PipeReply { Ok = false, Message = e.Reached ? e.Message : "Can't reach Family Screen Warden right now. Ask a grown-up in person." }; }

            case "redeem":
                try
                {
                    var snap = await _api.Redeem(r.Code ?? "");
                    lock (_gate)
                    {
                        _engine.ApplySnapshot(snap, MonoNow());
                        StateStore.Save(_link.StateFile, _engine.State);
                    }
                    var what = snap.AppKey != null ? $"Added {snap.Minutes} minutes for that app." : $"Added {snap.Minutes} minutes.";
                    return new PipeReply { Ok = true, Message = what, Status = StatusNow() };
                }
                catch (WardenApiException e) { return new PipeReply { Ok = false, Message = e.Reached ? e.Message : "Can't reach Family Screen Warden. Try again when you're online." }; }

            case "unlock":
                if (DateTime.UtcNow < _unlockBlockedUntil) return new PipeReply { Ok = false, Message = "Too many wrong tries. Wait a few minutes." };
                long? counter;
                lock (_gate) counter = UnlockCodes.TryMatch(_link.Secret, r.Code ?? "", _engine.State.HighestUnlock, voided: _engine.State.VoidUnlocks);
                if (counter == null)
                {
                    if (++_unlockFailures >= 5) { _unlockBlockedUntil = DateTime.UtcNow.AddMinutes(5); _unlockFailures = 0; }
                    return new PipeReply { Ok = false, Message = "That code isn't right." };
                }
                _unlockFailures = 0;
                lock (_gate)
                {
                    _engine.ApplyUnlock(counter.Value, MonoNow());
                    StateStore.Save(_link.StateFile, _engine.State);
                }
                Log.Write($"Emergency unlock {counter} used");
                _ = Task.Run(() => SyncOnce(CancellationToken.None));
                return new PipeReply { Ok = true, Message = $"Unlocked for {Engine.PassMinutes} minutes.", Status = StatusNow() };

            case "launcher":
                if (_launcherInfo == null && (DateTime.UtcNow - _launcherAt).TotalSeconds > 10) await RefreshLauncher(CancellationToken.None);
                return new PipeReply { Ok = true, Launcher = LauncherNow(), Status = StatusNow() };

            case "act":
                if (r.Act == null) return new PipeReply { Ok = false, Message = "Can't do that here." };
                if (r.Act.Action == "look" && !string.IsNullOrEmpty(r.Code))
                {
                    // A grown-up changing the look from the PIN menu (works even when the look is locked).
                    var gl = await GrownUp(r.Code);
                    if (!gl.Ok) return new PipeReply { Ok = false, Message = gl.Message };
                    r.Act.What = "grownup";
                }
                if (r.Act.Action == "parent")
                {
                    // Grown-up things from the PIN menu: the PIN travels with each one and is checked again.
                    var g = await GrownUp(r.Code);
                    if (!g.Ok) return new PipeReply { Ok = false, Message = g.Message };
                    if (r.Act.What == "bedtime")
                    {
                        var mins = r.Act.Minutes ?? 30;
                        lock (_gate) { _engine.SkipBedtime(MonoNow(), mins); StateStore.Save(_link.StateFile, _engine.State); }
                        Log.Write($"A grown-up opened {_link.WindowsUser}'s computer for {mins} minutes at bedtime");
                        return new PipeReply { Ok = true, Message = $"Open for {mins} minutes. The good-night screen comes back after.", Status = StatusNow() };
                    }
                    if (r.Act.What == "update") { _shared.ForceUpdate = true; return new PipeReply { Ok = true, Message = _shared.Updater.Waiting != null ? $"Installing {_shared.Updater.Waiting} now." : $"You have the newest version ({Paths.Version})." }; }
                }
                try
                {
                    var res = await _api.Act(r.Act);
                    if (res.Ok) _launcherAt = DateTime.MinValue; // show the change soon
                    if (res.Ok && r.Act.Action == "parent") _ = Task.Run(() => SyncOnce(CancellationToken.None));
                    return new PipeReply { Ok = res.Ok, Message = res.Message };
                }
                catch (WardenApiException e) { return new PipeReply { Ok = false, Message = e.Reached ? e.Message : "Can't reach Family Screen Warden right now." }; }

            case "pin":
            {
                var g = await GrownUp(r.Code);
                return new PipeReply { Ok = g.Ok, Message = g.Message };
            }

            case "desktop":
            {
                // A grown-up wants the normal Windows desktop for a while (0 = back to the launcher now).
                if ((r.Minutes ?? 0) <= 0) { _desktopUntil = null; Log.Write("Back to the launcher"); return new PipeReply { Ok = true }; }
                var g = await GrownUp(r.Code);
                if (!g.Ok) return new PipeReply { Ok = false, Message = g.Message };
                _desktopUntil = MonoNow().AddMinutes(Math.Clamp(r.Minutes!.Value, 1, 240));
                Log.Write($"A grown-up opened the Windows desktop for {r.Minutes} minutes");
                return new PipeReply { Ok = true, Launcher = LauncherNow() };
            }

            default:
                return new PipeReply { Ok = false, Message = "Unknown request" };
        }
    }

    /// <summary>A friendly name for a program: its file description ("Epic Online Services") or its file name.</summary>
    private static string FileLabel(string path, string exe)
    {
        try
        {
            var d = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim();
            if (!string.IsNullOrEmpty(d) && d.Length <= 60) return d;
        }
        catch { }
        return Path.GetFileNameWithoutExtension(exe);
    }

    private StatusDto StatusNow() { lock (_gate) return _engine.Status(MonoNow(), _offline); }
}
