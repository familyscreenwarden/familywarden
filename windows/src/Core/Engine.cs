namespace FamilyScreenWarden.Core;

public sealed class Notice
{
    public long Id { get; set; }
    public string Text { get; set; } = "";
    /// <summary>Set when the kid can ask a grown-up to allow the program that was closed.</summary>
    public AskInfo? Ask { get; set; }
}

public sealed class AskInfo { public string Exe { get; set; } = ""; public string? Path { get; set; } public string Name { get; set; } = ""; }

/// <summary>A program closed lately (sent to the server for "Recently blocked").</summary>
public sealed class BlockedInfo { public string? Path { get; set; } public string Name { get; set; } = ""; public DateTimeOffset At { get; set; } }

public sealed class AppLeft
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public int SecondsLeft { get; set; }
    /// <summary>"own": the app has its own time; "limit": a daily limit on top of the day's time.</summary>
    public string Kind { get; set; } = "own";
    public int LimitMinutes { get; set; }
}

/// <summary>What the lock screen and tray show, and what the enforcement loop acts on.</summary>
public sealed class StatusDto
{
    /// <summary>unpaired | ok | paused | pass | locked</summary>
    public string State { get; set; } = "unpaired";
    public string? Kid { get; set; }
    public int GeneralSecondsLeft { get; set; }
    /// <summary>The day's whole allowance in seconds (the launcher's "time left" meter; the phone app sends the same).</summary>
    public int TotalSeconds { get; set; }
    public int PassSecondsLeft { get; set; }
    public List<AppLeft> Apps { get; set; } = new();
    public List<string> BlockedAppKeys { get; set; } = new();
    public List<Notice> Notices { get; set; } = new();
    public DateTimeOffset? DayEndsAt { get; set; }
    public bool Offline { get; set; }
    /// <summary>Why it's locked: "time" (the day's time is used up) or "parent" (a grown-up locked it).</summary>
    public string? LockReason { get; set; }
    /// <summary>Turning off: seconds until shutdown (null = not turning off).</summary>
    public int? ShutdownSecondsLeft { get; set; }
    /// <summary>Why it's turning off (a grown-up in the parent console: "parent").</summary>
    public string? ShutdownReason { get; set; }
    /// <summary>Bedtime (LockReason "bedtime"): the good-night screen stays until then.</summary>
    public DateTimeOffset? BedtimeUntil { get; set; }
}

public sealed class LocalState
{
    public string Day { get; set; } = "";
    public double OwnGeneral { get; set; }
    public Dictionary<string, double> OwnApps { get; set; } = new();
    public double OthersGeneral { get; set; }
    public Dictionary<string, double> OthersApps { get; set; } = new();
    public int ReportedGeneral { get; set; }
    public Dictionary<string, int> ReportedApps { get; set; } = new();
    public Snapshot? Snap { get; set; }
    public DateTimeOffset DayEndsAt { get; set; }
    public double ClockOffsetSeconds { get; set; }
    public long HighestUnlock { get; set; }
    public DateTimeOffset? PassUntil { get; set; }
    public HashSet<string> Warned { get; set; } = new();
    public DateTimeOffset? LastSyncOk { get; set; }
    /// <summary>Emergency codes used here that the server hasn't been told about yet.</summary>
    public List<long> PendingUnlocks { get; set; } = new();
    /// <summary>Emergency codes the server says no longer work (ran out or cancelled).</summary>
    public HashSet<long> VoidUnlocks { get; set; } = new();
    /// <summary>"Ask a grown-up" requests sent from here and not answered yet (request id → program).</summary>
    public Dictionary<string, string> Asked { get; set; } = new();
    /// <summary>Programs closed lately, by program file name.</summary>
    public Dictionary<string, BlockedInfo> Blocked { get; set; } = new();
    /// <summary>Websites refused lately (host → when).</summary>
    public Dictionary<string, DateTimeOffset> BlockedSites { get; set; } = new();
    /// <summary>The last turn-off request acted on (never twice), when it shuts down, and whether the server knows.</summary>
    public string? ShutdownId { get; set; }
    public DateTimeOffset? ShutdownAt { get; set; }
    public bool ShutdownAcked { get; set; }
    /// <summary>Why it's turning off ("parent").</summary>
    public string? ShutdownReason { get; set; }
    /// <summary>A grown-up opened the computer during bedtime (screen PIN), until then.</summary>
    public DateTimeOffset? BedtimeSkipUntil { get; set; }
}

public sealed class TickInput
{
    /// <summary>The kid is signed in at the screen and it isn't locked.</summary>
    public bool Interactive { get; set; }
    /// <summary>The kid's account has a session on this computer (even if someone switched users or locked the screen).</summary>
    public bool SessionPresent { get; set; }
    /// <summary>Budgeted, allowed apps running in the kid's session.</summary>
    public IReadOnlyCollection<string> RunningBudgeted { get; set; } = Array.Empty<string>();
    /// <summary>The app in front is "free time" (a homework app): the day's computer time doesn't count down.</summary>
    public bool ForegroundFree { get; set; }
    /// <summary>Other allowed apps running in the kid's session. Their minutes are kept for the reports, and for apps with a daily limit.</summary>
    public IReadOnlyCollection<string> RunningAllowed { get; set; } = Array.Empty<string>();
}

/// <summary>
/// Time accounting and warnings. No Windows calls in here, so it is tested on any machine.
/// The server's clock is the reference (the kid can't win by changing the PC's clock).
/// </summary>
public sealed class Engine
{
    public const int PassMinutes = 60;
    public LocalState State { get; }
    private readonly List<Notice> _notices = new();
    private long _lastNoticeId;

    public Engine(LocalState? state = null) { State = state ?? new LocalState(); }

    public DateTimeOffset TrueNow(DateTimeOffset localNow) => localNow.AddSeconds(State.ClockOffsetSeconds);

    public void AddNotice(string text, DateTimeOffset localNow, AskInfo? ask = null)
    {
        var id = Math.Max(_lastNoticeId + 1, localNow.ToUnixTimeMilliseconds());
        _lastNoticeId = id;
        _notices.Add(new Notice { Id = id, Text = text, Ask = ask });
        while (_notices.Count > 20) _notices.RemoveAt(0);
    }

    /// <summary>Take a fresh picture from the server. Our own usage stays ours; other computers' usage is the rest.</summary>
    public void ApplySnapshot(Snapshot s, DateTimeOffset localNow)
    {
        State.ClockOffsetSeconds = (s.ServerTime - localNow).TotalSeconds;
        if (s.Day != State.Day)
        {
            State.Day = s.Day;
            State.OwnGeneral = 0;
            State.OwnApps.Clear();
            State.ReportedGeneral = 0;
            State.ReportedApps.Clear();
            State.Warned.Clear();
        }
        State.Snap = s;
        State.DayEndsAt = s.DayEndsAt;
        State.OthersGeneral = Math.Max(0, s.Used.GeneralSeconds - State.ReportedGeneral);
        State.OthersApps.Clear();
        foreach (var (k, v) in s.Used.AppSeconds) State.OthersApps[k] = Math.Max(0, v - State.ReportedApps.GetValueOrDefault(k));
        State.LastSyncOk = localNow;
        State.VoidUnlocks = new HashSet<long>(s.VoidUnlocks);
        // Answers to "Ask a grown-up".
        foreach (var r in s.Requests)
        {
            if (r.Status == "pending" || !State.Asked.Remove(r.Id)) continue;
            AddNotice(r.Status == "allowed" ? $"A grown-up allowed {r.Name}. Open it again." : $"A grown-up said no to {r.Name}.", localNow);
        }
        // Asked long ago and the server doesn't list it any more: stop waiting.
        foreach (var id in State.Asked.Keys.Where(k => s.Requests.All(r => r.Id != k)).ToList()) State.Asked.Remove(id);
    }

    /// <summary>Remember a refused website (the newest 40).</summary>
    public void NoteBlockedSite(string host, DateTimeOffset localNow)
    {
        State.BlockedSites[host] = TrueNow(localNow);
        if (State.BlockedSites.Count > 40)
            foreach (var k in State.BlockedSites.OrderBy(x => x.Value).Take(State.BlockedSites.Count - 40).Select(x => x.Key).ToList()) State.BlockedSites.Remove(k);
    }

    /// <summary>A new turn-off request: start the 60-second warning. False when it was already handled.</summary>
    public bool StartShutdown(string id, DateTimeOffset localNow, int warnSeconds = 60)
    {
        if (State.ShutdownId == id) return false;
        State.ShutdownId = id;
        State.ShutdownAt = localNow.AddSeconds(warnSeconds);
        State.ShutdownAcked = false;
        State.ShutdownReason = "parent";
        AddNotice($"A grown-up is turning off this computer in {warnSeconds} seconds. Save your work now!", localNow);
        return true;
    }

    /// <summary>Bedtime right now (the good-night screen): the window from the server, unless a grown-up opened it for a while.</summary>
    public BedtimeInfo? BedtimeNow(DateTimeOffset localNow)
    {
        var b = State.Snap?.Bedtime;
        if (b == null) return null;
        var t = TrueNow(localNow);
        if (t < b.At || t >= b.Until) return null;
        if (State.BedtimeSkipUntil is { } skip && t < skip) return null;
        return b;
    }

    /// <summary>A grown-up's screen PIN on the good-night screen: open for a while (never past the end of bedtime).</summary>
    public void SkipBedtime(DateTimeOffset localNow, int minutes)
    {
        State.BedtimeSkipUntil = TrueNow(localNow).AddMinutes(Math.Clamp(minutes, 1, 240));
        AddNotice($"A grown-up opened the computer for {Math.Clamp(minutes, 1, 240)} minutes. Bedtime comes back after.", localNow);
    }

    /// <summary>A grown-up called the turn-off back during the warning. True when it stopped one.</summary>
    public bool CancelShutdown(string id, DateTimeOffset localNow)
    {
        if (State.ShutdownId != id || State.ShutdownAt == null) return false;
        State.ShutdownAt = null;
        AddNotice("A grown-up stopped the turn off. Keep going!", localNow);
        return true;
    }

    /// <summary>Remember a closed program for "Recently blocked" (the newest 40).</summary>
    public void NoteBlocked(string exe, string? path, string name, DateTimeOffset localNow)
    {
        State.Blocked[exe] = new BlockedInfo { Path = path, Name = name, At = TrueNow(localNow) };
        if (State.Blocked.Count > 40)
            foreach (var k in State.Blocked.OrderBy(x => x.Value.At).Take(State.Blocked.Count - 40).Select(x => x.Key).ToList()) State.Blocked.Remove(k);
    }

    /// <summary>What to send in the next sync. Call <see cref="MarkReported"/> once the server has accepted it.</summary>
    public (string Day, int General, Dictionary<string, int> Apps) UsageToReport()
        => (State.Day, (int)State.OwnGeneral, State.OwnApps.ToDictionary(x => x.Key, x => (int)x.Value));

    public void MarkReported(string day, int general, Dictionary<string, int> apps)
    {
        if (day != State.Day) return;
        State.ReportedGeneral = general;
        State.ReportedApps = new Dictionary<string, int>(apps);
    }

    private void RollDay()
    {
        var snap = State.Snap!;
        State.Day = DateOnly.Parse(State.Day).AddDays(1).ToString("yyyy-MM-dd");
        State.DayEndsAt = State.DayEndsAt.AddDays(1);
        State.OwnGeneral = 0; State.OwnApps.Clear();
        State.OthersGeneral = 0; State.OthersApps.Clear();
        State.ReportedGeneral = 0; State.ReportedApps.Clear();
        State.Warned.Clear();
        // Offline over the reset: today's extras are gone, the base time is what we know.
        snap.Allowance = new AllowanceInfo { BaseMinutes = snap.Allowance.BaseMinutes, GeneralMinutes = snap.Allowance.BaseMinutes };
        snap.Used = new UsedInfo();
        snap.Day = State.Day;
        snap.DayEndsAt = State.DayEndsAt;
    }

    public bool PassActive(DateTimeOffset localNow) => State.PassUntil is { } p && TrueNow(localNow) < p;

    public int GeneralLeft()
    {
        if (State.Snap == null) return 0;
        return (int)Math.Floor(State.Snap.Allowance.GeneralMinutes * 60.0 - State.OwnGeneral - State.OthersGeneral);
    }

    public int AppLeft(string key)
    {
        if (State.Snap == null) return 0;
        var mins = State.Snap.Allowance.AppMinutes.GetValueOrDefault(key);
        return (int)Math.Floor(mins * 60.0 - State.OwnApps.GetValueOrDefault(key) - State.OthersApps.GetValueOrDefault(key));
    }

    /// <summary>Seconds left under an app's daily limit (int.MaxValue when it has none).</summary>
    public int LimitLeft(string key)
    {
        var rule = State.Snap?.Apps.FirstOrDefault(a => a.Key == key);
        if (rule?.LimitMinutes is not { } lim) return int.MaxValue;
        return (int)Math.Floor(lim * 60.0 - State.OwnApps.GetValueOrDefault(key) - State.OthersApps.GetValueOrDefault(key));
    }

    public bool Locked(DateTimeOffset localNow) => State.Snap != null && !PassActive(localNow) && (BedtimeNow(localNow) != null || State.Snap.Locked || (!State.Snap.Paused && GeneralLeft() <= 0));

    /// <summary>Advance by dt seconds.</summary>
    public void Tick(DateTimeOffset localNow, double dt, TickInput input)
    {
        if (State.Snap == null) return;
        for (var guard = 0; guard < 400 && TrueNow(localNow) >= State.DayEndsAt; guard++) RollDay();
        var free = State.Snap.Paused || PassActive(localNow) || Locked(localNow);
        // The computer's clock is time at the screen; a game left running in the background still uses its own budget.
        if (input.Interactive && !free)
        {
            if (!input.ForegroundFree) State.OwnGeneral += dt;
            foreach (var k in input.RunningAllowed.Distinct())
                if (!input.RunningBudgeted.Contains(k) && LimitLeft(k) > 0) State.OwnApps[k] = State.OwnApps.GetValueOrDefault(k) + dt;
        }
        if ((input.Interactive || input.SessionPresent) && !free)
            foreach (var k in input.RunningBudgeted)
                if (AppLeft(k) > 0) State.OwnApps[k] = State.OwnApps.GetValueOrDefault(k) + dt;
        if (input.Interactive && !State.Snap.Paused && !PassActive(localNow)) Warn(localNow, input);
    }

    private void Warn(DateTimeOffset localNow, TickInput input)
    {
        var left = GeneralLeft();
        foreach (var m in State.Snap!.WarnMinutes.OrderByDescending(x => x))
            if (left > 0 && left <= m * 60 && State.Warned.Add($"{State.Day}|g|{m}"))
                AddNotice($"{m} minutes of computer time left.", localNow);
        if (left <= 0 && State.Warned.Add($"{State.Day}|g|0")) AddNotice("Computer time is up for today.", localNow);
        foreach (var k in input.RunningBudgeted)
        {
            var name = State.Snap.Apps.FirstOrDefault(a => a.Key == k)?.Name ?? k;
            var l = AppLeft(k);
            foreach (var m in State.Snap.WarnMinutes.OrderByDescending(x => x))
                if (l > 0 && l <= m * 60 && State.Warned.Add($"{State.Day}|{k}|{m}"))
                    AddNotice($"{m} minutes left in {name}.", localNow);
            if (l <= 0 && State.Warned.Add($"{State.Day}|{k}|0")) AddNotice($"{name} time is up for today.", localNow);
        }
        foreach (var k in input.RunningAllowed.Except(input.RunningBudgeted))
        {
            var name = State.Snap.Apps.FirstOrDefault(a => a.Key == k)?.Name ?? k;
            var l = LimitLeft(k);
            if (l == int.MaxValue) continue;
            foreach (var m in State.Snap.WarnMinutes.OrderByDescending(x => x))
                if (l > 0 && l <= m * 60 && l < left && State.Warned.Add($"{State.Day}|{k}|L{m}"))
                    AddNotice($"{m} minutes left in {name} today.", localNow);
            if (l <= 0 && State.Warned.Add($"{State.Day}|{k}|L0")) AddNotice($"That's all the {name} for today.", localNow);
        }
    }

    /// <summary>A grown-up's emergency code was accepted (checked against the shared secret).</summary>
    public void ApplyUnlock(long counter, DateTimeOffset localNow)
    {
        State.HighestUnlock = Math.Max(State.HighestUnlock, counter);
        if (!State.PendingUnlocks.Contains(counter)) State.PendingUnlocks.Add(counter);
        State.PassUntil = TrueNow(localNow).AddMinutes(PassMinutes);
        AddNotice($"A grown-up unlocked this computer for {PassMinutes} minutes.", localNow);
    }

    public StatusDto Status(DateTimeOffset localNow, bool offline = false)
    {
        var dto = new StatusDto { Offline = offline, Notices = _notices.ToList() };
        var s = State.Snap;
        if (s == null) return dto;
        dto.Kid = s.Kid?.Name;
        dto.DayEndsAt = State.DayEndsAt;
        dto.GeneralSecondsLeft = Math.Max(0, GeneralLeft());
        dto.TotalSeconds = s.Allowance.GeneralMinutes * 60;
        foreach (var a in s.Apps.Where(a => a.Allowed && a.Budgeted))
        {
            var l = AppLeft(a.Key);
            dto.Apps.Add(new AppLeft { Key = a.Key, Name = a.Name, SecondsLeft = Math.Max(0, l) });
            if (l <= 0) dto.BlockedAppKeys.Add(a.Key);
        }
        foreach (var a in s.Apps.Where(a => a.Allowed && !a.Budgeted && a.LimitMinutes != null))
        {
            var l = LimitLeft(a.Key);
            dto.Apps.Add(new AppLeft { Key = a.Key, Name = a.Name, SecondsLeft = Math.Max(0, l), Kind = "limit", LimitMinutes = a.LimitMinutes!.Value });
            if (l <= 0) dto.BlockedAppKeys.Add(a.Key);
        }
        if (PassActive(localNow))
        {
            dto.State = "pass";
            dto.PassSecondsLeft = (int)Math.Max(0, (State.PassUntil!.Value - TrueNow(localNow)).TotalSeconds);
            dto.BlockedAppKeys.Clear();
        }
        else if (BedtimeNow(localNow) is { } bed) { dto.State = "locked"; dto.LockReason = "bedtime"; dto.BedtimeUntil = bed.Until; }
        else if (s.Locked) { dto.State = "locked"; dto.LockReason = "parent"; }
        else if (s.Paused) { dto.State = "paused"; dto.BlockedAppKeys.Clear(); }
        else if (Locked(localNow)) { dto.State = "locked"; dto.LockReason = "time"; }
        else dto.State = "ok";
        if (State.ShutdownAt is { } at && State.ShutdownId != null)
        {
            dto.ShutdownSecondsLeft = (int)Math.Max(0, (at - localNow).TotalSeconds);
            dto.ShutdownReason = State.ShutdownReason ?? "parent";
        }
        return dto;
    }
}
