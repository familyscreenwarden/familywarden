using FamilyScreenWarden.Core;
using Xunit;

namespace FamilyScreenWarden.Core.Tests;

public class UnlockCodeTests
{
    // Made with the server's own code (Node) for a secret of 32 bytes of 0x07.
    private const string Secret = "BwcHBwcHBwcHBwcHBwcHBwcHBwcHBwcHBwcHBwcHBwc=";

    [Theory]
    [InlineData(1, "59362847")]
    [InlineData(2, "62040409")]
    [InlineData(10, "86528292")]
    public void MatchesTheServer(long counter, string expected) => Assert.Equal(expected, UnlockCodes.Compute(Secret, counter));

    [Fact]
    public void AcceptsTypedWithSpaceAndFindsTheCounter() => Assert.Equal(2, UnlockCodes.TryMatch(Secret, "6204 0409", 0));

    [Fact]
    public void OnlyTheNextFewAreTried() => Assert.Null(UnlockCodes.TryMatch(Secret, "86528292", 0, 5));

    [Fact]
    public void AUsedCodeNeverWorksAgain() => Assert.Null(UnlockCodes.TryMatch(Secret, "59362847", 1));

    [Fact]
    public void WrongLengthIsRefused() => Assert.Null(UnlockCodes.TryMatch(Secret, "1234", 0));

    [Fact]
    public void AVoidedCodeIsRefused() => Assert.Null(UnlockCodes.TryMatch(Secret, "62040409", 0, voided: new HashSet<long> { 2 }));

    [Fact]
    public void VoidedCodesDontUseUpTheWindow() =>
        Assert.Equal(10, UnlockCodes.TryMatch(Secret, "86528292", 0, 5, new HashSet<long> { 1, 2, 3, 4, 5 }));
}

public class AppKeyTests
{
    [Theory]
    [InlineData("Bloons TD 6", "bloons-td-6")]
    [InlineData("Minecraft Java Edition", "minecraft-java-edition")]
    [InlineData("  !!  ", "app")]
    [InlineData("Café Racer", "cafe-racer")]
    public void MatchesTheServer(string name, string key) => Assert.Equal(key, AppKeys.Of(name));

    [Fact]
    public void ExeNameFromPath() => Assert.Equal("javaw.exe", AppKeys.ExeName(@"C:\Program Files\Java\bin\JAVAW.EXE"));
}

public class SiteTests
{
    private static readonly SiteRule[] Rules =
    {
        new() { Host = "khanacademy.org" },
        new() { Host = "school.example.com", From = "08:00", To = "17:00" },
        new() { Host = "late.example.com", From = "20:00", To = "06:00" },
    };

    [Theory]
    [InlineData("khanacademy.org", "12:00", true)]
    [InlineData("www.khanacademy.org", "12:00", true)]
    [InlineData("cdn.khanacademy.org", "12:00", true)]
    [InlineData("notkhanacademy.org", "12:00", false)]
    [InlineData("khanacademy.org.evil.com", "12:00", false)]
    [InlineData("school.example.com", "09:00", true)]
    [InlineData("school.example.com", "18:00", false)]
    [InlineData("late.example.com", "23:00", true)]
    [InlineData("late.example.com", "03:00", true)]
    [InlineData("late.example.com", "12:00", false)]
    [InlineData("youtube.com", "12:00", false)]
    public void Matching(string host, string time, bool ok) => Assert.Equal(ok, SiteMatcher.IsAllowed(host, Rules, TimeSpan.Parse(time)));

    [Fact]
    public void EmptyListBlocksEverything() => Assert.False(SiteMatcher.IsAllowed("khanacademy.org", Array.Empty<SiteRule>(), TimeSpan.Zero));

    private static readonly WebInfo Filtered = new() { Mode = "filtered", Block = new() { "tiktok.com", "khanacademy.org" }, Words = new() { "porn", "casino" } };

    [Theory]
    [InlineData("wikipedia.org", false)]
    [InlineData("m.tiktok.com", true)]
    [InlineData("khanacademy.org", false)] // on the kid's list, so allowed even though it's blocked
    [InlineData("free-porn.net", true)]
    [InlineData("essex.ac.uk", false)]
    [InlineData("school.example.com", false)]
    public void FilteredWeb(string host, bool blocked) => Assert.Equal(blocked, SiteMatcher.IsBlocked(host, Rules, Filtered, TimeSpan.FromHours(12)));

    [Fact]
    public void OnlyTheKidsSitesByDefault()
    {
        Assert.True(SiteMatcher.IsBlocked("wikipedia.org", Rules, new WebInfo(), TimeSpan.FromHours(12)));
        Assert.True(SiteMatcher.IsBlocked("wikipedia.org", Rules, null, TimeSpan.FromHours(12)));
        Assert.False(SiteMatcher.IsBlocked("khanacademy.org", Rules, null, TimeSpan.FromHours(12)));
        Assert.False(SiteMatcher.IsBlocked("wikipedia.org", Rules, new WebInfo { Mode = "open", Block = new() { "tiktok.com" } }, TimeSpan.FromHours(12)));
    }

    [Theory]
    [InlineData("example.com:443", "example.com")]
    [InlineData("http://Example.com/path?x=1", "Example.com")]
    [InlineData("example.com", "example.com")]
    [InlineData("[::1]:8080", "::1")]
    public void HostOf(string target, string host) => Assert.Equal(host, SiteMatcher.HostOf(target));
}

public class EngineTests
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 28, 12, 0, 0, TimeSpan.Zero);

    private static Snapshot Snap(int general = 120, bool paused = false, int usedGeneral = 0)
        => new()
        {
            ServerTime = T0,
            Day = "2026-10-28",
            DayEndsAt = T0.AddHours(16),
            Paused = paused,
            Kid = new Person { Id = "k", Name = "Emma" },
            Allowance = new AllowanceInfo { GeneralMinutes = general, BaseMinutes = general, AppMinutes = new() { ["minecraft"] = 20 } },
            Used = new UsedInfo { GeneralSeconds = usedGeneral },
            Apps = new() { new AppRule { Key = "minecraft", Name = "Minecraft", Allowed = true, Budgeted = true, Exes = new[] { "javaw.exe" } } },
            WarnMinutes = new[] { 10, 5 },
        };

    private static Engine Make(Snapshot? s = null)
    {
        var e = new Engine();
        e.ApplySnapshot(s ?? Snap(), T0);
        return e;
    }

    private static readonly TickInput On = new() { Interactive = true };

    [Fact]
    public void CountsOnlyWhileTheKidIsAtTheScreen()
    {
        var e = Make();
        e.Tick(T0, 60, On);
        e.Tick(T0, 60, new TickInput { Interactive = false });
        Assert.Equal(60, e.State.OwnGeneral);
        Assert.Equal(120 * 60 - 60, e.GeneralLeft());
    }

    [Fact]
    public void PausedClockDoesNotCount()
    {
        var e = Make(Snap(paused: true));
        e.Tick(T0, 600, On);
        Assert.Equal(0, e.State.OwnGeneral);
        Assert.Equal("paused", e.Status(T0).State);
    }

    [Fact]
    public void LocksWhenTimeRunsOutAndStopsCounting()
    {
        var e = Make(Snap(general: 1));
        e.Tick(T0, 59, On);
        Assert.Equal("ok", e.Status(T0).State);
        e.Tick(T0, 5, On);
        Assert.Equal("locked", e.Status(T0).State);
        var own = e.State.OwnGeneral;
        e.Tick(T0, 30, On);
        Assert.Equal(own, e.State.OwnGeneral);
    }

    [Fact]
    public void TimeUsedOnOtherComputersCounts()
    {
        var e = Make(Snap(general: 10, usedGeneral: 540));
        Assert.Equal(60, e.GeneralLeft());
    }

    [Fact]
    public void OwnUsageIsNotCountedTwiceAfterASync()
    {
        var e = Make(Snap(general: 10));
        e.Tick(T0, 120, On);
        var u = e.UsageToReport();
        e.MarkReported(u.Day, u.General, u.Apps);
        e.ApplySnapshot(Snap(general: 10, usedGeneral: 120 + 60), T0); // server total: ours 120 + another computer's 60
        Assert.Equal(60, e.State.OthersGeneral);
        Assert.Equal(600 - 120 - 60, e.GeneralLeft());
    }

    [Fact]
    public void WarnsAtTenAndFiveMinutesOnce()
    {
        var e = Make(Snap(general: 11));
        e.Tick(T0, 59, On);
        e.Tick(T0, 1, On);
        e.Tick(T0, 1, On);
        var texts = e.Status(T0).Notices.Select(n => n.Text).ToList();
        Assert.Single(texts, t => t.StartsWith("10 minutes"));
        e.Tick(T0, 300, On);
        Assert.Single(e.Status(T0).Notices, n => n.Text.StartsWith("5 minutes"));
    }

    [Fact]
    public void AppBudgetBlocksItAndOnlyCountsWhileRunning()
    {
        var e = Make();
        e.Tick(T0, 60, new TickInput { Interactive = true, RunningBudgeted = new[] { "minecraft" } });
        Assert.Equal(20 * 60 - 60, e.AppLeft("minecraft"));
        e.Tick(T0, 60, On);
        Assert.Equal(20 * 60 - 60, e.AppLeft("minecraft"));
        e.Tick(T0, 20 * 60, new TickInput { Interactive = true, RunningBudgeted = new[] { "minecraft" } });
        Assert.Contains("minecraft", e.Status(T0).BlockedAppKeys);
        Assert.Equal("ok", e.Status(T0).State);
    }

    [Fact]
    public void AGameLeftRunningWhileTheScreenIsLockedStillUsesItsBudget()
    {
        var e = Make();
        e.Tick(T0, 60, new TickInput { Interactive = false, SessionPresent = true, RunningBudgeted = new[] { "minecraft" } });
        Assert.Equal(0, e.State.OwnGeneral);
        Assert.Equal(20 * 60 - 60, e.AppLeft("minecraft"));
    }

    [Fact]
    public void BudgetedAppWithNoMinutesIsBlocked()
    {
        var s = Snap();
        s.Allowance.AppMinutes.Clear();
        Assert.Contains("minecraft", Make(s).Status(T0).BlockedAppKeys);
    }

    [Fact]
    public void EmergencyPassLiftsTheLockForAnHour()
    {
        var e = Make(Snap(general: 1));
        e.Tick(T0, 70, On);
        Assert.Equal("locked", e.Status(T0).State);
        e.ApplyUnlock(7, T0);
        Assert.Equal(7, e.State.HighestUnlock);
        Assert.Equal("pass", e.Status(T0).State);
        Assert.Equal("locked", e.Status(T0.AddMinutes(61)).State);
    }

    [Fact]
    public void NewDayResetsEvenOffline()
    {
        var s = Snap(general: 120);
        s.Allowance.GeneralMinutes = 150; // 30 extra minutes today
        var e = Make(s);
        e.Tick(T0, 600, On);
        var next = T0.AddHours(17);
        e.Tick(next, 1, On);
        Assert.Equal("2026-10-29", e.State.Day);
        Assert.Equal(1, e.State.OwnGeneral);
        Assert.Equal(120 * 60 - 1, e.GeneralLeft());
    }

    [Fact]
    public void TheServersClockWinsOverTheComputersClock()
    {
        var e = new Engine();
        var wrongLocal = T0.AddHours(-5);
        e.ApplySnapshot(Snap(), wrongLocal);
        Assert.Equal(T0, e.TrueNow(wrongLocal).ToUniversalTime());
    }

    [Fact]
    public void NoSnapshotMeansNothingIsLocked()
    {
        var e = new Engine();
        Assert.Equal("unpaired", e.Status(T0).State);
        Assert.False(e.Locked(T0));
    }
}

public class ProcessPolicyTests
{
    private const string Win = @"C:\Windows";

    private static AppRule[] Rules => new[]
    {
        new AppRule { Key = "minecraft", Name = "Minecraft", Allowed = true, Budgeted = true, Exes = new[] { "javaw.exe" } },
        new AppRule { Key = "chrome", Name = "Chrome", Allowed = true, Exes = new[] { "chrome.exe" } },
        new AppRule { Key = "steam", Name = "Steam", Allowed = false, Exes = Array.Empty<string>() },
        new AppRule { Key = "epic-games-launcher", Name = "Epic Games Launcher", Allowed = true, Exes = Array.Empty<string>() },
        new AppRule { Key = "fortnite", Name = "Fortnite", Allowed = true, Budgeted = true, Exes = Array.Empty<string>() },
    };

    private static Classified Of(string name, string path, params ProcInfo[] others)
    {
        var p = new ProcInfo(1, name, path);
        return ProcessPolicy.ClassifyAll(new[] { p }.Concat(others), Rules, Win).First(c => c.Proc.Pid == 1);
    }

    [Fact] public void WindowsOwnProgramsAreLeftAlone() => Assert.Equal(Verdict.Ignore, Of("explorer.exe", @"C:\Windows\explorer.exe").Verdict);
    [Fact] public void UnknownProgramsAreBlocked() => Assert.Equal(Verdict.Block, Of("somegame.exe", @"C:\Games\somegame.exe").Verdict);
    [Fact] public void AllowedAppIsAllowed() => Assert.Equal(Verdict.Allow, Of("chrome.exe", @"C:\Program Files\Google\Chrome\Application\chrome.exe").Verdict);
    [Fact] public void BudgetedAppIsBudgeted() => Assert.Equal(Verdict.AllowBudgeted, Of("JAVAW.EXE", @"C:\Program Files\Java\bin\javaw.exe").Verdict);
    [Fact] public void MatchesByNameKeyWhenNoExeIsListed() => Assert.Equal(Verdict.Block, Of("steam.exe", @"C:\Program Files (x86)\Steam\steam.exe").Verdict);
    [Fact] public void OurOwnAppsAreNeverBlocked() => Assert.Equal(Verdict.Ignore, Of("ScreenWardenUi.exe", @"C:\Program Files\Family Screen Warden\ScreenWardenUi.exe").Verdict);
    [Fact] public void MicrosoftStoreAppsAreLeftAlone() => Assert.Equal(Verdict.Ignore, Of("CalculatorApp.exe", @"C:\Program Files\WindowsApps\Microsoft.WindowsCalculator_1\CalculatorApp.exe").Verdict);

    [Fact]
    public void AHelperInsideAnAllowedAppsFolderFollowsIt()
    {
        var main = new ProcInfo(2, "chrome.exe", @"C:\Program Files\Google\Chrome\Application\chrome.exe");
        var c = Of("chrome_proxy.exe", @"C:\Program Files\Google\Chrome\Application\chrome_proxy.exe", main);
        Assert.Equal(Verdict.Allow, c.Verdict);
    }

    [Fact]
    public void AHelperInsideABlockedAppsFolderIsBlockedToo()
    {
        var main = new ProcInfo(2, "steam.exe", @"C:\Program Files (x86)\Steam\steam.exe");
        var c = Of("steamwebhelper.exe", @"C:\Program Files (x86)\Steam\bin\cef\steamwebhelper.exe", main);
        Assert.Equal(Verdict.Block, c.Verdict);
        Assert.Equal("steam", c.Rule?.Key);
    }

    [Fact] public void EpicLauncherMatchesWithoutSpaces() => Assert.Equal(Verdict.Allow, Of("EpicGamesLauncher.exe", @"C:\Program Files (x86)\Epic Games\Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe").Verdict);
    [Fact] public void EpicWebHelperInAnotherFolderFollowsTheLauncher() => Assert.Equal(Verdict.Allow, Of("EpicWebHelper.exe", @"C:\Program Files (x86)\Epic Games\Launcher\Engine\Binaries\Win64\EpicWebHelper.exe").Verdict);
    [Fact] public void GameProgramWithALongerNameFollowsTheGame() => Assert.Equal(Verdict.AllowBudgeted, Of("FortniteClient-Win64-Shipping.exe", @"C:\Program Files\Epic Games\Fortnite\FortniteGame\Binaries\Win64\FortniteClient-Win64-Shipping.exe").Verdict);
    [Fact] public void SteamHelpersStayBlockedWithSteam() => Assert.Equal(Verdict.Block, Of("steamwebhelper.exe", @"C:\Program Files (x86)\Steam\bin\cef\cef.win7x64\steamwebhelper.exe").Verdict);
    [Fact] public void OtherProgramsStillBlocked() => Assert.Equal(Verdict.Block, Of("notepad++.exe", @"C:\Program Files\Notepad++\notepad++.exe").Verdict);

    [Fact]
    public void ShallowFoldersDoNotAdoptStrangers()
    {
        var main = new ProcInfo(2, "chrome.exe", @"C:\Tools\chrome.exe");
        var c = Of("other.exe", @"C:\Tools\other.exe", main);
        Assert.Equal(Verdict.Block, c.Verdict);
    }
}

public class SnapshotJsonTests
{
    [Fact]
    public void ReadsWhatTheServerSends()
    {
        const string json = """
        {"serverTime":"2026-10-28T12:00:00.000Z","day":"2026-10-28","dayEndsAt":"2026-10-29T10:00:00.000Z","paused":false,
         "kid":{"id":"a","name":"Emma"},
         "allowance":{"generalMinutes":155,"baseMinutes":120,"extraMinutes":35,"appMinutes":{"minecraft-java-edition":20}},
         "used":{"generalSeconds":600,"appSeconds":{"minecraft-java-edition":300}},
         "apps":[{"id":"1","key":"minecraft-java-edition","name":"Minecraft Java Edition","category":"game","exes":["javaw.exe"],"allowed":true,"budgeted":true}],
         "sites":[{"host":"khanacademy.org","from":"08:00","to":null}],"warnMinutes":[10,5],"minutes":20,"appKey":"minecraft-java-edition","ok":true}
        """;
        var s = Json.From<Snapshot>(json)!;
        Assert.Equal(155, s.Allowance.GeneralMinutes);
        Assert.Equal(20, s.Allowance.AppMinutes["minecraft-java-edition"]);
        Assert.Equal(300, s.Used.AppSeconds["minecraft-java-edition"]);
        Assert.True(s.Apps[0].Budgeted);
        Assert.Equal("08:00", s.Sites[0].From);
        Assert.Equal(20, s.Minutes);
        Assert.Equal(2026, s.DayEndsAt.Year);
        Assert.Empty(s.VoidUnlocks);
        Assert.Equal(new long[] { 4, 3 }, Json.From<Snapshot>("""{"voidUnlocks":[4,3]}""")!.VoidUnlocks);
    }

    [Fact]
    public void ReadsThePairingAnswer()
    {
        var p = Json.From<PairResult>("""{"token":"t","secret":"s","computerId":"c","name":"PC","member":{"id":"a","name":"Emma"},"resetHour":4,"warnMinutes":[10,5]}""")!;
        Assert.Equal("Emma", p.Member!.Name);
        Assert.Equal(new[] { 10, 5 }, p.WarnMinutes);
    }
}

public class AskTests
{
    private static Snapshot Snap(params RequestInfo[] reqs) => new()
    {
        ServerTime = DateTimeOffset.UtcNow, Day = "2026-10-28", DayEndsAt = DateTimeOffset.UtcNow.AddHours(8),
        Allowance = new AllowanceInfo { GeneralMinutes = 60, BaseMinutes = 60 }, Requests = reqs.ToList(),
    };

    [Fact]
    public void TheKidHearsTheAnswerOnce()
    {
        var e = new Engine();
        var now = DateTimeOffset.UtcNow;
        e.State.Asked["r1"] = "eosbootstrapper.exe";
        e.ApplySnapshot(Snap(new RequestInfo { Id = "r1", Name = "EOSBootstrapper", Status = "pending" }), now);
        Assert.Empty(e.Status(now).Notices);
        e.ApplySnapshot(Snap(new RequestInfo { Id = "r1", Name = "EOSBootstrapper", Status = "allowed" }), now);
        Assert.Contains(e.Status(now).Notices, n => n.Text.Contains("allowed EOSBootstrapper"));
        Assert.Empty(e.State.Asked);
        e.ApplySnapshot(Snap(new RequestInfo { Id = "r1", Name = "EOSBootstrapper", Status = "allowed" }), now);
        Assert.Single(e.Status(now).Notices);
    }

    [Fact]
    public void BlockedListKeepsTheNewest40()
    {
        var e = new Engine();
        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < 45; i++) e.NoteBlocked($"p{i}.exe", null, $"P{i}", now.AddSeconds(i));
        Assert.Equal(40, e.State.Blocked.Count);
        Assert.DoesNotContain("p0.exe", e.State.Blocked.Keys);
    }

    [Fact]
    public void EosBootstrapperFollowsTheEpicLauncher()
    {
        var rules = new[] { new AppRule { Key = "epic-games-launcher", Name = "Epic Games Launcher", Allowed = true } };
        var c = ProcessPolicy.ClassifyAll(new[] { new ProcInfo(1, "eosbootstrapper.exe", @"C:\Program Files\Epic Games\Fortnite\EOSBootstrapper.exe") }, rules, @"C:\Windows");
        Assert.Equal(Verdict.Allow, c[0].Verdict);
    }
}

public class RemoteTests
{
    private static Snapshot Snap(bool locked = false, int minutes = 60) => new()
    {
        ServerTime = DateTimeOffset.UtcNow, Day = "2026-10-29", DayEndsAt = DateTimeOffset.UtcNow.AddHours(8), Locked = locked,
        Allowance = new AllowanceInfo { GeneralMinutes = minutes, BaseMinutes = minutes },
    };

    [Fact]
    public void AGrownUpsLockLocksWithTimeLeft()
    {
        var e = new Engine();
        var now = DateTimeOffset.UtcNow;
        e.ApplySnapshot(Snap(locked: true), now);
        var s = e.Status(now);
        Assert.Equal("locked", s.State);
        Assert.Equal("parent", s.LockReason);
        Assert.True(s.GeneralSecondsLeft > 0);
        // Locked time doesn't count.
        e.Tick(now, 30, new TickInput { Interactive = true, SessionPresent = true });
        Assert.Equal(0, e.State.OwnGeneral);
        e.ApplySnapshot(Snap(), now);
        Assert.Equal("ok", e.Status(now).State);
    }

    [Fact]
    public void TimeUpSaysWhy()
    {
        var e = new Engine();
        var now = DateTimeOffset.UtcNow;
        e.ApplySnapshot(Snap(minutes: 0), now);
        Assert.Equal("time", e.Status(now).LockReason);
    }

    [Fact]
    public void TurnOffWarnsOnceAndCountsDown()
    {
        var e = new Engine();
        var now = DateTimeOffset.UtcNow;
        e.ApplySnapshot(Snap(), now);
        Assert.True(e.StartShutdown("s1", now));
        Assert.False(e.StartShutdown("s1", now));
        Assert.InRange(e.Status(now.AddSeconds(10)).ShutdownSecondsLeft ?? -1, 49, 50);
        Assert.Contains(e.Status(now).Notices, n => n.Text.Contains("turning off"));
    }

    [Fact]
    public void DontTurnOffStopsTheCountdown()
    {
        var e = new Engine();
        var now = DateTimeOffset.UtcNow;
        e.ApplySnapshot(Snap(), now);
        e.StartShutdown("s1", now);
        Assert.False(e.CancelShutdown("other", now));
        Assert.True(e.CancelShutdown("s1", now));
        Assert.Null(e.Status(now).ShutdownSecondsLeft);
        Assert.False(e.CancelShutdown("s1", now));
        Assert.False(e.StartShutdown("s1", now)); // the same request never starts again
    }

    [Fact]
    public void BlockedSitesKeepTheNewest40()
    {
        var e = new Engine();
        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < 45; i++) e.NoteBlockedSite($"s{i}.com", now.AddSeconds(i));
        Assert.Equal(40, e.State.BlockedSites.Count);
        Assert.DoesNotContain("s0.com", e.State.BlockedSites.Keys);
    }
}
