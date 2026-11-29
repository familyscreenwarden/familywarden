using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using FamilyScreenWarden.Core;

namespace FamilyScreenWarden.Service;

internal sealed record KidSession(int Id, bool Active);

internal static class Sessions
{
    /// <summary>The Windows session of the kid's account (the one signed in at the screen, or disconnected), if any.</summary>
    public static KidSession? Find(string windowsUser) => Find(windowsUser, out _);

    /// <summary>Also says who is signed in, for the log when the kid's account isn't found.</summary>
    public static KidSession? Find(string windowsUser, out List<string> signedIn)
    {
        signedIn = new List<string>();
        if (!Native.WTSEnumerateSessions(IntPtr.Zero, 0, 1, out var list, out var count)) return null;
        try
        {
            var size = Marshal.SizeOf<Native.WTS_SESSION_INFO>();
            KidSession? best = null;
            for (var i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<Native.WTS_SESSION_INFO>(IntPtr.Add(list, i * size));
                if (info.SessionId == 0) continue;
                var user = UserOf(info.SessionId);
                if (!string.IsNullOrEmpty(user)) signedIn.Add(user);
                if (!string.Equals(user, windowsUser, StringComparison.OrdinalIgnoreCase)) continue;
                var s = new KidSession(info.SessionId, info.State == Native.WTSActive);
                if (best == null || s.Active) best = s;
            }
            return best;
        }
        finally { Native.WTSFreeMemory(list); }
    }

    /// <summary>Who is signed in to a session (user name only, no domain).</summary>
    internal static string? UserOf(int sessionId)
    {
        if (!Native.WTSQuerySessionInformation(IntPtr.Zero, sessionId, Native.WTSUserName, out var buf, out _)) return null;
        try { return Marshal.PtrToStringUni(buf); }
        finally { Native.WTSFreeMemory(buf); }
    }

    public static void Disconnect(int sessionId) => Native.WTSDisconnectSession(IntPtr.Zero, sessionId, false);

    /// <summary>A normal Windows shutdown (programs get the usual chance to close).</summary>
    public static void Shutdown()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), "/s /t 0 /c \"Turned off from Family Screen Warden\" /d p:0:0") { UseShellExecute = false, CreateNoWindow = true });
        }
        catch (Exception e) { Log.Write("Shutdown failed: " + e.Message); }
    }

    /// <summary>Starts the lock screen / tray program inside the kid's session.</summary>
    public static bool LaunchUi(int sessionId, string args = "")
    {
        if (!File.Exists(Paths.UiExe)) { Log.Write("The screen program is missing: " + Paths.UiExe); return false; }
        if (!Native.WTSQueryUserToken(sessionId, out var token)) { Log.Write("WTSQueryUserToken failed " + Marshal.GetLastWin32Error()); return false; }
        IntPtr env = IntPtr.Zero;
        try
        {
            Native.CreateEnvironmentBlock(out env, token, false);
            var si = new Native.STARTUPINFO { lpDesktop = "winsta0\\default" };
            si.cb = Marshal.SizeOf(si);
            var ok = Native.CreateProcessAsUser(token, null, ("\"" + Paths.UiExe + "\" " + args).Trim(), IntPtr.Zero, IntPtr.Zero, false, Native.CREATE_UNICODE_ENVIRONMENT, env, Paths.InstallDir, ref si, out var pi);
            if (!ok) { Log.Write("CreateProcessAsUser failed " + Marshal.GetLastWin32Error()); return false; }
            Log.Write($"Started the screen program in session {sessionId}");
            Native.CloseHandle(pi.hProcess);
            Native.CloseHandle(pi.hThread);
            return true;
        }
        finally
        {
            if (env != IntPtr.Zero) Native.DestroyEnvironmentBlock(env);
            Native.CloseHandle(token);
        }
    }

    /// <summary>
    /// Starts a program inside a Windows session as the signed-in user (the same way <see cref="LaunchUi"/> starts the
    /// screen program: the user's token on winsta0\default, so the program sees the interactive desktop). Returns the
    /// new process id, or 0 if it couldn't be started. Used to run the remote-desktop helper in the kid's session so it
    /// can capture the screen and inject input (windows/REMOTE.md).
    /// </summary>
    public static int LaunchInSession(int sessionId, string exe, string args)
    {
        if (!File.Exists(exe)) { Log.Write("The program is missing: " + exe); return 0; }
        if (!Native.WTSQueryUserToken(sessionId, out var token)) { Log.Write("WTSQueryUserToken failed " + Marshal.GetLastWin32Error()); return 0; }
        IntPtr env = IntPtr.Zero;
        try
        {
            Native.CreateEnvironmentBlock(out env, token, false);
            var si = new Native.STARTUPINFO { lpDesktop = "winsta0\\default" };
            si.cb = Marshal.SizeOf(si);
            var cmd = ("\"" + exe + "\" " + args).Trim();
            var ok = Native.CreateProcessAsUser(token, null, cmd, IntPtr.Zero, IntPtr.Zero, false, Native.CREATE_UNICODE_ENVIRONMENT, env, Paths.InstallDir, ref si, out var pi);
            if (!ok) { Log.Write("CreateProcessAsUser failed " + Marshal.GetLastWin32Error()); return 0; }
            Native.CloseHandle(pi.hProcess);
            Native.CloseHandle(pi.hThread);
            return pi.dwProcessId;
        }
        finally
        {
            if (env != IntPtr.Zero) Native.DestroyEnvironmentBlock(env);
            Native.CloseHandle(token);
        }
    }

    public static string? ImagePath(int pid)
    {
        var h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            var size = sb.Capacity;
            return Native.QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally { Native.CloseHandle(h); }
    }

    public static List<ProcInfo> ProcessesIn(int sessionId)
    {
        var list = new List<ProcInfo>();
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.SessionId != sessionId) continue;
                var path = ImagePath(p.Id);
                if (path == null) continue;
                list.Add(new ProcInfo(p.Id, AppKeys.ExeName(path), path));
            }
            catch { /* it ended while we looked */ }
            finally { p.Dispose(); }
        }
        return list;
    }

    public static bool Kill(int pid)
    {
        try { using var p = Process.GetProcessById(pid); p.Kill(true); return true; }
        catch { return false; }
    }

    /// <summary>The Windows session that owns the other end of a local connection to our proxy, or -1.</summary>
    public static int SessionOfLocalClient(int clientPort, int proxyPort)
    {
        const int AF_INET = 2, TCP_TABLE_OWNER_PID_ALL = 5;
        var size = 0;
        Native.GetExtendedTcpTable(IntPtr.Zero, ref size, true, AF_INET, TCP_TABLE_OWNER_PID_ALL, 0);
        var buf = Marshal.AllocHGlobal(size);
        try
        {
            if (Native.GetExtendedTcpTable(buf, ref size, true, AF_INET, TCP_TABLE_OWNER_PID_ALL, 0) != 0) return -1;
            var n = Marshal.ReadInt32(buf);
            for (var i = 0; i < n; i++)
            {
                var row = IntPtr.Add(buf, 4 + i * 24);
                var lport = Port(Marshal.ReadInt32(row, 8));
                var rport = Port(Marshal.ReadInt32(row, 16));
                var pid = Marshal.ReadInt32(row, 20);
                if (lport == clientPort && rport == proxyPort)
                    return Native.ProcessIdToSessionId((uint)pid, out var sid) ? (int)sid : -1;
            }
            return -1;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    private static int Port(int raw) => ((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF);
}
