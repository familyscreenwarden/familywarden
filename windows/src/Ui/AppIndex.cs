using System.Drawing.Imaging;
using System.Security.Cryptography;
using System.Text;
using FamilyScreenWarden.Core;

namespace FamilyScreenWarden.Ui;

/// <summary>
/// Finds the allowed apps on this computer (from the Start menu shortcuts), so the launcher can open them and show
/// their real icons. Icons are saved as PNG files in the kid's local cache, with each icon's main color for its card.
/// Website tiles get the site's own icon the same way.
/// </summary>
internal sealed class AppIndex
{
    public static string CacheDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FamilyScreenWarden", "cache");
    private sealed record Shortcut(string Lnk, string Name, string? Target);
    public sealed record Tile(string? Launch, string? Icon, string? Color, bool Found);

    private List<Shortcut> _shortcuts = new();
    private List<StoreApps.Entry> _store = new();
    private List<(string Name, string Exe, string Launch)> _epic = new();
    private List<(string Name, string? Exe, string Launch)> _installed = new();

    /// <summary>Installed programs (Windows' list), with the app's own program found in its folder.</summary>
    private static List<(string Name, string? Exe, string Launch)> InstalledPrograms()
    {
        var list = new List<(string, string?, string)>();
        foreach (var (hive, view) in new[] { (Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64), (Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry32), (Microsoft.Win32.RegistryHive.CurrentUser, Microsoft.Win32.RegistryView.Default) })
        {
            try
            {
                using var b = Microsoft.Win32.RegistryKey.OpenBaseKey(hive, view);
                using var root = b.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                if (root == null) continue;
                foreach (var n in root.GetSubKeyNames())
                {
                    try
                    {
                        using var k = root.OpenSubKey(n);
                        if (k?.GetValue("DisplayName") is not string name || string.IsNullOrWhiteSpace(name)) continue;
                        var icon = (k.GetValue("DisplayIcon") as string)?.Split(',')[0].Trim('"', ' ');
                        var exe = ExeFinder.Best(name, icon, k.GetValue("InstallLocation") as string);
                        if (exe != null && !File.Exists(exe)) exe = null;
                        // Steam games: opened through Steam (sign-in, updates, cloud saves), e.g. "Steam App 1248130".
                        if (n.StartsWith("Steam App ", StringComparison.OrdinalIgnoreCase) && int.TryParse(n[10..], out var appId)) list.Add((name.Trim(), exe, "steam://rungameid/" + appId));
                        else if (exe != null) list.Add((name.Trim(), exe, exe));
                    }
                    catch { }
                }
            }
            catch { }
        }
        return list;
    }

    private (string Name, string? Exe, string Launch)? FindInstalled(AppRule a)
    {
        var exes = LaunchExes(a);
        var name = Squash(a.Name);
        var key = Squash(a.Key);
        foreach (var p in _installed) if (Squash(p.Name) == name || Squash(p.Name) == key) return p;
        foreach (var p in _installed) if (p.Exe != null && exes.Contains(AppKeys.ExeName(p.Exe))) return p;
        return null;
    }

    /// <summary>Epic Games titles: started through the Epic launcher's own "launch" link (so sign-in and updates work).</summary>
    private static List<(string Name, string Exe, string Launch)> EpicGames()
    {
        var list = new List<(string, string, string)>();
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests");
            if (!Directory.Exists(dir)) return list;
            foreach (var f in Directory.EnumerateFiles(dir, "*.item"))
            {
                try
                {
                    using var d = System.Text.Json.JsonDocument.Parse(File.ReadAllText(f));
                    var r = d.RootElement;
                    string S(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() ?? "" : "";
                    var name = S("DisplayName");
                    var exe = Path.Combine(S("InstallLocation"), S("LaunchExecutable"));
                    if (name.Length == 0 || S("AppName").Length == 0) continue;
                    var id = $"{S("CatalogNamespace")}:{S("CatalogItemId")}:{S("AppName")}";
                    list.Add((name, exe, "com.epicgames.launcher://apps/" + Uri.EscapeDataString(id) + "?action=launch&silent=true"));
                }
                catch { }
            }
        }
        catch { }
        return list;
    }
    private DateTime _scanned = DateTime.MinValue;
    private readonly Dictionary<string, Tile> _tiles = new();
    private readonly Dictionary<string, Tile> _sites = new();
    private readonly HashSet<string> _siteBusy = new();
    private readonly object _gate = new();
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    // ---------------------------------------------------------------- apps
    private void ScanShortcuts()
    {
        var list = new List<Shortcut>();
        var dirs = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        };
        dynamic? shell = null;
        try { shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!); } catch { }
        foreach (var d in dirs.Where(Directory.Exists))
        {
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(d, "*.*", SearchOption.AllDirectories).Where(f => f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".url", StringComparison.OrdinalIgnoreCase)).ToList(); }
            catch { continue; }
            foreach (var f in files)
            {
                var name = Path.GetFileNameWithoutExtension(f);
                if (name.Contains("uninstall", StringComparison.OrdinalIgnoreCase) || name.Contains("readme", StringComparison.OrdinalIgnoreCase)) continue;
                string? target = null;
                try { if (shell != null && f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) target = (string?)shell.CreateShortcut(f).TargetPath; } catch { }
                list.Add(new Shortcut(f, name, string.IsNullOrWhiteSpace(target) ? null : target));
            }
        }
        _shortcuts = list;
        // Microsoft Store apps have no shortcut file: they're started by their app id.
        try { _store = StoreApps.For(null); } catch { _store = new(); }
        _epic = EpicGames();
        _installed = InstalledPrograms();
        _scanned = DateTime.UtcNow;
    }

    private static string Squash(string s)
    {
        var n = s.ToLowerInvariant();
        if (n.EndsWith(".exe")) n = n[..^4];
        return new string(n.Where(char.IsLetterOrDigit).ToArray());
    }

    /// <summary>The app's own program names, without uninstallers and helpers (a parent may have picked "uninstall.exe").</summary>
    private static HashSet<string> LaunchExes(AppRule a) => a.Exes.Where(e => !AppKeys.IsNotLauncher(e)).Select(AppKeys.ExeName).ToHashSet();

    private Shortcut? Find(AppRule a)
    {
        var exes = LaunchExes(a);
        var name = Squash(a.Name);
        var key = Squash(a.Key);
        // Never a shortcut to an uninstaller, setup or helper program.
        var usable = _shortcuts.Where(s => s.Target == null || !AppKeys.IsNotLauncher(s.Target)).ToList();
        // A shortcut named like the app first ("Steam", "Minecraft Launcher"), then one that opens the app's program.
        return usable.FirstOrDefault(s => Squash(s.Name) == name || Squash(s.Name) == key)
            ?? usable.FirstOrDefault(s => s.Target != null && exes.Contains(AppKeys.ExeName(s.Target)))
            ?? usable.FirstOrDefault(s => s.Target != null && (Squash(Path.GetFileName(s.Target)) == name || Squash(Path.GetFileName(s.Target)) == key))
            ?? (name.Length >= 5 ? usable.FirstOrDefault(s => Squash(s.Name).StartsWith(name)) : null);
    }

    private (string Name, string Exe, string Launch)? FindEpic(AppRule a)
    {
        var exes = LaunchExes(a);
        var name = Squash(a.Name);
        foreach (var e in _epic)
            if (Squash(e.Name) == name || Squash(e.Name) == Squash(a.Key) || exes.Contains(AppKeys.ExeName(e.Exe))) return e;
        return null;
    }

    private StoreApps.Entry? FindStore(AppRule a)
    {
        var exes = LaunchExes(a);
        var name = Squash(a.Name);
        var key = Squash(a.Key);
        return _store.FirstOrDefault(s => s.Exe != null && exes.Contains(AppKeys.ExeName(s.Exe)))
            ?? _store.FirstOrDefault(s => Squash(s.Name) == name || Squash(s.Name) == key)
            ?? (name.Length >= 5 ? _store.FirstOrDefault(s => Squash(s.Name).StartsWith(name) || name.StartsWith(Squash(s.Name))) : null);
    }

    /// <summary>Where each allowed app is and what its tile looks like. Cheap after the first call (cached).</summary>
    public Dictionary<string, Tile> Tiles(IEnumerable<AppRule> apps)
    {
        lock (_gate)
        {
            if ((DateTime.UtcNow - _scanned).TotalMinutes > 5) { ScanShortcuts(); _tiles.Clear(); }
            var result = new Dictionary<string, Tile>();
            foreach (var a in apps)
            {
                if (_tiles.TryGetValue(a.Key, out var t)) { result[a.Key] = t; continue; }
                string? launch = null, iconSource = null;
                if (Find(a) is { } s) { launch = s.Lnk; iconSource = s.Target != null && File.Exists(s.Target) ? s.Target : s.Lnk; }
                string? logo = null;
                if (launch == null && FindStore(a) is { } st) { launch = "aumid:" + st.Aumid; logo = st.LogoPath; }
                if (launch == null && FindEpic(a) is { } ep) { launch = ep.Launch; iconSource = File.Exists(ep.Exe) ? ep.Exe : null; }
                if (launch == null && FindInstalled(a) is { } ex) { launch = ex.Launch; iconSource = ex.Exe; }
                var (icon, color) = iconSource != null ? SaveIcon("icons", a.Key, () => Win32.IconOf(iconSource))
                    : logo != null ? SaveIcon("icons", a.Key, () => { try { using var f = new Bitmap(logo); return new Bitmap(f); } catch { return null; } })
                    : (null, null);
                t = new Tile(launch, icon, color, launch != null);
                _tiles[a.Key] = t;
                result[a.Key] = t;
            }
            return result;
        }
    }

    public string? LaunchPath(string key) { lock (_gate) return _tiles.TryGetValue(key, out var t) ? t.Launch : null; }

    /// <summary>Icon for a running program (the bar's open-app buttons).</summary>
    public string? ExeIcon(string exePath)
    {
        lock (_gate)
        {
            var key = "exe-" + Hash(exePath.ToLowerInvariant());
            if (_tiles.TryGetValue(key, out var t)) return t.Icon;
            var (icon, color) = SaveIcon("icons", key, () => Win32.IconOf(exePath, 32));
            _tiles[key] = new Tile(null, icon, color, true);
            return icon;
        }
    }

    // ---------------------------------------------------------------- websites
    /// <summary>Website tiles: the site's own icon, fetched in the background the first time.</summary>
    public Dictionary<string, Tile> Sites(IEnumerable<SiteRule> sites)
    {
        var result = new Dictionary<string, Tile>();
        lock (_gate)
        {
            foreach (var s in sites)
            {
                var host = SiteMatcher.Normalize(s.Host);
                if (_sites.TryGetValue(host, out var t)) { result[s.Host] = t; continue; }
                var file = Path.Combine(CacheDir, "sites", Safe(host) + ".png");
                if (File.Exists(file)) { using var b = new Bitmap(file); t = new Tile(null, Url("sites", Safe(host)), Hex(MainColor(b)), true); _sites[host] = t; result[s.Host] = t; continue; }
                if (_siteBusy.Add(host)) _ = Task.Run(() => FetchSiteIcon(host));
            }
        }
        return result;
    }

    private async Task FetchSiteIcon(string host)
    {
        Bitmap? best = null;
        foreach (var path in new[] { "/apple-touch-icon.png", "/favicon.ico" })
        {
            foreach (var h in new[] { host, "www." + host })
            {
                try
                {
                    var bytes = await Http.GetByteArrayAsync($"https://{h}{path}");
                    using var ms = new MemoryStream(bytes);
                    Bitmap bmp;
                    if (path.EndsWith(".ico")) { using var ico = new Icon(ms, 128, 128); bmp = ico.ToBitmap(); }
                    else bmp = new Bitmap(ms);
                    if (best == null || bmp.Width > best.Width) { best?.Dispose(); best = bmp; } else bmp.Dispose();
                    break;
                }
                catch { }
            }
            if (best != null && best.Width >= 64) break;
        }
        lock (_gate)
        {
            if (best == null) { _sites[host] = new Tile(null, null, null, true); return; }
            var (icon, color) = SaveIcon("sites", Safe(host), () => best);
            _sites[host] = new Tile(null, icon, color, true);
        }
    }

    // ---------------------------------------------------------------- helpers
    private static string Url(string folder, string name) => $"https://cache.screenwarden/{folder}/{name}.png";

    private (string? Icon, string? Color) SaveIcon(string folder, string name, Func<Bitmap?> make)
    {
        try
        {
            var file = Path.Combine(CacheDir, folder, Safe(name) + ".png");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            Bitmap? bmp = null;
            if (File.Exists(file) && (DateTime.UtcNow - File.GetLastWriteTimeUtc(file)).TotalDays < 7) bmp = new Bitmap(new MemoryStream(File.ReadAllBytes(file)));
            else
            {
                bmp = make();
                if (bmp == null) return (null, null);
                bmp.Save(file, ImageFormat.Png);
            }
            using (bmp) return (Url(folder, Safe(name)), Hex(MainColor(bmp)));
        }
        catch { return (null, null); }
    }

    /// <summary>The icon's main color: the most common saturated color (ignores white, black and see-through pixels).</summary>
    public static Color MainColor(Bitmap b)
    {
        var buckets = new Dictionary<int, (int N, long R, long G, long B)>();
        var step = Math.Max(1, b.Width / 48);
        for (var y = 0; y < b.Height; y += step)
            for (var x = 0; x < b.Width; x += step)
            {
                var c = b.GetPixel(x, y);
                if (c.A < 160) continue;
                var max = Math.Max(c.R, Math.Max(c.G, c.B)); var min = Math.Min(c.R, Math.Min(c.G, c.B));
                if (max < 40 || max - min < 40) continue; // too dark or gray
                var k = (c.R / 32) << 6 | (c.G / 32) << 3 | (c.B / 32);
                var v = buckets.GetValueOrDefault(k);
                buckets[k] = (v.N + 1, v.R + c.R, v.G + c.G, v.B + c.B);
            }
        if (buckets.Count == 0) return Color.FromArgb(71, 85, 105);
        var top = buckets.Values.OrderByDescending(v => v.N).First();
        return Color.FromArgb((int)(top.R / top.N), (int)(top.G / top.N), (int)(top.B / top.N));
    }

    private static string Hex(Color c) => $"#{c.R:x2}{c.G:x2}{c.B:x2}";
    private static string Safe(string s) => new(s.Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '.' ? ch : '_').ToArray());
    private static string Hash(string s) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(s)))[..12].ToLowerInvariant();
}
