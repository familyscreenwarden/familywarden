namespace FamilyScreenWarden.Core;

/// <summary>
/// The program that opens an installed app. Windows' "installed programs" list often points its icon at the
/// uninstaller (Steam: uninstall.exe) or a helper, so look in the app's folder for the program named like the app.
/// </summary>
public static class ExeFinder
{
    private static string Squash(string s)
    {
        var n = s.ToLowerInvariant();
        if (n.EndsWith(".exe")) n = n[..^4];
        return new string(n.Where(char.IsLetterOrDigit).ToArray());
    }

    private static string DirOf(string p) { var i = p.Replace('/', '\\').LastIndexOf('\\'); return i > 0 ? p[..i] : ""; }

    private static int Common(string a, string b) { var i = 0; while (i < a.Length && i < b.Length && a[i] == b[i]) i++; return i; }

    /// <param name="displayName">"Steam", "Minecraft Launcher".</param>
    /// <param name="iconPath">The DisplayIcon program (may be the uninstaller).</param>
    /// <param name="installLocation">The InstallLocation folder, if any.</param>
    /// <param name="files">For tests: the .exe files in a folder (default: the real folder).</param>
    public static string? Best(string displayName, string? iconPath, string? installLocation, Func<string, IEnumerable<string>>? files = null)
    {
        files ??= dir => { try { return Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*.exe").ToList() : Enumerable.Empty<string>(); } catch { return Enumerable.Empty<string>(); } };
        if (!string.IsNullOrEmpty(iconPath) && iconPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !AppKeys.IsNotLauncher(iconPath)) return iconPath;
        var name = Squash(displayName);
        var dirs = new List<string>();
        if (!string.IsNullOrWhiteSpace(installLocation)) dirs.Add(installLocation.Trim('"', ' ').TrimEnd('\\'));
        if (!string.IsNullOrEmpty(iconPath) && DirOf(iconPath) is { Length: > 0 } d && !dirs.Contains(d, StringComparer.OrdinalIgnoreCase)) dirs.Add(d);
        foreach (var dir in dirs)
        {
            var exes = files(dir).Where(f => !AppKeys.IsNotLauncher(f)).ToList();
            if (exes.Count == 0) continue;
            string S(string f) => Squash(AppKeys.ExeName(f));
            var hit = exes.FirstOrDefault(f => S(f) == name)
                ?? exes.Where(f => S(f).Length >= 3 && name.StartsWith(S(f))).OrderByDescending(f => S(f).Length).FirstOrDefault()
                ?? exes.Where(f => name.Length >= 4 && S(f).StartsWith(name)).OrderBy(f => S(f).Length).FirstOrDefault()
                ?? exes.Select(f => (f, n: Common(S(f), name))).Where(x => x.n >= 6).OrderByDescending(x => x.n).Select(x => x.f).FirstOrDefault()
                ?? (exes.Count == 1 ? exes[0] : null);
            if (hit != null) return hit;
        }
        return null;
    }
}
