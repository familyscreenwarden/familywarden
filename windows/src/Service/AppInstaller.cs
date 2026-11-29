using System.Diagnostics;

namespace FamilyScreenWarden.Service;

/// <summary>
/// Installs apps a parent picked in the parent console (the install catalog), one at a time, with
/// Windows' own package manager (winget) for the whole PC, silently. Only ids from the server's short trusted list arrive here.
/// </summary>
internal sealed class AppInstaller
{
    public sealed record Result(string Id, string Status, string? Message);
    private readonly object _gate = new();
    private readonly Queue<(string Id, string Name, string Winget, Action<Result> Report)> _queue = new();
    private readonly HashSet<string> _known = new();
    private bool _running;

    /// <summary>Queues an install (each request once). Results go to report (installing, then done or failed).</summary>
    public void Add(string id, string name, string wingetId, Action<Result> report)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(wingetId, @"^[A-Za-z0-9][A-Za-z0-9.\-_]{2,100}$")) { report(new Result(id, "failed", "Not a package id")); return; }
        lock (_gate)
        {
            if (!_known.Add(id)) return;
            _queue.Enqueue((id, name, wingetId, report));
            if (_running) return;
            _running = true;
        }
        _ = Task.Run(Loop);
    }

    private async Task Loop()
    {
        while (true)
        {
            (string Id, string Name, string Winget, Action<Result> Report) job;
            lock (_gate)
            {
                if (_queue.Count == 0) { _running = false; return; }
                job = _queue.Dequeue();
            }
            job.Report(new Result(job.Id, "installing", null));
            Log.Write($"Installing {job.Name} ({job.Winget}), asked in Family Screen Warden");
            var r = await Task.Run(() => Install(job.Winget));
            Log.Write(r.Ok ? $"{job.Name} installed" : $"{job.Name} didn't install: {r.Message}");
            job.Report(new Result(job.Id, r.Ok ? "done" : "failed", r.Ok ? null : r.Message));
        }
    }

    /// <summary>winget.exe lives in the App Installer package (not on the system's PATH).</summary>
    private static string? Winget()
    {
        try
        {
            var apps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
            var dir = Directory.GetDirectories(apps, "Microsoft.DesktopAppInstaller_*_x64__8wekyb3d8bbwe")
                .OrderByDescending(d => Version.TryParse(Path.GetFileName(d).Split('_')[1], out var v) ? v : new Version(0, 0)).FirstOrDefault();
            var exe = dir == null ? null : Path.Combine(dir, "winget.exe");
            if (exe != null && File.Exists(exe)) return exe;
        }
        catch { }
        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\winget.exe");
        return File.Exists(local) ? local : null;
    }

    private static (bool Ok, string Message) Install(string id)
    {
        var winget = Winget();
        if (winget == null) return (false, "Windows' App Installer (winget) isn't on this PC. Get “App Installer” from the Microsoft Store.");
        var common = $"install --id {id} --exact --source winget --silent --accept-package-agreements --accept-source-agreements --disable-interactivity";
        bool Ok(int c, string o) => c == 0 || c == unchecked((int)0x8A15002B) /* nothing newer: already there */ || c == unchecked((int)0x8A150061) /* already installed */
            || o.Contains("Successfully installed", StringComparison.OrdinalIgnoreCase);
        var (code, output) = Run(winget, common + " --scope machine");
        // Some apps only install one way: try again without asking for the whole PC.
        if (!Ok(code, output)) (code, output) = Run(winget, common);
        if (Ok(code, output)) return (true, "");
        var last = output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 3 && !l.StartsWith("-") && !l.All(c => c is '█' or '▒' or ' ')) ?? "";
        return (false, $"winget said 0x{code:X8}{(last.Length > 0 ? ": " + last : "")}");
    }

    private static (int Code, string Output) Run(string exe, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Path.GetDirectoryName(exe)! })!;
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(30 * 60_000)) { try { p.Kill(true); } catch { } return (-1, "It took longer than 30 minutes."); }
            return (p.ExitCode, outTask.Result + errTask.Result);
        }
        catch (Exception e) { return (-1, e.Message); }
    }
}
