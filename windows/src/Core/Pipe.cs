namespace FamilyScreenWarden.Core;

public static class PipeNames { public const string Service = "ScreenWarden"; }

public sealed class PipeRequest
{
    public string Cmd { get; set; } = "";
    public bool Locked { get; set; }
    /// <summary>"status": seconds since the kid last touched the keyboard or mouse.</summary>
    public int? IdleSeconds { get; set; }
    /// <summary>"status": the program file of the window in front (to tell free-time apps apart).</summary>
    public string? Foreground { get; set; }
    public string? Code { get; set; }
    /// <summary>"ask": the program to ask about.</summary>
    public AskInfo? Ask { get; set; }
    /// <summary>"act": something the kid did on the launcher.</summary>
    public LauncherAction? Act { get; set; }
    /// <summary>"desktop": minutes of normal Windows desktop a grown-up asked for (0 = back to the launcher).</summary>
    public int? Minutes { get; set; }
    /// <summary>"status": the programs that have a window on the kid's screen right now. Only these are closed (a program
    /// with no window is a helper: a driver's, OneDrive's, a remote-support tool's), unless it belongs to a blocked app.</summary>
    public List<int>? WindowPids { get; set; }
    /// <summary>"note": a line for the service's log (the launcher opened something, or couldn't).</summary>
    public string? Text { get; set; }
}

public sealed class PipeReply
{
    public bool Ok { get; set; }
    public string? Message { get; set; }
    public StatusDto? Status { get; set; }
    /// <summary>"launcher": everything the launcher page shows.</summary>
    public LauncherView? Launcher { get; set; }
    /// <summary>"status": a parent is viewing or controlling this PC right now (the screen-sharing helper is running).
    /// Drives the quiet indicator in the kid's session; always reflects the live helper, so it can't be switched off.</summary>
    public bool Remote { get; set; }
}

/// <summary>The launcher page's data: the rules from the last sync plus chores and the family chat (from the server).</summary>
public sealed class LauncherView
{
    public string ServerUrl { get; set; } = "";
    public LauncherSettings Settings { get; set; } = new();
    public List<AppRule> Apps { get; set; } = new();
    public List<SiteRule> Sites { get; set; } = new();
    public LauncherInfo? Info { get; set; }
    /// <summary>A grown-up opened the normal desktop until then.</summary>
    public DateTimeOffset? DesktopUntil { get; set; }
    public string AppVersion { get; set; } = "";
    public string? UpdateWaiting { get; set; }
}
