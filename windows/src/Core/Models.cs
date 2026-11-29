using System.Text.Json;
using System.Text.Json.Serialization;

namespace FamilyScreenWarden.Core;

/// <summary>The shapes the server sends (see windows/SERVER-CONTRACT.md). Names match the server's JSON.</summary>
public sealed class Person { public string Id { get; set; } = ""; public string Name { get; set; } = ""; }

public sealed class PairResult
{
    public string Token { get; set; } = "";
    public string Secret { get; set; } = "";
    public string ComputerId { get; set; } = "";
    public string Name { get; set; } = "";
    public Person? Member { get; set; }
    public int ResetHour { get; set; } = 4;
    public int[] WarnMinutes { get; set; } = { 10, 5 };
}

public sealed class AppRule
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Category { get; set; } = "other";
    public string[] Exes { get; set; } = Array.Empty<string>();
    public bool Allowed { get; set; }
    public bool Budgeted { get; set; }
    /// <summary>Most minutes a day in this app (null = no limit). The time also counts toward the day's computer time.</summary>
    public int? LimitMinutes { get; set; }
    /// <summary>Free time: while it's the app in front, the day's computer time doesn't count down (homework apps).</summary>
    public bool Free { get; set; }
}

public sealed class SiteRule
{
    public string Host { get; set; } = "";
    /// <summary>Shown as a tile on the launcher (a friendly name, or null to leave it off the launcher).</summary>
    public string? Tile { get; set; }
    /// <summary>The server folder it's in ("cat:school"…), so the launcher can sort it with the apps.</summary>
    public string? Folder { get; set; }
    public string? From { get; set; }
    public string? To { get; set; }
}

public sealed class AllowanceInfo
{
    public int GeneralMinutes { get; set; }
    public int BaseMinutes { get; set; }
    public int ExtraMinutes { get; set; }
    public Dictionary<string, int> AppMinutes { get; set; } = new();
}

public sealed class UsedInfo
{
    public int GeneralSeconds { get; set; }
    public Dictionary<string, int> AppSeconds { get; set; } = new();
}

public sealed class Snapshot
{
    public DateTimeOffset ServerTime { get; set; }
    public string Day { get; set; } = "";
    public DateTimeOffset DayEndsAt { get; set; }
    public bool Paused { get; set; }
    public Person? Kid { get; set; }
    public AllowanceInfo Allowance { get; set; } = new();
    public UsedInfo Used { get; set; } = new();
    public List<AppRule> Apps { get; set; } = new();
    public List<SiteRule> Sites { get; set; } = new();
    public int[] WarnMinutes { get; set; } = { 10, 5 };
    /// <summary>A grown-up locked this computer (like "time's up": a reward code, an emergency code or Unlock lifts it).</summary>
    public bool Locked { get; set; }
    /// <summary>A grown-up asked to turn it off: warn, then shut down (once per id).</summary>
    public ShutdownInfo? Shutdown { get; set; }
    /// <summary>"Don't turn off" during the warning: the id of the turn-off to call back.</summary>
    public string? ShutdownCancel { get; set; }
    /// <summary>This kid's "Ask a grown-up" requests from the last day.</summary>
    public List<RequestInfo> Requests { get; set; } = new();
    /// <summary>Emergency codes (counters) that ran out after 24 hours or were cancelled: refuse them.</summary>
    public List<long> VoidUnlocks { get; set; } = new();
    /// <summary>SafeSearch on Google and Bing, and YouTube Restricted Mode, for the kid's account.</summary>
    public SafeSearchInfo SafeSearch { get; set; } = new();
    /// <summary>Safe browsing: only the kid's sites, a filtered web or an open web (the same rules as the kid's phone).</summary>
    public WebInfo Web { get; set; } = new();
    /// <summary>The full-screen launcher that replaces the Windows desktop for the kid.</summary>
    public LauncherSettings Launcher { get; set; } = new();
    /// <summary>"Only watch" switched in the server (null = keep what was picked at setup).</summary>
    public bool? WatchOnly { get; set; }
    /// <summary>Tonight's bedtime: warn, then shut down until it ends (null = none).</summary>
    public BedtimeInfo? Bedtime { get; set; }
    /// <summary>What's switched off in the kid's Windows account.</summary>
    public LockdownInfo Lockdown { get; set; } = new();
    /// <summary>The newest Windows app the server offers (null = none known).</summary>
    public UpdateInfo? Update { get; set; }
    /// <summary>A parent is browsing this PC's folders from the server: list this one.</summary>
    public BrowseRequest? Browse { get; set; }
    /// <summary>Apps a parent asked to install from the server.</summary>
    public List<InstallRequest> Installs { get; set; } = new();
    /// <summary>Check in every 2 seconds for now (a parent is browsing, or something is installing).</summary>
    public bool FastSync { get; set; }
    /// <summary>Set by redeem responses only.</summary>
    public int? Minutes { get; set; }
    public string? AppKey { get; set; }
    /// <summary>Remote desktop (windows/REMOTE.md): when a parent has started a session, the relay URL, single-use
    /// token and mode for this PC's screen-sharing helper. Null the rest of the time.</summary>
    public RemoteStart? Remote { get; set; }
}

/// <summary>
/// The start instruction for a remote-desktop session (windows/REMOTE.md). The server sends it in the sync answer's
/// <c>remote</c> field (camelCase: sessionId, url, token, mode, showIndicator) while a parent is waiting for the PC's
/// helper to join, and re-sends it on every sync until the helper connects; the service ignores a SessionId it is
/// already handling. ShowIndicator is always true and cannot be switched off.
/// </summary>
public sealed class RemoteStart
{
    public string SessionId { get; set; } = "";
    /// <summary>The relay host socket, e.g. wss://app.familyscreenwarden.com/api/remote/host (no query).</summary>
    public string Url { get; set; } = "";
    /// <summary>A single-use secret for this session (not the device's long-term token).</summary>
    public string Token { get; set; } = "";
    /// <summary>"view" or "control". The server relay enforces it; the service passes it on so the helper/indicator can reflect it.</summary>
    public string Mode { get; set; } = "control";
    /// <summary>Always true: the quiet indicator is mandatory and non-defeatable.</summary>
    public bool ShowIndicator { get; set; } = true;
}

public sealed class BrowseRequest { public string Id { get; set; } = ""; public string Path { get; set; } = ""; }
public sealed class InstallRequest { public string Id { get; set; } = ""; public string Name { get; set; } = ""; public string WingetId { get; set; } = ""; }

public sealed class SafeSearchInfo { public bool Search { get; set; } public bool YouTube { get; set; } }

/// <summary>
/// Safe browsing from the server: Mode "sites" (only the kid's sites), "filtered" (anything but Block and names with a
/// blocked word) or "open" (anything but Block). The kid's sites always win.
/// </summary>
public sealed class WebInfo
{
    public string Mode { get; set; } = "sites";
    public List<string> Block { get; set; } = new();
    public List<string> Words { get; set; } = new();
}

public sealed class BedtimeInfo
{
    public DateTimeOffset At { get; set; }
    public DateTimeOffset Until { get; set; }
    public int[] WarnMinutes { get; set; } = { 10, 5 };
}

/// <summary>Lock-downs for the kid's Windows account (policies in the kid's own registry).</summary>
public sealed class LockdownInfo
{
    public bool TaskManager { get; set; } = true;
    public bool Settings { get; set; } = true;
    public bool Store { get; set; } = true;
    public bool CommandLine { get; set; } = true;
}

// ---- The setup wizard (POST /api/warden/setup/check and /setup/pair) ----
public sealed class BedtimeSettings
{
    public bool SchoolOn { get; set; }
    public string SchoolTime { get; set; } = "20:30";
    public bool OtherOn { get; set; }
    public string OtherTime { get; set; } = "21:30";
}

public sealed class SetupKid
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Color { get; set; } = "#5b7cfa";
    public string? Avatar { get; set; }
    public LauncherSettings Launcher { get; set; } = new();
    public LockdownInfo Lockdown { get; set; } = new();
    public SafeSearchInfo SafeSearch { get; set; } = new();
    public BedtimeSettings Bedtime { get; set; } = new();
}

public sealed class SetupCheck
{
    public string Family { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>A pairing code made for one kid (only that kid can be picked).</summary>
    public bool OneKid { get; set; }
    public int MinutesLeft { get; set; }
    public List<SetupKid> Kids { get; set; } = new();
}

public sealed class SetupPaired
{
    public string MemberId { get; set; } = "";
    public string Name { get; set; } = "";
    public string WindowsUser { get; set; } = "";
    public string ComputerId { get; set; } = "";
    public string Token { get; set; } = "";
    public string Secret { get; set; } = "";
}

public sealed class SetupPairResult { public List<SetupPaired> Kids { get; set; } = new(); }

public sealed class LauncherSettings
{
    public bool Enabled { get; set; }
    /// <summary>A name the server keeps per kid. This launcher has one look and ignores it; it is sent back unchanged.</summary>
    public string Layout { get; set; } = "bright";
    /// <summary>galaxy | ocean | jungle | sunset: the launcher's accent colour.</summary>
    public string Theme { get; set; } = "galaxy";
    /// <summary>A grown-up locked the look: the kid can't change it.</summary>
    public bool LookLocked { get; set; }
}

public sealed class UpdateInfo
{
    public string Version { get; set; } = "";
    /// <summary>Where to get the installer: a path on the server ("/api/warden/download?v=…") or a full address.</summary>
    public string Url { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long Size { get; set; }
}

/// <summary>What the launcher shows besides the rules (from POST /api/warden/launcher). Fields the server sends
/// that aren't listed here are ignored.</summary>
public sealed class LauncherInfo
{
    public KidInfo? Kid { get; set; }
    public List<ChoreInfo> Chores { get; set; } = new();
    /// <summary>The family chat (null when the server sends none: the launcher then hides the chat).</summary>
    public List<ChatMessage>? Chat { get; set; }
    /// <summary>Minutes a finished chore adds (after a grown-up approves).</summary>
    public int ChoreMinutes { get; set; } = 15;
    public string? BedtimeText { get; set; }
    public string? DayText { get; set; }
}

public sealed class KidInfo { public string Id { get; set; } = ""; public string Name { get; set; } = ""; public string? Emoji { get; set; } public string? Color { get; set; } }
public sealed class ChoreInfo
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>todo | waiting | done</summary>
    public string Status { get; set; } = "todo";
    public int Minutes { get; set; }
}
public sealed class ChatMessage { public string Id { get; set; } = ""; public string Who { get; set; } = ""; public string? Emoji { get; set; } public string? Color { get; set; } public string Text { get; set; } = ""; public DateTimeOffset At { get; set; } public bool Mine { get; set; } }

public sealed class ShutdownInfo { public string Id { get; set; } = ""; public DateTimeOffset At { get; set; } }

public sealed class RequestInfo
{
    public string Id { get; set; } = "";
    public string Exe { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>pending | allowed | denied</summary>
    public string Status { get; set; } = "pending";
}

public sealed class RequestResult
{
    /// <summary>sent | pending | denied | allowed</summary>
    public string Status { get; set; } = "";
    public string? Id { get; set; }
    public string Message { get; set; } = "";
}

public sealed class LauncherAction
{
    /// <summary>chore | chat | look | ask | parent</summary>
    public string Action { get; set; } = "";
    public string? Id { get; set; }
    public string? Text { get; set; }
    public string? Layout { get; set; }
    public string? Theme { get; set; }
    /// <summary>ask: time | app | site</summary>
    public string? What { get; set; }
    public int? Minutes { get; set; }
}

public sealed class ActResult { public bool Ok { get; set; } public string Message { get; set; } = ""; }

public sealed class InstalledApp
{
    public string Name { get; set; } = "";
    public string? Exe { get; set; }
    public string? Publisher { get; set; }
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    public static string To(object o) => JsonSerializer.Serialize(o, Options);
    public static T? From<T>(string s) => JsonSerializer.Deserialize<T>(s, Options);
}
