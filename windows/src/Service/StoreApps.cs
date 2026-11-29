using FamilyScreenWarden.Core;

namespace FamilyScreenWarden;

/// <summary>
/// Microsoft Store apps installed for a Windows account (Minecraft for Windows, the Minecraft Launcher, Roblox from the
/// Store…). Used by the service (to tell the server what's installed) and by the launcher (to find and start them: Store apps
/// have no shortcut file). Shared source file: compiled into both programs.
/// </summary>
internal static class StoreApps
{
    public sealed record Entry(string Name, string? Exe, string Aumid, string Folder, string? LogoPath);

    /// <param name="userSid">The account (needs the system or an administrator), or null for whoever runs this.</param>
    public static List<Entry> For(string? userSid)
    {
        var list = new List<Entry>();
        try
        {
            var pm = new Windows.Management.Deployment.PackageManager();
            var pkgs = string.IsNullOrEmpty(userSid) ? pm.FindPackagesForUser(string.Empty) : pm.FindPackagesForUser(userSid);
            foreach (var p in pkgs)
            {
                try
                {
                    if (p.IsFramework || p.IsResourcePackage || p.IsBundle) continue;
                    var fam = p.Id.FamilyName;
                    // Windows' own apps (Settings, Photos, Store…) aren't listed, except Microsoft's games.
                    if (p.SignatureKind == Windows.ApplicationModel.PackageSignatureKind.System) continue;
                    string folder;
                    try { folder = p.InstalledLocation.Path; } catch { continue; }
                    if (fam.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase) && !AppxManifest.IsMicrosoftGame(p.Id.FullName)) continue;
                    var manifest = Path.Combine(folder, "AppxManifest.xml");
                    if (!File.Exists(manifest)) continue;
                    string? pkgName = null;
                    try { pkgName = p.DisplayName; } catch { }
                    foreach (var a in AppxManifest.Parse(File.ReadAllText(manifest)))
                    {
                        var name = !string.IsNullOrWhiteSpace(pkgName) && !pkgName.StartsWith("ms-resource:") ? pkgName : a.DisplayName;
                        if (string.IsNullOrWhiteSpace(name)) continue;
                        var exe = string.IsNullOrEmpty(a.Executable) ? null : Path.GetFileName(a.Executable);
                        list.Add(new Entry(name.Trim(), exe, fam + "!" + a.Id, folder, LogoFile(folder, a.Logo)));
                    }
                }
                catch { /* one odd package never stops the list */ }
            }
        }
        catch (Exception e) { Console.Error.WriteLine("Store apps: " + e.Message); }
        return list;
    }

    /// <summary>The logo file: "Assets\Logo.png" is really "Assets\Logo.scale-200.png" (or similar) on disk.</summary>
    private static string? LogoFile(string folder, string? logo)
    {
        if (string.IsNullOrEmpty(logo)) return null;
        var full = Path.Combine(folder, logo);
        if (File.Exists(full)) return full;
        var dir = Path.GetDirectoryName(full)!;
        if (!Directory.Exists(dir)) return null;
        var stem = Path.GetFileNameWithoutExtension(full);
        return Directory.EnumerateFiles(dir, stem + "*" + Path.GetExtension(full))
            .OrderByDescending(f => f.Contains("scale-200") ? 3 : f.Contains("targetsize-256") ? 2 : f.Contains("scale-100") ? 1 : 0)
            .FirstOrDefault();
    }
}
