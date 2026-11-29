using FamilyScreenWarden.Core;
using Xunit;

namespace FamilyScreenWarden.Tests;

public class SafeSearchTests
{
    private static readonly SafeSearchInfo Both = new() { Search = true, YouTube = true };

    [Theory]
    [InlineData("www.google.com", "forcesafesearch.google.com")]
    [InlineData("google.com", "forcesafesearch.google.com")]
    [InlineData("www.google.co.uk", "forcesafesearch.google.com")]
    [InlineData("www.google.com.au", "forcesafesearch.google.com")]
    [InlineData("www.bing.com", "strict.bing.com")]
    [InlineData("www.youtube.com", "restrict.youtube.com")]
    [InlineData("m.youtube.com", "restrict.youtube.com")]
    [InlineData("youtubei.googleapis.com", "restrict.youtube.com")]
    [InlineData("mail.google.com", "mail.google.com")]
    [InlineData("docs.google.com", "docs.google.com")]
    [InlineData("khanacademy.org", "khanacademy.org")]
    public void SendsSearchesToTheSafeAddress(string host, string upstream) => Assert.Equal(upstream, SafeSearch.Upstream(host, Both));

    [Fact]
    public void OffMeansUntouched()
    {
        Assert.Equal("www.google.com", SafeSearch.Upstream("www.google.com", new SafeSearchInfo()));
        Assert.Equal("www.youtube.com", SafeSearch.Upstream("www.youtube.com", new SafeSearchInfo { Search = true }));
        Assert.Equal("www.google.com", SafeSearch.Upstream("www.google.com", null));
    }

    [Fact]
    public void NotFooledByLookalikes()
    {
        Assert.False(SafeSearch.IsGoogleSearch("google.example.com"));
        Assert.False(SafeSearch.IsGoogleSearch("googlefoo.com"));
        Assert.False(SafeSearch.IsGoogleSearch("google.verylongtld"));
    }
}

public class AppLimitTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 2, 15, 0, 0, TimeSpan.Zero);

    private static Engine Make(int limit = 30, int usedApp = 0)
    {
        var e = new Engine();
        e.ApplySnapshot(new Snapshot
        {
            ServerTime = T0, Day = "2026-11-02", DayEndsAt = T0.AddHours(13),
            Allowance = new AllowanceInfo { GeneralMinutes = 120, BaseMinutes = 120 },
            Used = new UsedInfo { AppSeconds = new() { ["roblox"] = usedApp } },
            Apps = new()
            {
                new AppRule { Key = "roblox", Name = "Roblox", Allowed = true, LimitMinutes = limit },
                new AppRule { Key = "word", Name = "Word", Allowed = true, Free = true },
                new AppRule { Key = "chrome", Name = "Chrome", Allowed = true },
            },
            WarnMinutes = new[] { 10, 5 },
        }, T0);
        return e;
    }

    [Fact]
    public void ALimitedAppCountsTowardBothItsLimitAndTheDay()
    {
        var e = Make();
        e.Tick(T0, 600, new TickInput { Interactive = true, RunningAllowed = new[] { "roblox" } });
        Assert.Equal(20 * 60, e.LimitLeft("roblox"));
        Assert.Equal(110 * 60, e.GeneralLeft());
    }

    [Fact]
    public void UsedUpAppIsBlockedButTheDayGoesOn()
    {
        var e = Make(limit: 30, usedApp: 30 * 60);
        var s = e.Status(T0);
        Assert.Equal("ok", s.State);
        Assert.Contains("roblox", s.BlockedAppKeys);
        Assert.Contains(s.Apps, a => a.Key == "roblox" && a.Kind == "limit" && a.SecondsLeft == 0);
    }

    [Fact]
    public void LimitTimeFromOtherComputersCounts()
    {
        var e = Make(limit: 30, usedApp: 25 * 60);
        Assert.Equal(5 * 60, e.LimitLeft("roblox"));
    }

    [Fact]
    public void NoLimitMeansNoBlock()
    {
        var e = Make();
        e.Tick(T0, 3000, new TickInput { Interactive = true, RunningAllowed = new[] { "chrome" } });
        Assert.Equal(int.MaxValue, e.LimitLeft("chrome"));
        Assert.DoesNotContain("chrome", e.Status(T0).BlockedAppKeys);
        // Its minutes are still kept for the reports.
        Assert.Equal(3000, e.UsageToReport().Apps["chrome"]);
    }

    [Fact]
    public void FreeAppInFrontDoesNotUseTheDaysTime()
    {
        var e = Make();
        e.Tick(T0, 600, new TickInput { Interactive = true, RunningAllowed = new[] { "word" }, ForegroundFree = true });
        Assert.Equal(120 * 60, e.GeneralLeft());
        e.Tick(T0, 600, new TickInput { Interactive = true, RunningAllowed = new[] { "word" }, ForegroundFree = false });
        Assert.Equal(110 * 60, e.GeneralLeft());
    }

    [Fact]
    public void WarnsBeforeTheLimit()
    {
        var e = Make(limit: 30, usedApp: 21 * 60);
        e.Tick(T0, 60, new TickInput { Interactive = true, RunningAllowed = new[] { "roblox" } });
        Assert.Contains(e.Status(T0).Notices, n => n.Text.Contains("10 minutes left in Roblox"));
    }
}

public class PinnedFolderTests
{
    [Fact]
    public void OnlyTheCopyInItsOwnFolderIsAllowed()
    {
        var rules = new List<AppRule> { new() { Key = "paint-box", Name = "Paint Box", Exes = new[] { "paintbox.exe" }, Allowed = true } };
        var pinned = new Dictionary<string, string> { ["paint-box"] = @"C:\Program Files\Paint Box" };
        var procs = new[]
        {
            new ProcInfo(1, "paintbox.exe", @"C:\Program Files\Paint Box\PaintBox.exe"),
            new ProcInfo(2, "paintbox.exe", @"C:\Users\kid\Downloads\PaintBox.exe"),
        };
        var r = ProcessPolicy.ClassifyAll(procs, rules, @"C:\Windows", pinned);
        Assert.Equal(Verdict.Allow, r[0].Verdict);
        Assert.Equal(Verdict.Block, r[1].Verdict);
    }
}
