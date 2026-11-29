using System.Diagnostics;
using System.Security.Cryptography;
using FamilyScreenWarden.Core;

namespace FamilyScreenWarden.Service;

/// <summary>
/// Keeps the app up to date by itself. The server says which version is newest (the "update" part of every sync answer;
/// see windows/SERVER-CONTRACT.md). When a newer one shows up, it is installed 5–10 minutes later, but only while nobody is using the
/// kid's account (signed out, screen locked, or no keyboard/mouse for 10 minutes), so a game is never cut off.
/// The installer is checked against the SHA-256 the server gave before it runs.
/// </summary>
internal sealed class Updater
{
    private readonly Random _rnd = new();
    private string? _seenVersion;
    private DateTime _seenAt;
    private TimeSpan _wait;
    private DateTime _retryAfter = DateTime.MinValue;
    private bool _running;

    /// <summary>The version waiting to be installed (for the parent menu), or null.</summary>
    public string? Waiting { get; private set; }

    public static bool IsNewer(string offered, string current)
        => Version.TryParse(Clean(offered), out var a) && Version.TryParse(Clean(current), out var b) && a > b;

    private static string Clean(string v)
    {
        var s = v.Trim().TrimStart('v', 'V');
        var cut = s.IndexOfAny(new[] { '-', '+', ' ' });
        return cut > 0 ? s[..cut] : s;
    }

    /// <summary>True when an offered update should be installed now.</summary>
    public bool Due(UpdateInfo? u, bool kidIdle, bool force = false)
    {
        if (u == null || string.IsNullOrEmpty(u.Url) || !IsNewer(u.Version, Paths.Version)) { Waiting = null; return false; }
        Waiting = u.Version;
        if (u.Version != _seenVersion)
        {
            _seenVersion = u.Version;
            _seenAt = DateTime.UtcNow;
            _wait = TimeSpan.FromMinutes(5 + _rnd.NextDouble() * 5);
            Log.Write($"Update {u.Version} is available; installing when the computer isn't in use (after {_wait.TotalMinutes:0} min)");
        }
        if (_running || DateTime.UtcNow < _retryAfter) return false;
        return force || (kidIdle && DateTime.UtcNow - _seenAt >= _wait);
    }

    public async Task Install(WardenApi api, UpdateInfo u, CancellationToken ct)
    {
        _running = true;
        try
        {
            var dir = Path.Combine(Paths.DataDir, "update");
            Directory.CreateDirectory(dir);
            foreach (var old in Directory.GetFiles(dir)) { try { File.Delete(old); } catch { } }
            var file = Path.Combine(dir, $"FamilyScreenWarden-Setup-{Clean(u.Version)}.exe");
            Log.Write($"Downloading update {u.Version}");
            await api.Download(u.Url, file, ct);
            var info = new FileInfo(file);
            if (u.Size > 0 && info.Length != u.Size) throw new InvalidOperationException($"size {info.Length} isn't {u.Size}");
            string hash;
            await using (var fs = File.OpenRead(file)) hash = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct));
            if (!string.Equals(hash, u.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("the file's SHA-256 doesn't match");
            Log.Write($"Installing update {u.Version}; the service restarts in a moment");
            // The installer stops this service, replaces the files and starts it again. It keeps running after we stop.
            Process.Start(new ProcessStartInfo(file, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /UPDATE=1") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = dir });
            _retryAfter = DateTime.UtcNow.AddMinutes(30);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.Write($"Update {u.Version} failed: {e.Message}. Trying again in an hour.");
            _retryAfter = DateTime.UtcNow.AddHours(1);
        }
        finally { _running = false; }
    }
}
