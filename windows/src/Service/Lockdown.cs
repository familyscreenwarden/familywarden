using FamilyScreenWarden.Core;
using Microsoft.Win32;

namespace FamilyScreenWarden.Service;

/// <summary>
/// Lock-downs for a kid's Windows account, set by Family Screen Warden (Launcher › Lock down): Task Manager, Settings and Control
/// Panel, the Microsoft Store, Command Prompt and PowerShell. They're the standard Windows policies, written in the kid's
/// own registry (only while it's loaded, like the launcher setting), so grown-ups' accounts are never touched.
/// A marker value says the policies are ours, so uninstalling removes exactly these.
/// </summary>
internal static class Lockdown
{
    private const string SystemPolicy = @"Software\Microsoft\Windows\CurrentVersion\Policies\System";
    private const string ExplorerPolicy = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";
    private const string StorePolicy = @"Software\Policies\Microsoft\WindowsStore";
    private const string CmdPolicy = @"Software\Policies\Microsoft\Windows\System";
    private const string Marker = @"Software\FamilyScreenWarden";
    /// <summary>PowerShell is blocked by name (Explorer's "don't run these programs" list) and closed by the service too.</summary>
    public static readonly string[] Shells = { "powershell.exe", "powershell_ise.exe", "pwsh.exe" };

    /// <summary>The values to write: (key, name, on). Settings also blocks the Registry Editor.</summary>
    private static IEnumerable<(string Key, string Name, bool On)> Values(LockdownInfo l)
    {
        yield return (SystemPolicy, "DisableTaskMgr", l.TaskManager);
        yield return (ExplorerPolicy, "NoControlPanel", l.Settings);
        yield return (SystemPolicy, "DisableRegistryTools", l.Settings);
        yield return (StorePolicy, "RemoveWindowsStore", l.Store);
        yield return (CmdPolicy, "DisableCMD", l.CommandLine); // 2: no Command Prompt, but batch files still run (game launchers use them)
        yield return (ExplorerPolicy, "DisallowRun", l.CommandLine);
    }

    /// <summary>Writes the lock-downs for a kid (the registry must be loaded). False when it couldn't.</summary>
    public static bool Apply(string root, LockdownInfo l)
    {
        try
        {
            using var hive = Registry.Users.OpenSubKey(root);
            if (hive == null) return false;
            foreach (var (key, name, on) in Values(l))
            {
                using var k = Registry.Users.CreateSubKey(root + "\\" + key);
                if (on) k.SetValue(name, name == "DisableCMD" ? 2 : 1, RegistryValueKind.DWord);
                else k.DeleteValue(name, false);
            }
            using (var list = Registry.Users.CreateSubKey(root + "\\" + ExplorerPolicy + "\\DisallowRun"))
            {
                for (var i = 0; i < Shells.Length; i++)
                {
                    if (l.CommandLine) list.SetValue("ScreenWarden" + (i + 1), Shells[i], RegistryValueKind.String);
                    else list.DeleteValue("ScreenWarden" + (i + 1), false);
                }
            }
            using (var m = Registry.Users.CreateSubKey(root + "\\" + Marker)) m.SetValue("Lockdown", Json.To(l), RegistryValueKind.String);
            return true;
        }
        catch (Exception e) { Log.Write("Lock-down settings: " + e.Message); return false; }
    }

    /// <summary>What was written last time (null = never, or not loaded).</summary>
    public static string? Current(string root)
    {
        try
        {
            using var m = Registry.Users.OpenSubKey(root + "\\" + Marker);
            return m?.GetValue("Lockdown") as string;
        }
        catch { return null; }
    }

    /// <summary>Takes our lock-downs off an account (uninstall, or it isn't a kid's account any more).</summary>
    public static void Clear(string root)
    {
        if (Current(root) == null) return;
        Apply(root, new LockdownInfo { TaskManager = false, Settings = false, Store = false, CommandLine = false });
        try { Registry.Users.DeleteSubKeyTree(root + "\\" + Marker, false); } catch { }
    }
}
