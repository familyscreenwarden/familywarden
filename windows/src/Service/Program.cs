using FamilyScreenWarden.Service;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

static void RunTool(string exe, string args)
{
    using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true });
    p?.WaitForExit(20000);
}

var cmd = args.Length > 0 ? args[0].ToLowerInvariant() : (Environment.UserInteractive ? "setup" : "run");
switch (cmd)
{
    case "setup": return args.Contains("--wizard") ? Setup.Wizard() : Setup.Run(args.Skip(1).ToArray());
    case "uninstall": return Setup.Uninstall(args.Contains("--quiet"));
    // For the setup wizard (ScreenWardenUi.exe --setup).
    case "accounts": return Setup.Accounts(args.Skip(1).ToArray());
    case "account-create": return Setup.CreateAccount();
    case "account-standard": return Setup.MakeStandard(args.Skip(1).ToArray());
    case "wizard-info": return Setup.WizardInfo();
    case "service-start": // after an update: start the service again (the installer stopped it)
        RunTool("sc.exe", $"start {Paths.ServiceName}"); return 0;
    case "status": return Setup.Status();
    case "run":
        Host.CreateDefaultBuilder(args)
            .UseWindowsService(o => o.ServiceName = Paths.ServiceName)
            .ConfigureServices(s => s.AddHostedService<Worker>())
            .Build()
            .Run();
        return 0;
    default:
        Console.WriteLine("Family Screen Warden for Windows\n\n  ScreenWarden.exe setup      Pair this computer for one kid (run as administrator; the setup wizard does several)\n  ScreenWarden.exe status     Show what the app knows\n  ScreenWarden.exe uninstall  Remove it (run as administrator)");
        return 1;
}
