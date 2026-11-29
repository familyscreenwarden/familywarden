using FamilyScreenWarden.Core;
using Microsoft.Win32;

namespace FamilyScreenWarden.Service;

/// <summary>What is installed on this computer, so the server can suggest what to allow or block.</summary>
internal static class Installed
{
    public static List<InstalledApp> Scan(string? windowsUser)
    {
        var found = new Dictionary<string, InstalledApp>(StringComparer.OrdinalIgnoreCase);
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var root = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                if (root == null) continue;
                foreach (var name in root.GetSubKeyNames())
                {
                    using var k = root.OpenSubKey(name);
                    var display = k?.GetValue("DisplayName") as string;
                    if (string.IsNullOrWhiteSpace(display)) continue;
                    if (k!.GetValue("SystemComponent") is int sc && sc == 1) continue;
                    if (k.GetValue("ParentKeyName") != null) continue;
                    var icon = (k.GetValue("DisplayIcon") as string)?.Split(',')[0].Trim('"', ' ');
                    // The icon is often the uninstaller (Steam) or a helper: find the app's own program instead.
                    var best = ExeFinder.Best(display, icon, k.GetValue("InstallLocation") as string);
                    var exe = best != null ? AppKeys.ExeName(best) : null;
                    found[display.Trim()] = new InstalledApp { Name = display.Trim(), Exe = exe, Publisher = k.GetValue("Publisher") as string };
                }
            }
            catch (Exception e) { Log.Write("Registry scan: " + e.Message); }
        }
        // Programs that show in the Start menu (including ones installed just for the kid).
        var menus = new List<string> { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows\Start Menu\Programs") };
        if (!string.IsNullOrEmpty(windowsUser)) menus.Add($@"C:\Users\{windowsUser}\AppData\Roaming\Microsoft\Windows\Start Menu\Programs");
        foreach (var m in menus)
        {
            try
            {
                if (!Directory.Exists(m)) continue;
                foreach (var f in Directory.EnumerateFiles(m, "*.lnk", SearchOption.AllDirectories))
                {
                    var n = Path.GetFileNameWithoutExtension(f);
                    if (n.Contains("uninstall", StringComparison.OrdinalIgnoreCase) || n.Contains("readme", StringComparison.OrdinalIgnoreCase)) continue;
                    found.TryAdd(n, new InstalledApp { Name = n });
                }
            }
            catch (Exception e) { Log.Write("Start menu scan: " + e.Message); }
        }
        // Epic Games: its games have no "installed programs" entry; the launcher keeps a manifest per game.
        try
        {
            var epic = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests");
            if (Directory.Exists(epic))
                foreach (var f in Directory.EnumerateFiles(epic, "*.item"))
                {
                    try
                    {
                        using var d = System.Text.Json.JsonDocument.Parse(File.ReadAllText(f));
                        var r = d.RootElement;
                        var name = r.TryGetProperty("DisplayName", out var n) ? n.GetString() : null;
                        var exe = r.TryGetProperty("LaunchExecutable", out var x) ? x.GetString() : null;
                        if (string.IsNullOrWhiteSpace(name)) continue;
                        found.TryAdd(name.Trim(), new InstalledApp { Name = name.Trim(), Exe = string.IsNullOrEmpty(exe) ? null : AppKeys.ExeName(exe), Publisher = "Epic Games" });
                    }
                    catch { }
                }
        }
        catch (Exception e) { Log.Write("Epic scan: " + e.Message); }
        // The Epic Games Launcher itself (its installer entry is sometimes hidden).
        foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) })
        {
            if (string.IsNullOrEmpty(root)) continue;
            if (new[] { "Win64", "Win32" }.Any(b => File.Exists(Path.Combine(root, @"Epic Games\Launcher\Portal\Binaries", b, "EpicGamesLauncher.exe"))))
            {
                found.TryAdd("Epic Games Launcher", new InstalledApp { Name = "Epic Games Launcher", Exe = "epicgameslauncher.exe", Publisher = "Epic Games" });
                break;
            }
        }
        // Microsoft Store apps installed for the kid (Minecraft for Windows, the Minecraft Launcher…): no shortcut, no
        // "installed programs" entry, so they're read from the kid's Store packages.
        var sid = string.IsNullOrEmpty(windowsUser) ? null : Kiosk.SidOf(windowsUser);
        if (sid != null)
            foreach (var e in StoreApps.For(sid))
                found.TryAdd(e.Name, new InstalledApp { Name = e.Name, Exe = e.Exe, Publisher = "Microsoft Store" });
        return found.Values.Take(900).ToList();
    }
}
