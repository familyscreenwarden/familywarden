using System.Diagnostics;
using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;
using FamilyScreenWarden.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;

namespace FamilyScreenWarden.Ui;

/// <summary>
/// The setup wizard (the installer's last step, or ScreenWardenUi.exe --setup to change things later).
/// The page is wizard/index.html. Runs as the grown-up who installed the app (an administrator). Everything that changes
/// Windows is done by ScreenWarden.exe (setup --wizard, account-create, account-standard), which gets passwords
/// on its standard input, never on the command line.
/// </summary>
internal sealed class SetupWizard : Form
{
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Theme.Bg };
    private readonly string[] _args;
    private bool _installing;
    /// <summary>The address the wizard starts with when the installer's file name doesn't carry one.</summary>
    internal const string DefaultServer = "https://app.familyscreenwarden.com";

    public SetupWizard(string[] args)
    {
        _args = args;
        Text = "Family Screen Warden setup";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1000, 680);
        MinimumSize = new Size(760, 560);
        BackColor = Theme.Bg;
        if (Theme.AppIcon() is { } icon) Icon = icon;
        Controls.Add(_web);
        FormClosing += (_, e) =>
        {
            if (_installing && MessageBox.Show(this, "Setup is still running. Close anyway?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) e.Cancel = true;
        };
        _ = Init();
    }

    public static bool IsAdmin()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private async Task Init()
    {
        try
        {
            var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FamilyScreenWarden", "SetupWebView2");
            var env = await CoreWebView2Environment.CreateAsync(null, data);
            await _web.EnsureCoreWebView2Async(env);
            var core = _web.CoreWebView2;
            core.SetVirtualHostNameToFolderMapping("setup.screenwarden", Path.Combine(AppContext.BaseDirectory, "wizard"), CoreWebView2HostResourceAccessKind.Deny);
            var st = core.Settings;
            st.AreDevToolsEnabled = false;
            st.AreDefaultContextMenusEnabled = false;
            st.IsStatusBarEnabled = false;
            st.IsPasswordAutosaveEnabled = false;
            st.IsGeneralAutofillEnabled = false;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith("https://setup.screenwarden/", StringComparison.OrdinalIgnoreCase)) e.Cancel = true; };
            core.WebMessageReceived += (_, e) => { try { _ = Handle(e.WebMessageAsJson); } catch { } };
            core.Navigate("https://setup.screenwarden/index.html");
        }
        catch (Exception e)
        {
            Controls.Clear();
            Controls.Add(new Label { Dock = DockStyle.Fill, ForeColor = Theme.Ink, BackColor = Theme.Bg, Font = Theme.Face(13), TextAlign = ContentAlignment.MiddleCenter, Text = "Setup needs the Microsoft Edge WebView2 Runtime.\nInstall it from microsoft.com/edge/webview2 and run the setup again.\n\n" + e.Message });
        }
    }

    private void Post(object message)
    {
        if (IsDisposed) return;
        var json = Json.To(message);
        BeginInvoke(() => { try { _web.CoreWebView2?.PostWebMessageAsJson(json); } catch { } });
    }

    private async Task Handle(string json)
    {
        using var d = JsonDocument.Parse(json);
        var m = d.RootElement;
        string S(string n) => m.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        switch (S("cmd"))
        {
            case "init":
            {
                var (server, code) = FromArgs(_args);
                var info = await Run("wizard-info");
                JsonElement? cur = null;
                try { cur = JsonDocument.Parse(info.Output).RootElement.Clone(); } catch { }
                string? C(string n) => cur is { } c && c.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                Post(new
                {
                    type = "init",
                    me = UserFullName(),
                    machine = $"{Environment.MachineName} · {WindowsName()}",
                    version = Application.ProductVersion.Split('+')[0],
                    server = server ?? C("server") ?? DefaultServer,
                    code,
                    pcName = C("pcName"),
                    configured = cur is { } c0 && c0.TryGetProperty("configured", out var cf) && cf.ValueKind == JsonValueKind.True,
                    current = cur is { } c1 && c1.TryGetProperty("current", out var cl) && cl.ValueKind == JsonValueKind.Array ? cl : (JsonElement?)null,
                    accounts = await Accounts(),
                });
                break;
            }
            case "check":
            {
                try
                {
                    var server = S("server").Trim().TrimEnd('/');
                    if (!server.StartsWith("http", StringComparison.OrdinalIgnoreCase)) server = "https://" + server;
                    var r = await new WardenApi(server).SetupCheck(S("code"));
                    Post(new { type = "check", ok = true, data = r });
                }
                catch (WardenApiException e) { Post(new { type = "check", ok = false, error = e.Reached ? e.Message : "Can't reach Family Screen Warden at that address. Check it, and the internet connection." }); }
                catch (UriFormatException) { Post(new { type = "check", ok = false, error = "That address doesn't look right." }); }
                break;
            }
            case "accounts":
                Post(new { type = "accounts", accounts = await Accounts() });
                break;
            case "create":
            {
                var user = S("user");
                var r = await Run("account-create", Json.To(new { user, fullName = S("fullName"), password = S("password") }));
                Post(new { type = "created", ok = r.Ok, user, error = r.Message, accounts = await Accounts() });
                break;
            }
            case "standard":
            {
                var r = await Run($"account-standard --user \"{S("user").Replace("\"", "")}\"");
                Post(new { type = "standard", ok = r.Ok, error = r.Message, accounts = await Accounts() });
                break;
            }
            case "install":
            {
                if (_installing) break;
                _installing = true;
                try
                {
                    var plan = m.GetProperty("plan").GetRawText();
                    var r = await Run("setup --wizard", plan, line =>
                    {
                        var s = Regex.Match(line, @"^STEP:(\d+):(.*)$");
                        if (s.Success) Post(new { type = "step", n = int.Parse(s.Groups[1].Value), text = s.Groups[2].Value });
                    }, 180_000);
                    Post(new { type = "done", ok = r.Ok, message = r.Message });
                }
                finally { _installing = false; }
                break;
            }
            case "restart":
                try { Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), "/r /t 0") { UseShellExecute = false, CreateNoWindow = true }); } catch { }
                Close();
                break;
            case "close":
                Close();
                break;
        }
    }

    private async Task<JsonElement> Accounts()
    {
        var r = await Run("accounts --json");
        try { return JsonDocument.Parse(r.Output.Trim().Length > 0 ? r.Output : "[]").RootElement.Clone(); }
        catch { return JsonDocument.Parse("[]").RootElement.Clone(); }
    }

    private static string ServiceExe => Path.Combine(AppContext.BaseDirectory, "ScreenWarden.exe");

    private sealed record RunResult(bool Ok, string Message, string Output);

    /// <summary>Runs ScreenWarden.exe with some input; the last RESULT: line says how it went.</summary>
    private static Task<RunResult> Run(string args, string? input = null, Action<string>? onLine = null, int timeoutMs = 60_000) => Task.Run(() =>
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(ServiceExe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardInput = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                StandardInputEncoding = new System.Text.UTF8Encoding(false),
            })!;
            p.StandardInput.Write(input ?? "");
            p.StandardInput.Close();
            var all = new System.Text.StringBuilder();
            string? line;
            while ((line = p.StandardOutput.ReadLine()) != null)
            {
                all.AppendLine(line);
                onLine?.Invoke(line.Trim());
            }
            p.WaitForExit(timeoutMs);
            var res = all.ToString().Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("RESULT:"));
            if (res == null) return new RunResult(p.ExitCode == 0, p.ExitCode == 0 ? "" : "Setup didn't finish.", all.ToString());
            return new RunResult(res.StartsWith("RESULT:OK"), res.Split(':', 3).ElementAtOrDefault(2) ?? "", all.ToString());
        }
        catch (Exception e) { return new RunResult(false, e.Message, ""); }
    });

    /// <summary>The server address and code from "--server X --code Y", or from the installer's own name when it came from a setup link:
    /// "FamilyScreenWarden-Setup [app.familyscreenwarden.com ABCD2345].exe" (a browser may add " (1)").</summary>
    internal static (string? Server, string? Code) FromArgs(string[] args)
    {
        string? Opt(string n) { var i = Array.FindIndex(args, a => a.Equals("--" + n, StringComparison.OrdinalIgnoreCase)); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        var server = Opt("server");
        var code = Opt("code");
        var file = Opt("from");
        if (file != null)
        {
            var m = Regex.Match(Path.GetFileName(file), @"\[\s*([A-Za-z0-9.\-:]+)\s+([A-Za-z0-9\-]{4,12})\s*\]");
            if (m.Success) { server ??= "https://" + m.Groups[1].Value; code ??= m.Groups[2].Value; }
        }
        if (code != null && code.Length == 8 && !code.Contains('-')) code = code[..4] + "-" + code[4..];
        return (server, code?.ToUpperInvariant());
    }

    private static string UserFullName()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("net", $"user \"{Environment.UserName}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
            var text = p.StandardOutput.ReadToEnd();
            p.WaitForExit(5000);
            var line = text.Split('\n').FirstOrDefault(l => l.StartsWith("Full Name", StringComparison.OrdinalIgnoreCase));
            var name = line?.Substring(9).Trim();
            if (!string.IsNullOrEmpty(name)) return name;
        }
        catch { }
        return Environment.UserName;
    }

    private static string WindowsName()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            var name = k?.GetValue("ProductName") as string ?? "Windows";
            // Windows 11 still says "Windows 10" here; the build number tells them apart.
            if (int.TryParse(k?.GetValue("CurrentBuildNumber") as string, out var build) && build >= 22000) name = name.Replace("Windows 10", "Windows 11");
            var ver = k?.GetValue("DisplayVersion") as string;
            return ver != null ? $"{name} {ver}" : name;
        }
        catch { return "Windows"; }
    }
}
