using System.Security.Principal;
using Microsoft.Win32;

namespace FamilyScreenWarden.Service;

/// <summary>
/// The launcher replaces the Windows desktop for the kid's account: Windows starts our screen program instead of
/// Explorer when the kid signs in (a per-user "Shell" setting), so there is no taskbar, Start menu or desktop.
/// (Task Manager and the other lock-downs are Lockdown.cs.) Grown-ups' accounts are never touched.
///
/// The setting lives in the kid's own registry, which Windows only loads while the kid is signed in. So it is written
/// the first time the service sees the kid signed in (and Explorer is swapped for the launcher right then); from the
/// next sign-in Windows starts the launcher directly.
/// </summary>
internal static class Kiosk
{
    private const string WinlogonKey = @"Software\Microsoft\Windows NT\CurrentVersion\Winlogon";

    public static string ShellCommand => "\"" + Paths.UiExe + "\" --shell";

    public static string? SidOf(string windowsUser)
    {
        try { return ((SecurityIdentifier)new NTAccount(windowsUser).Translate(typeof(SecurityIdentifier))).Value; }
        catch { return null; }
    }

    /// <summary>The kid's registry is loaded (they're signed in, or Windows still has it open).</summary>
    public static bool HiveLoaded(string sid)
    {
        using var k = Registry.Users.OpenSubKey(sid);
        return k != null;
    }

    /// <summary>Is the launcher set as the kid's shell? Null when it can't be told (not signed in).</summary>
    public static bool? IsOn(string sid)
    {
        if (!HiveLoaded(sid)) return null;
        using var k = Registry.Users.OpenSubKey(sid + "\\" + WinlogonKey);
        return string.Equals(k?.GetValue("Shell") as string, ShellCommand, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Turns the launcher on or off for the kid's account. False when the kid's registry isn't loaded.</summary>
    public static bool Set(string sid, bool on)
    {
        if (!HiveLoaded(sid)) return false;
        try
        {
            using (var k = Registry.Users.CreateSubKey(sid + "\\" + WinlogonKey))
            {
                if (on) k.SetValue("Shell", ShellCommand, RegistryValueKind.String);
                else k.DeleteValue("Shell", false);
            }
            return true;
        }
        catch (Exception e) { Log.Write("Launcher setting: " + e.Message); return false; }
    }

    /// <summary>
    /// Removes the launcher from every account that has it (uninstall, or turned off while the kid is signed out).
    /// Accounts that aren't signed in have their registry file loaded for a moment (reg.exe load/unload), so nobody is
    /// left with a shell setting that points at a program that's gone.
    /// </summary>
    public static void RemoveEverywhere()
    {
        foreach (var sid in Registry.Users.GetSubKeyNames()) ClearIfOurs(sid);
        try
        {
            using var list = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
            foreach (var sid in list?.GetSubKeyNames() ?? Array.Empty<string>())
            {
                if (!sid.StartsWith("S-1-5-21-") || HiveLoaded(sid)) continue;
                using var pk = list!.OpenSubKey(sid);
                var dir = Environment.ExpandEnvironmentVariables(pk?.GetValue("ProfileImagePath") as string ?? "");
                var dat = Path.Combine(dir, "NTUSER.DAT");
                if (!File.Exists(dat)) continue;
                const string temp = "ScreenWardenTemp";
                if (Reg($"load HKU\\{temp} \"{dat}\"") != 0) continue;
                try { ClearIfOurs(temp); }
                finally { GC.Collect(); GC.WaitForPendingFinalizers(); Reg($"unload HKU\\{temp}"); }
            }
        }
        catch (Exception e) { Log.Write("Removing the launcher setting: " + e.Message); }
    }

    /// <summary>Takes the launcher and the lock-downs off one account (it isn't a kid's account any more).</summary>
    public static void ClearAccount(string windowsUser)
    {
        var sid = SidOf(windowsUser);
        if (sid == null) return;
        if (HiveLoaded(sid)) { ClearIfOurs(sid); return; }
        try
        {
            using var list = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\" + sid);
            var dir = Environment.ExpandEnvironmentVariables(list?.GetValue("ProfileImagePath") as string ?? "");
            var dat = Path.Combine(dir, "NTUSER.DAT");
            if (dir.Length == 0 || !File.Exists(dat)) return;
            const string temp = "ScreenWardenTemp";
            if (Reg($"load HKU\\{temp} \"{dat}\"") != 0) return;
            try { ClearIfOurs(temp); }
            finally { GC.Collect(); GC.WaitForPendingFinalizers(); Reg($"unload HKU\\{temp}"); }
        }
        catch (Exception e) { Log.Write("Removing the launcher setting: " + e.Message); }
    }

    private static void ClearIfOurs(string root)
    {
        try
        {
            string? shell;
            using (var k = Registry.Users.OpenSubKey(root + "\\" + WinlogonKey)) shell = k?.GetValue("Shell") as string;
            if (shell != null && shell.Contains("ScreenWardenUi", StringComparison.OrdinalIgnoreCase)) Set(root, false);
            Lockdown.Clear(root);
        }
        catch { }
    }

    private static int Reg(string args)
    {
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "reg.exe"), args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
            p.WaitForExit(15000);
            return p.ExitCode;
        }
        catch { return -1; }
    }
}
