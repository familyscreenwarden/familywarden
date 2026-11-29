using System.Diagnostics;
using System.Text.Json;
using FamilyScreenWarden.Core;

namespace FamilyScreenWarden.Ui;

/// <summary>
/// Runs the launcher in the kid's session: the full-screen launcher, the bar on top, and everything they ask for
/// (open an app or website, switch windows, volume, sleep, shut down, a grown-up's PIN). Rules are the service's job;
/// this only shows them and passes taps along.
/// </summary>
internal sealed class LauncherHost : IDisposable
{
    private readonly LauncherForm _main = new(false);
    private readonly LauncherForm _bar = new(true);
    private readonly AppIndex _index = new();
    private readonly SynchronizationContext _ui;
    private StatusDto? _status;
    private LauncherView? _view;
    private object? _sys;
    private DateTime _sysAt = DateTime.MinValue;
    private bool _desktop;
    private Win32.RECT? _oldWorkArea;
    public bool Visible => !_desktop;

    public LauncherHost()
    {
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        _main.Message += m => _ = Handle(m, _main);
        _bar.Message += m => _ = Handle(m, _bar);
        _main.Show();
        _bar.Show();
        SetWorkArea(true);
    }

    public void Dispose()
    {
        SetWorkArea(false);
        _main.Close();
        _bar.Close();
    }

    /// <summary>Called every second by the tray with the latest status (and the launcher data every few seconds).</summary>
    public void Update(StatusDto status, LauncherView? view)
    {
        _status = status;
        if (view != null) _view = view;
        if (_view == null) return;
        // A grown-up opened the Windows desktop: hide the launcher until that time is over.
        var desktop = _view.DesktopUntil != null;
        if (desktop != _desktop)
        {
            _desktop = desktop;
            if (desktop) { _main.Hide(); _bar.Hide(); SetWorkArea(false); }
            else { SetWorkArea(true); _main.Show(); _bar.Show(); }
        }
        if (_desktop) return;
        // Locked: the launcher covers everything (the service has closed the apps anyway).
        var locked = status.State == "locked";
        if (_main.TopMost != locked) { _main.TopMost = locked; if (locked) _main.Activate(); }
        if (!_bar.TopMost) _bar.TopMost = true;
        if ((DateTime.UtcNow - _sysAt).TotalSeconds > 20) { _sysAt = DateTime.UtcNow; _ = Task.Run(() => { var s = Sys(); _ui.Post(_ => _sys = s, null); }); }
        var state = new
        {
            type = "state",
            status,
            launcher = _view,
            tiles = _index.Tiles(_view.Apps),
            siteIcons = _index.Sites(_view.Sites),
            windows = Windows(),
            sys = _sys,
        };
        var json = Json.To(state);
        _main.Post(json);
        _bar.Post(json);
    }

    // ---------------------------------------------------------------- what the page asks for
    private async Task Handle(string json, LauncherForm from)
    {
        using var d = JsonDocument.Parse(json);
        var m = d.RootElement;
        string S(string n) => m.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        var cmd = S("cmd");
        switch (cmd)
        {
            case "hello":
                if (_status != null) Update(_status, null);
                break;
            case "front":
                _main.Activate();
                break;
            case "home":
                _main.Activate();
                _main.BringToFront();
                break;
            case "dialog":
                _main.Activate();
                _main.Post(Json.To(new { type = "dialog", name = S("name") }));
                break;
            case "launch":
            {
                var path = _index.LaunchPath(S("key"));
                if (path == null) { Toast("Can't find that app on this computer. Ask a grown-up."); Note($"Launcher: no program found for {S("key")}"); break; }
                Note($"Launcher: opening {S("key")} ({path})");
                Start(path);
                break;
            }
            case "site":
            {
                var host = S("host");
                if (_view?.Sites.Any(x => x.Host == host) == true) Start("https://" + host);
                break;
            }
            case "switch":
                if (long.TryParse(S("id"), out var h))
                {
                    var hwnd = new IntPtr(h);
                    if (Win32.IsIconic(hwnd)) Win32.ShowWindow(hwnd, Win32.SW_RESTORE);
                    Win32.SetForegroundWindow(hwnd);
                }
                break;
            case "volume":
            {
                int? level = m.TryGetProperty("level", out var l) && l.ValueKind == JsonValueKind.Number ? l.GetInt32() : null;
                bool? mute = m.TryGetProperty("mute", out var mu) && mu.ValueKind is JsonValueKind.True or JsonValueKind.False ? mu.GetBoolean() : null;
                Volume.Set(level, mute);
                _sysAt = DateTime.MinValue;
                break;
            }
            case "power":
                if (S("what") == "sleep") Application.SetSuspendState(PowerState.Suspend, false, false);
                else if (S("what") == "shutdown") Start(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), "/s /t 0", shell: false);
                break;
            case "act":
            {
                var act = m.TryGetProperty("act", out var a) ? Json.From<LauncherAction>(a.GetRawText()) : null;
                var r = await PipeClient.Ask(new PipeRequest { Cmd = "act", Act = act }, 20000);
                // A colour change, a ticked chore and a chat message show on the page by themselves.
                if (act?.Action is "look" or "chore" or "chat" && r?.Ok == true) break;
                Toast(r == null ? "Can't reach the Screen Warden service." : r.Message is { Length: > 0 } text ? text : r.Ok ? "Done." : "That didn't work.");
                break;
            }
            case "parent":
            {
                var act = m.TryGetProperty("act", out var a) ? Json.From<LauncherAction>(a.GetRawText()) : null;
                if (act != null && act.Action != "look") act.Action = "parent";
                var r = await PipeClient.Ask(new PipeRequest { Cmd = "act", Act = act, Code = S("code") }, 20000);
                Toast(r?.Message is { Length: > 0 } msg ? msg : r?.Ok == true ? "Done." : "That didn't work.");
                break;
            }
            case "pin":
            {
                var r = await PipeClient.Ask(new PipeRequest { Cmd = "pin", Code = S("code") }, 20000);
                from.Post(Json.To(new { type = "pin", ok = r?.Ok == true, message = r?.Message }));
                break;
            }
            case "desktop":
            {
                var mins = m.TryGetProperty("minutes", out var mm) && mm.ValueKind == JsonValueKind.Number ? mm.GetInt32() : 0;
                var r = await PipeClient.Ask(new PipeRequest { Cmd = "desktop", Code = S("code"), Minutes = mins }, 20000);
                if (r?.Ok == true)
                {
                    if (r.Launcher != null) Update(_status ?? new StatusDto(), r.Launcher);
                    Start("explorer.exe", shell: false);
                }
                else Toast(r?.Message ?? "That didn't work.");
                break;
            }
            case "code":
            {
                var code = S("code");
                var r = await PipeClient.Ask(new PipeRequest { Cmd = "redeem", Code = code }, 25000);
                if (r?.Ok != true && code.Length == 8) r = await PipeClient.Ask(new PipeRequest { Cmd = "unlock", Code = code }, 25000);
                from.Post(Json.To(new { type = "code", ok = r?.Ok == true, message = r?.Message ?? "Can't reach the Screen Warden service." }));
                break;
            }
        }
    }

    /// <summary>A line in the service's log (C:\ProgramData\FamilyScreenWarden\log.txt), for finding problems.</summary>
    private static void Note(string text) => _ = PipeClient.Ask(new PipeRequest { Cmd = "note", Text = text.Length > 300 ? text[..300] : text }, 2000);

    private void Toast(string text) => _main.Post(Json.To(new { type = "toast", text }));

    private void Start(string file, string args = "", bool shell = true)
    {
        // A Microsoft Store app: started by its app id (Windows' own activation, no Explorer needed).
        if (file.StartsWith("aumid:", StringComparison.Ordinal))
        {
            try { new ApplicationActivationManager().ActivateApplication(file[6..], null, 0, out _); }
            catch (Exception e) { Toast("That didn't open: " + e.Message); Note($"Launcher: {file} didn't open: {e.Message}"); }
            return;
        }
        try { Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = shell }); }
        catch (Exception e) { Toast("That didn't open: " + e.Message); Note($"Launcher: {file} didn't open: {e.Message}"); }
    }

    // ---------------------------------------------------------------- windows, sound, internet
    private List<object> Windows()
    {
        var list = new List<object>();
        var me = Environment.ProcessId;
        var session = Process.GetCurrentProcess().SessionId;
        var fg = Win32.GetForegroundWindow();
        Win32.EnumWindows((h, _) =>
        {
            if (!Win32.IsWindowVisible(h) || Win32.GetWindow(h, Win32.GW_OWNER) != IntPtr.Zero || Win32.Cloaked(h)) return true;
            if ((Win32.GetWindowLong(h, Win32.GWL_EXSTYLE) & Win32.WS_EX_TOOLWINDOW) != 0) return true;
            var title = Win32.Title(h);
            if (title.Length == 0) return true;
            Win32.GetWindowThreadProcessId(h, out var pid);
            if (pid == me) return true;
            string? icon = null;
            try
            {
                using var p = Process.GetProcessById((int)pid);
                if (p.SessionId != session) return true;
                var path = p.MainModule?.FileName;
                if (path != null) icon = _index.ExeIcon(path);
            }
            catch { }
            list.Add(new { id = h.ToInt64().ToString(), title = title.Length > 40 ? title[..40] + "…" : title, icon, active = h == fg });
            return list.Count < 12;
        }, IntPtr.Zero);
        return list;
    }

    private static object Sys()
    {
        var v = Volume.Get();
        object wifi = new { connected = System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable() };
        try
        {
            using var p = Process.Start(new ProcessStartInfo("netsh", "wlan show interfaces") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
            var text = p.StandardOutput.ReadToEnd();
            p.WaitForExit(3000);
            string? Field(string name) => text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith(name + " ", StringComparison.OrdinalIgnoreCase) || l.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase))?.Split(':', 2).ElementAtOrDefault(1)?.Trim();
            var ssid = Field("SSID");
            var signal = Field("Signal")?.TrimEnd('%');
            if (ssid != null) wifi = new { connected = true, ssid, signal = int.TryParse(signal, out var sg) ? sg : (int?)null };
        }
        catch { }
        return new { volume = v == null ? null : new { level = v.Value.Level, muted = v.Value.Muted }, wifi };
    }

    /// <summary>Keeps maximized windows above the bar (there's no Windows taskbar to do it).</summary>
    private void SetWorkArea(bool withBar)
    {
        try
        {
            var s = (Screen.PrimaryScreen ?? Screen.AllScreens[0]).Bounds;
            if (withBar)
            {
                var cur = new Win32.RECT();
                Win32.SystemParametersInfo(Win32.SPI_GETWORKAREA, 0, ref cur, 0);
                _oldWorkArea ??= cur;
                var r = new Win32.RECT { Left = s.Left, Top = s.Top, Right = s.Right, Bottom = s.Bottom - LauncherForm.BarHeight };
                Win32.SystemParametersInfo(Win32.SPI_SETWORKAREA, 0, ref r, Win32.SPIF_SENDCHANGE);
            }
            else if (_oldWorkArea is { } old)
            {
                Win32.SystemParametersInfo(Win32.SPI_SETWORKAREA, 0, ref old, Win32.SPIF_SENDCHANGE);
                _oldWorkArea = null;
            }
        }
        catch { }
    }
}

[System.Runtime.InteropServices.ComImport, System.Runtime.InteropServices.Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), System.Runtime.InteropServices.InterfaceType(System.Runtime.InteropServices.ComInterfaceType.InterfaceIsIUnknown)]
internal interface IApplicationActivationManager
{
    [System.Runtime.InteropServices.PreserveSig] int ActivateApplication([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPWStr)] string appUserModelId, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPWStr)] string? arguments, int options, out uint processId);
    [System.Runtime.InteropServices.PreserveSig] int ActivateForFile(string appUserModelId, IntPtr itemArray, string verb, out uint processId);
    [System.Runtime.InteropServices.PreserveSig] int ActivateForProtocol(string appUserModelId, IntPtr itemArray, out uint processId);
}

[System.Runtime.InteropServices.ComImport, System.Runtime.InteropServices.Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")]
internal class ApplicationActivationManagerClass { }

/// <summary>Starts a Microsoft Store app by its app id.</summary>
internal sealed class ApplicationActivationManager
{
    public void ActivateApplication(string aumid, string? args, int options, out uint pid)
    {
        var m = (IApplicationActivationManager)new ApplicationActivationManagerClass();
        var hr = m.ActivateApplication(aumid, args, options, out pid);
        if (hr < 0) System.Runtime.InteropServices.Marshal.ThrowExceptionForHR(hr);
    }
}
