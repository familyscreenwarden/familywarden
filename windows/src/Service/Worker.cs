using System.Diagnostics;
using FamilyScreenWarden.Core;
using Microsoft.Extensions.Hosting;

namespace FamilyScreenWarden.Service;

/// <summary>
/// The Windows service: one KidWorker per kid's Windows account on this PC (each is its own computer on the server),
/// plus what they share: the lock screen's pipe (each request goes to the kid whose session it came from), the website
/// filter and updates.
/// </summary>
internal sealed class Worker : BackgroundService
{
    private readonly Shared _shared = new();
    private List<KidWorker> _kids = new();
    private Config? _cfg;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        Log.Write("Service starting " + Paths.Version);
        _cfg = Config.Load();
        if (_cfg != null)
        {
            foreach (var k in _cfg.Kids)
            {
                try { _kids.Add(new KidWorker(_cfg, k, _shared)); }
                catch (Exception e) { Log.Write($"Can't start {k.WindowsUser}: {e.Message}"); }
            }
            Log.Write("Kids on this PC: " + (_kids.Count > 0 ? string.Join(", ", _kids.Select(k => k.WindowsUser)) : "none"));
        }
        var pipe = new PipeHost(HandlePipe);
        var tasks = new List<Task> { pipe.Run(ct) };
        if (_cfg != null && _kids.Count > 0)
        {
            Browsers.Apply(_cfg.ProxyPort);
            var proxy = new FilterProxy(_cfg.ProxyPort, () => _kids.Any(k => k.KidSession != null), session => _kids.FirstOrDefault(k => k.KidSession == session)?.Filter);
            tasks.Add(Guard("filter", () => proxy.Run(ct)));
            tasks.Add(Guard("clock", () => ClockLoop(ct)));
            foreach (var k in _kids) tasks.Add(Guard("sync " + k.WindowsUser, () => k.SyncLoop(ct)));
            tasks.Add(Guard("upkeep", () => UpkeepLoop(ct)));
        }
        else Log.Write("Not set up yet. Run the Family Screen Warden setup (ScreenWardenUi.exe --setup).");
        await Task.WhenAll(tasks);
    }

    private static async Task Guard(string name, Func<Task> body)
    {
        try { await body(); }
        catch (OperationCanceledException) { }
        catch (Exception e) { Log.Write($"{name} stopped: {e}"); }
    }

    /// <summary>Every second: each kid's rules. Their counters are saved every 15 seconds.</summary>
    private async Task ClockLoop(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var last = sw.Elapsed;
        var lastSave = DateTime.UtcNow;
        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(1000, ct);
            var elapsed = sw.Elapsed;
            var dt = (elapsed - last).TotalSeconds;
            last = elapsed;
            if (dt > 5) dt = 0; // the computer was asleep
            foreach (var k in _kids)
            {
                try { k.Step(dt); }
                catch (Exception e) { Log.Write($"Step failed ({k.WindowsUser}): {e}"); }
            }
            if ((DateTime.UtcNow - lastSave).TotalSeconds >= 15)
            {
                lastSave = DateTime.UtcNow;
                foreach (var k in _kids) k.SaveState();
            }
        }
        foreach (var k in _kids) { k.SaveState(); k.StopRemote(); }
    }

    /// <summary>Launcher extras for each kid, and updates (only while nobody uses the PC).</summary>
    private async Task UpkeepLoop(CancellationToken ct)
    {
        await Task.Delay(TimeSpan.FromSeconds(20), ct);
        while (!ct.IsCancellationRequested)
        {
            foreach (var k in _kids)
            {
                try { await k.Upkeep(ct); }
                catch (Exception e) when (e is not OperationCanceledException) { Log.Write($"Upkeep ({k.WindowsUser}): {e.Message}"); }
            }
            var withSnap = _kids.Where(k => k.Snap != null).ToList();
            if (withSnap.Count > 0)
            {
                // The newest version, as the server tells any of the kids' computers.
                var src = withSnap.FirstOrDefault(k => k.Snap!.Update != null) ?? withSnap[0];
                var idle = !_kids.Any(k => k.InUse);
                if (_shared.Updater.Due(src.Snap!.Update, idle, _shared.ForceUpdate))
                {
                    _shared.ForceUpdate = false;
                    await _shared.Updater.Install(src.Api, src.Snap!.Update!, ct);
                }
            }
            await Task.Delay(TimeSpan.FromSeconds(15), ct);
        }
    }

    /// <summary>The lock screen or launcher in some Windows session: answer as that session's kid.</summary>
    private Task<PipeReply> HandlePipe(PipeRequest r, int session)
    {
        var kid = _kids.FirstOrDefault(k => k.KidSession == session);
        if (kid != null) return kid.HandlePipe(r);
        if (_cfg == null || _kids.Count == 0) return Task.FromResult(new PipeReply { Ok = false, Message = "This computer isn't set up yet." });
        // Not a kid's session (a grown-up, or the kid's sign-in hasn't been noticed yet: it is within a second).
        return Task.FromResult(new PipeReply { Ok = false, Message = "This account isn't limited by Family Screen Warden." });
    }
}
