using System.Diagnostics;
using System.Security.Principal;
using System.Text.Json;
using FamilyScreenWarden.Core;

namespace FamilyScreenWarden.Service;

/// <summary>
/// Install, pair and remove. A grown-up runs these as an administrator: the setup wizard (ScreenWardenUi.exe
/// --setup) calls the commands below and reads their output; "setup" on its own still works in a console for one kid.
///
///   setup --wizard            the wizard's plan as JSON on standard input (passwords never go on the command line);
///                             prints STEP:n:text lines, then RESULT:OK:names or RESULT:ERR:message
///   accounts [--json]         the Windows accounts on this PC
///   account-create            {user, fullName, password} as JSON on standard input
///   account-standard --user X make a kid's account a Standard user
///   wizard-info               what's set up now (to run the wizard again), as JSON
/// </summary>
internal static class Setup
{
    private static bool IsAdmin()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static string Ask(string question, string? def = null)
    {
        Console.Write(def == null ? $"{question}: " : $"{question} [{def}]: ");
        var s = (Console.ReadLine() ?? "").Trim();
        return s.Length == 0 && def != null ? def : s;
    }

    private static int Sc(string args)
    {
        var p = Process.Start(new ProcessStartInfo("sc.exe", args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return p.ExitCode;
    }

    /// <summary>"--server X --code Y" style options.</summary>
    private static string? Opt(string[] args, string name)
    {
        for (var i = 0; i < args.Length - 1; i++) if (string.Equals(args[i], "--" + name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
        return null;
    }

    private static bool Flag(string[] args, string name) => args.Any(a => string.Equals(a, "--" + name, StringComparison.OrdinalIgnoreCase));

    private static string ServerAddress(string server)
    {
        server = server.Trim().TrimEnd('/');
        return server.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? server : "https://" + server;
    }

    /// <summary>JSON from the wizard on standard input, as UTF-8 (names and passwords can have any letters).</summary>
    private static string ReadInput()
    {
        try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch { }
        using var r = new StreamReader(Console.OpenStandardInput(), new System.Text.UTF8Encoding(false));
        return r.ReadToEnd();
    }

    private static void Result(bool ok, string text) => Console.WriteLine((ok ? "RESULT:OK:" : "RESULT:ERR:") + text.Replace('\n', ' '));

    // ---------------------------------------------------------------- accounts (for the wizard)
    public static int Accounts(string[] args)
    {
        try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch { }
        if (!Flag(args, "json")) { Console.WriteLine(string.Join("\n", LocalUsers.List().Select(a => a.User))); return 0; }
        Console.WriteLine(Json.To(LocalUsers.List()));
        return 0;
    }

    private sealed class NewAccount { public string User { get; set; } = ""; public string FullName { get; set; } = ""; public string Password { get; set; } = ""; }

    public static int CreateAccount()
    {
        if (!IsAdmin()) { Result(false, "Run the setup as an administrator."); return 1; }
        try
        {
            var a = Json.From<NewAccount>(ReadInput()) ?? new NewAccount();
            if (!System.Text.RegularExpressions.Regex.IsMatch(a.User, "^[A-Za-z0-9][A-Za-z0-9._-]{0,19}$")) { Result(false, "Use letters and numbers for the sign-in name (up to 20)."); return 1; }
            LocalUsers.Create(a.User, a.FullName, a.Password);
            Log.Write($"Setup made a Windows account: {a.User}");
            Result(true, a.User);
            return 0;
        }
        catch (Exception e) { Result(false, e.Message); return 1; }
    }

    public static int MakeStandard(string[] args)
    {
        try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch { }
        if (!IsAdmin()) { Result(false, "Run the setup as an administrator."); return 1; }
        var user = Opt(args, "user") ?? "";
        try
        {
            LocalUsers.MakeStandard(user);
            Log.Write($"Setup made {user} a Standard user");
            Result(true, user);
            return 0;
        }
        catch (Exception e) { Result(false, e.Message); return 1; }
    }

    /// <summary>What's set up now (the wizard starts from it when it's run again).</summary>
    public static int WizardInfo()
    {
        try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch { }
        var cfg = Config.Load();
        Console.WriteLine(Json.To(new
        {
            configured = cfg != null && cfg.Kids.Count > 0,
            server = cfg?.ServerUrl,
            pcName = cfg?.PcName,
            current = cfg?.Kids.Select(k => new { windowsUser = k.WindowsUser, memberId = k.MemberId }).ToList(),
            autoSignIn = LocalUsers.AutoSignInUser(),
        }));
        return 0;
    }

    // ---------------------------------------------------------------- the wizard's plan
    private sealed class Plan
    {
        public string Server { get; set; } = "";
        public string Code { get; set; } = "";
        public string PcName { get; set; } = "";
        public List<JsonElement> Kids { get; set; } = new();
        public JsonElement? Safety { get; set; }
        public AutoSignIn? AutoSignIn { get; set; }
        /// <summary>"Only watch for the first day": nothing is closed or locked until a grown-up turns the rules on.</summary>
        public bool WatchOnly { get; set; }
    }

    private sealed class AutoSignIn { public string User { get; set; } = ""; public string Password { get; set; } = ""; }

    private static int _step = -1;
    private static void Step(string text) { _step++; Console.WriteLine($"STEP:{_step}:{text}"); Console.Out.Flush(); }

    public static int Wizard()
    {
        if (!IsAdmin()) { Result(false, "Run the setup as an administrator."); return 1; }
        try
        {
            var plan = Json.From<Plan>(ReadInput()) ?? throw new InvalidOperationException("The setup plan was empty.");
            if (plan.Kids.Count == 0) throw new InvalidOperationException("Pick at least one kid.");
            var server = ServerAddress(plan.Server);
            var machineId = LocalUsers.MachineId();
            var old = Config.Load();

            Step("Pairing with Family Screen Warden");
            var client = new WardenApi(server);
            var paired = client.SetupPair(new
            {
                code = plan.Code,
                machineId,
                pcName = plan.PcName,
                version = Paths.Version,
                kids = plan.Kids,
                safety = plan.Safety,
                // Sent only when it's on (left out otherwise, which the server reads as "not only watching").
                observeOnly = plan.WatchOnly ? true : (bool?)null,
            }).GetAwaiter().GetResult();

            Step("Saving the settings");
            Sc($"stop {Paths.ServiceName}");
            Thread.Sleep(1500);
            var cfg = new Config
            {
                ServerUrl = server,
                MachineId = machineId,
                PcName = plan.PcName,
                ProxyPort = old?.ProxyPort ?? 18740,
                Kids = paired.Kids.Select(k => new KidLink
                {
                    WindowsUser = k.WindowsUser,
                    ComputerId = k.ComputerId,
                    MemberId = k.MemberId,
                    Name = k.Name,
                    ObserveOnly = plan.WatchOnly,
                    TokenProtected = Config.Protect(k.Token),
                    SecretProtected = Config.Protect(k.Secret),
                }).ToList(),
            };
            // A fresh start for each kid's counters (the server has the day's time).
            foreach (var k in cfg.Kids) if (File.Exists(k.StateFile)) File.Delete(k.StateFile);
            cfg.Save();
            // Accounts that aren't a kid's any more: no launcher, no lock-downs.
            foreach (var gone in old?.Kids.Where(o => !cfg.Kids.Any(k => string.Equals(k.WindowsUser, o.WindowsUser, StringComparison.OrdinalIgnoreCase))) ?? Enumerable.Empty<KidLink>())
            {
                Kiosk.ClearAccount(gone.WindowsUser);
                Log.Write($"{gone.WindowsUser} isn't a kid's account on this PC any more");
            }

            Step("Installing the Screen Warden service");
            InstallService();

            Step("Setting up the website filter and SafeSearch");
            Browsers.Apply(cfg.ProxyPort);

            if (plan.AutoSignIn is { User.Length: > 0 } auto)
            {
                Step($"Turning on automatic sign-in for {auto.User}");
                LocalUsers.SetAutoSignIn(auto.User, auto.Password);
            }
            else
            {
                Step("Keeping the Windows sign-in screen");
                // Signing in automatically to an account that was a kid's is turned off (a grown-up's own setting is left alone).
                var cur = LocalUsers.AutoSignInUser();
                if (cur != null && (old?.Kids.Any(k => string.Equals(k.WindowsUser, cur, StringComparison.OrdinalIgnoreCase)) == true || cfg.Kids.Any(k => string.Equals(k.WindowsUser, cur, StringComparison.OrdinalIgnoreCase))))
                    LocalUsers.ClearAutoSignIn();
            }

            Step("Starting");
            Sc($"start {Paths.ServiceName}");
            Log.Write($"Set up by the wizard: {string.Join(", ", cfg.Kids.Select(k => $"{k.WindowsUser} = {k.Name}"))}");
            Result(true, string.Join(", ", cfg.Kids.Select(k => k.Name)));
            return 0;
        }
        catch (WardenApiException e) { Result(false, e.Reached ? e.Message : "Can't reach Family Screen Warden. Check the address and the internet connection."); return 1; }
        catch (Exception e) { Log.Write("Setup failed: " + e); Result(false, e.Message); return 1; }
    }

    /// <summary>The Windows service (starts with Windows, as the system, restarts itself if it stops).</summary>
    private static void InstallService()
    {
        var exe = Path.Combine(Paths.InstallDir, "ScreenWarden.exe");
        Sc($"delete {Paths.ServiceName}");
        Thread.Sleep(500);
        var create = Sc($"create {Paths.ServiceName} binPath= \"\\\"{exe}\\\" run\" start= auto obj= LocalSystem DisplayName= \"Family Screen Warden\"");
        if (create != 0) throw new InvalidOperationException("Couldn't create the service (sc create returned " + create + ").");
        Sc($"description {Paths.ServiceName} \"Keeps the screen time rules from your Family Screen Warden account.\"");
        Sc($"failure {Paths.ServiceName} reset= 86400 actions= restart/3000/restart/3000/restart/3000");
    }

    // ---------------------------------------------------------------- one kid, in a console (no wizard)
    public static int Run(string[] args)
    {
        var quiet = Flag(args, "quiet");
        Console.WriteLine("Family Screen Warden: setup (one kid)\nFor several kids, use the setup wizard: ScreenWardenUi.exe --setup\n");
        if (!IsAdmin()) { Console.WriteLine("Please run this as an administrator (right-click, Run as administrator)."); if (!quiet) Pause(); return 1; }
        try
        {
            var server = ServerAddress(Opt(args, "server") ?? Ask("Family Screen Warden address", "https://app.familyscreenwarden.com"));
            var code = Opt(args, "code") ?? Ask("Pairing code from the parent console");
            var user = Opt(args, "user");
            if (user == null)
            {
                Console.WriteLine("\nWindows accounts on this computer: " + string.Join(", ", LocalUsers.List().Select(a => a.User)));
                user = Ask("The kid's Windows user name (the limit applies only to this account)");
            }
            if (user.Length == 0) { Console.WriteLine("A user name is needed."); if (!quiet) Pause(); return 1; }
            var observe = Opt(args, "user") != null ? Flag(args, "observe") : Ask("Only watch for now and don't close anything? (y/n)", "n").StartsWith("y", StringComparison.OrdinalIgnoreCase);

            Console.WriteLine("\nPairing…");
            var pair = new WardenApi(server).Pair(code, Paths.Version).GetAwaiter().GetResult();

            Console.WriteLine("Installing…");
            Sc($"stop {Paths.ServiceName}");
            Thread.Sleep(1500);
            if (!Flag(args, "installed")) CopyProgram();
            var cfg = new Config
            {
                ServerUrl = server,
                MachineId = LocalUsers.MachineId(),
                PcName = pair.Name,
                Kids =
                {
                    new KidLink
                    {
                        WindowsUser = user,
                        ComputerId = pair.ComputerId,
                        MemberId = pair.Member?.Id ?? "",
                        Name = pair.Member?.Name ?? "",
                        ObserveOnly = observe,
                        TokenProtected = Config.Protect(pair.Token),
                        SecretProtected = Config.Protect(pair.Secret),
                    },
                },
            };
            cfg.Save();
            if (File.Exists(cfg.Kids[0].StateFile)) File.Delete(cfg.Kids[0].StateFile);
            InstallService();
            Browsers.Apply(cfg.ProxyPort);
            Sc($"start {Paths.ServiceName}");

            Console.WriteLine($"\nDone. {pair.Member?.Name ?? "The kid"}'s account ({user}) is now limited by Family Screen Warden.");
            Console.WriteLine("Tips: make sure that account is a standard user (not an administrator), and keep your own password private.");
            if (observe) Console.WriteLine("It is only watching: nothing is closed. See C:\\ProgramData\\FamilyScreenWarden\\log.txt for what it would close.");
            Console.WriteLine("Restart Chrome, Edge and Firefox so they pick up the website filter.");
            Result(true, pair.Member?.Name ?? "");
            if (!quiet) Pause();
            return 0;
        }
        catch (WardenApiException e) { Console.WriteLine("\n" + e.Message); Result(false, e.Message); if (!quiet) Pause(); return 1; }
        catch (Exception e) { Console.WriteLine("\nSomething went wrong: " + e.Message); Result(false, e.Message); Log.Write("Setup failed: " + e); if (!quiet) Pause(); return 1; }
    }

    private static void Pause()
    {
        if (!Console.IsInputRedirected) { Console.WriteLine("\nPress Enter to close."); Console.ReadLine(); }
    }

    private static void CopyProgram()
    {
        var from = AppContext.BaseDirectory.TrimEnd('\\');
        var to = Paths.InstallDir;
        Directory.CreateDirectory(to);
        if (string.Equals(Path.GetFullPath(from), Path.GetFullPath(to), StringComparison.OrdinalIgnoreCase)) return;
        foreach (var dir in Directory.GetDirectories(from, "*", SearchOption.AllDirectories)) Directory.CreateDirectory(dir.Replace(from, to));
        foreach (var f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            var dest = f.Replace(from, to);
            try { File.Copy(f, dest, true); }
            catch (IOException e) { Log.Write("Copy " + f + ": " + e.Message); throw; }
        }
    }

    public static int Uninstall(bool quiet = false)
    {
        if (!IsAdmin()) { Console.WriteLine("Please run this as an administrator."); if (!quiet) Pause(); return 1; }
        var cfg = Config.Load();
        Sc($"stop {Paths.ServiceName}");
        Thread.Sleep(1500);
        Sc($"delete {Paths.ServiceName}");
        Browsers.Remove();
        Kiosk.RemoveEverywhere();
        // Automatic sign-in into a kid's account goes too (the PC shows the normal sign-in screen again).
        var auto = LocalUsers.AutoSignInUser();
        if (auto != null && cfg?.Kids.Any(k => string.Equals(k.WindowsUser, auto, StringComparison.OrdinalIgnoreCase)) == true)
        {
            try { LocalUsers.ClearAutoSignIn(); } catch (Exception e) { Log.Write("Automatic sign-in: " + e.Message); }
        }
        foreach (var p in Process.GetProcessesByName("ScreenWardenUi")) { try { p.Kill(); } catch { } }
        Console.WriteLine("Removed the service, the launcher, the lock-downs and the browser settings.");
        if (!quiet) Console.WriteLine($"You can delete the folders {Paths.InstallDir} and {Paths.DataDir}. Remove this computer in the parent console too.");
        if (!quiet) Pause();
        return 0;
    }

    public static int Status()
    {
        var cfg = Config.Load();
        if (cfg == null) { Console.WriteLine("Not set up."); return 0; }
        Console.WriteLine($"Server: {cfg.ServerUrl}\nPC: {cfg.PcName}");
        foreach (var k in cfg.Kids)
        {
            Console.WriteLine($"\n{k.Name} ({k.WindowsUser}){(k.ObserveOnly ? " · only watching" : "")}");
            if (!File.Exists(k.StateFile)) continue;
            var st = StateStore.Load(k.StateFile);
            var s = new Engine(st).Status(DateTimeOffset.Now);
            Console.WriteLine($"  State: {s.State}  Day: {st.Day}  Left: {s.GeneralSecondsLeft / 60} min  Offline: {s.Offline}");
        }
        Console.WriteLine("\nLog: " + Paths.LogFile);
        return 0;
    }
}
