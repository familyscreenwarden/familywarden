using FamilyScreenWarden.Core;
using Xunit;

namespace FamilyScreenWarden.Tests;

public class BedtimeTests
{
    private static Engine AtBedtime(DateTimeOffset now)
    {
        var e = new Engine();
        e.ApplySnapshot(new Snapshot
        {
            ServerTime = now, Day = "2026-11-02", DayEndsAt = now.AddHours(8), Allowance = new AllowanceInfo { GeneralMinutes = 120 },
            Bedtime = new BedtimeInfo { At = DateTimeOffset.Parse("2026-11-02T20:30:00Z"), Until = DateTimeOffset.Parse("2026-11-03T06:00:00Z") },
        }, now);
        return e;
    }

    [Fact]
    public void BedtimeIsAGoodNightScreenNotAShutdown()
    {
        var before = DateTimeOffset.Parse("2026-11-02T20:00:00Z");
        var e = AtBedtime(before);
        Assert.Equal("ok", e.Status(before).State);
        var t = before.AddMinutes(31); // 20:31
        var s = e.Status(t);
        Assert.Equal("locked", s.State);
        Assert.Equal("bedtime", s.LockReason);
        Assert.Equal(DateTimeOffset.Parse("2026-11-03T06:00:00Z"), s.BedtimeUntil);
        Assert.Null(s.ShutdownSecondsLeft); // never turns the PC off
        // Turned on again at 2 am: still the good-night screen.
        Assert.Equal("bedtime", e.Status(DateTimeOffset.Parse("2026-11-03T02:00:00Z")).LockReason);
        Assert.NotEqual("bedtime", e.Status(DateTimeOffset.Parse("2026-11-03T06:00:01Z")).LockReason); // morning
    }

    [Fact]
    public void AGrownUpCanOpenItForAWhile()
    {
        var t = DateTimeOffset.Parse("2026-11-02T20:00:00Z");
        var e = AtBedtime(t);
        var at = t.AddMinutes(40); // 20:40, bedtime
        e.SkipBedtime(at, 30);
        Assert.NotEqual("bedtime", e.Status(at.AddMinutes(10)).LockReason);
        Assert.Equal("bedtime", e.Status(at.AddMinutes(31)).LockReason);
    }

    [Fact]
    public void AGrownUpsTurnOffIsStillATurnOff()
    {
        var now = DateTimeOffset.Parse("2026-11-02T18:00:00Z");
        var e = AtBedtime(now);
        Assert.True(e.StartShutdown(Guid.NewGuid().ToString(), now));
        Assert.Equal("parent", e.Status(now).ShutdownReason);
        Assert.Equal(60, e.Status(now).ShutdownSecondsLeft);
    }

    [Fact]
    public void SnapshotCarriesBedtimeAndLockdowns()
    {
        var s = Json.From<Snapshot>("""
            {"day":"2026-11-02","bedtime":{"at":"2026-11-02T20:30:00.000Z","until":"2026-11-03T06:00:00.000Z","warnMinutes":[10,5]},
             "lockdown":{"taskManager":true,"settings":false,"store":true,"commandLine":false}}
            """)!;
        Assert.Equal(DateTimeOffset.Parse("2026-11-02T20:30:00Z"), s.Bedtime!.At);
        Assert.Equal(new[] { 10, 5 }, s.Bedtime.WarnMinutes);
        Assert.True(s.Lockdown.TaskManager);
        Assert.False(s.Lockdown.Settings);
        // An older server: no lock-down info means everything on (the safe default), no bedtime.
        var old = Json.From<Snapshot>("""{"day":"2026-11-02"}""")!;
        Assert.Null(old.Bedtime);
        Assert.True(old.Lockdown.CommandLine);
    }

    [Fact]
    public void SetupCheckReadsTheKids()
    {
        var c = Json.From<SetupCheck>("""
            {"family":"Example Family","name":"Kids PC","oneKid":false,"minutesLeft":27,"kids":[{"id":"k1","name":"Ben","color":"#5b7cfa","avatar":"🚀",
             "launcher":{"enabled":true,"layout":"gamer","theme":"galaxy","lookLocked":false},
             "lockdown":{"taskManager":true,"settings":true,"store":true,"commandLine":true},"safeSearch":{"search":true,"youTube":false},
             "bedtime":{"schoolOn":true,"schoolTime":"20:30","otherOn":true,"otherTime":"21:30"}}]}
            """)!;
        Assert.Equal("Example Family", c.Family);
        Assert.Single(c.Kids);
        Assert.Equal("gamer", c.Kids[0].Launcher.Layout);
        Assert.False(c.Kids[0].SafeSearch.YouTube);
        Assert.Equal("20:30", c.Kids[0].Bedtime.SchoolTime);
    }
}
