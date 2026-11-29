namespace FamilyScreenWarden.Core;

public sealed record ProcInfo(int Pid, string Name, string Path);

public enum Verdict { Ignore, Allow, AllowBudgeted, Block }

public sealed record Classified(ProcInfo Proc, Verdict Verdict, AppRule? Rule);

/// <summary>Which running programs are allowed. Everything is blocked unless a grown-up allowed it.</summary>
public static class ProcessPolicy
{
    /// <summary>Always left alone: this app and Windows pieces that live outside the Windows folder.</summary>
    private static readonly HashSet<string> AlwaysOk = new(StringComparer.OrdinalIgnoreCase)
    {
        "screenwarden.exe", "screenwardenui.exe", "msedgewebview2.exe", "mpdefendercoreservice.exe", "securityhealthsystray.exe", "onedrive.exe",
    };

    private static bool Under(string path, string dir) => path.StartsWith(dir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    private static string DirOf(string path) { var i = path.LastIndexOf('\\'); return i > 0 ? path[..i] : path; }

    private static int Depth(string dir) => dir.Split('\\', StringSplitOptions.RemoveEmptyEntries).Length;

    public static bool IsSystem(ProcInfo p, string systemRoot)
    {
        if (string.IsNullOrEmpty(p.Path)) return true; // can't tell: leave it
        if (Under(p.Path, systemRoot)) return true;
        if (AlwaysOk.Contains(p.Name)) return true;
        // Windows' own Store apps (Photos, Calculator…) are part of Windows; Microsoft's games (Minecraft…) are not.
        if (p.Path.Contains("\\WindowsApps\\Microsoft.", StringComparison.OrdinalIgnoreCase) && !AppxManifest.IsLimitedMicrosoft(p.Path)) return true;
        if (p.Path.Contains("\\Common Files\\", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>
    /// Programs that come with an app but live in other folders (a launcher's web helper, a game's real program).
    /// Keyed by the app's squashed name ("epicgameslauncher"). Allowing or blocking the app covers these too.
    /// </summary>
    private static readonly Dictionary<string, string[]> Families = new()
    {
        ["epicgameslauncher"] = new[] { "epicgameslauncher.exe", "epicwebhelper.exe", "eosbootstrapper.exe", "eosoverlayrenderer-win64-shipping.exe", "epiconlineservicesuserhelper.exe", "epiconlineserviceshost.exe", "unrealcefsubprocess.exe", "epicgameslauncher-win32-shipping.exe" },
        ["epicgames"] = new[] { "epicgameslauncher.exe", "epicwebhelper.exe", "eosbootstrapper.exe", "eosoverlayrenderer-win64-shipping.exe", "epiconlineservicesuserhelper.exe", "epiconlineserviceshost.exe", "unrealcefsubprocess.exe" },
        ["steam"] = new[] { "steam.exe", "steamwebhelper.exe", "steamservice.exe", "gameoverlayui.exe", "steamerrorreporter.exe" },
        ["battlenet"] = new[] { "battle.net.exe", "agent.exe", "battle.net launcher.exe" },
        ["riotclient"] = new[] { "riotclientservices.exe", "riotclientux.exe", "riotclientuxrender.exe", "riotclientcrashhandler.exe" },
        ["eaapp"] = new[] { "eadesktop.exe", "eabackgroundservice.exe", "ealocalhostsvc.exe", "eacefsubprocess.exe" },
        ["ubisoftconnect"] = new[] { "upc.exe", "uplaywebcore.exe", "ubisoftconnect.exe", "ubisoftgamelauncher.exe" },
        ["goggalaxy"] = new[] { "galaxyclient.exe", "galaxyclient helper.exe", "galaxycommunication.exe" },
        // Minecraft: the launcher, Java Edition (runs as javaw.exe from the launcher's own Java) and Bedrock (Minecraft.Windows.exe).
        ["minecraftlauncher"] = new[] { "mcplaceholderstub.exe", "minecraftlauncher.exe", "minecraft.exe", "javaw.exe" },
        ["minecraft"] = new[] { "mcplaceholderstub.exe", "minecraftlauncher.exe", "minecraft.exe", "javaw.exe", "minecraft.windows.exe" },
        ["minecraftjavaedition"] = new[] { "mcplaceholderstub.exe", "minecraftlauncher.exe", "minecraft.exe", "javaw.exe" },
        ["minecraftjava"] = new[] { "mcplaceholderstub.exe", "minecraftlauncher.exe", "minecraft.exe", "javaw.exe" },
        ["minecraftforwindows"] = new[] { "mcplaceholderstub.exe", "minecraft.windows.exe" },
        ["minecraftbedrock"] = new[] { "mcplaceholderstub.exe", "minecraft.windows.exe" },
        ["minecraftbedrockedition"] = new[] { "mcplaceholderstub.exe", "minecraft.windows.exe" },
        ["minecrafteducation"] = new[] { "minecraft.windows.exe" },
        // Xbox & Game Bar (one switch on the server): Game Bar, party chat, the Xbox app. Sign-in (Xbox Identity) stays part of Windows.
        ["xboxgamebar"] = new[] { "gamebar.exe", "gamebarftserver.exe", "gamebarelevatedft_alias.exe", "xboxgamebarwidgets.exe", "xboxpcapp.exe", "xboxpcappft.exe", "xboxappservices.exe", "xboxpcapp.exe", "gamingservicesui.exe", "xboxpartychat.exe", "xboxaccessories.exe", "xboxpctray.exe" },
        ["roblox"] = new[] { "robloxplayerbeta.exe", "robloxplayerlauncher.exe", "robloxstudiobeta.exe" },
        ["robloxplayer"] = new[] { "robloxplayerbeta.exe", "robloxplayerlauncher.exe" },
        ["fortnite"] = new[] { "fortnitelauncher.exe", "fortniteclient-win64-shipping.exe", "fortniteclient-win64-shipping_eac_eos.exe", "fortniteclient-win64-shipping_be.exe" },
    };

    /// <summary>"Epic Games Launcher", "epic-games-launcher" and "EpicGamesLauncher.exe" all become "epicgameslauncher".</summary>
    internal static string Squash(string s)
    {
        var n = s.ToLowerInvariant();
        if (n.EndsWith(".exe")) n = n[..^4];
        return new string(n.Where(char.IsLetterOrDigit).ToArray());
    }

    public static AppRule? MatchRule(ProcInfo p, IEnumerable<AppRule> rules)
    {
        var name = p.Name.ToLowerInvariant();
        var bare = name.EndsWith(".exe") ? name[..^4] : name;
        var byKey = AppKeys.Of(bare);
        var squashed = Squash(name);
        var list = rules as IReadOnlyList<AppRule> ?? rules.ToList();
        // 1. The program is listed for the app.
        foreach (var r in list)
            if (r.Exes.Any(e => !AppKeys.IsInstaller(e) && AppKeys.ExeName(e) == name)) return r;
        // 2. The program's name is the app's name ("steam.exe" for Steam, "EpicGamesLauncher.exe" for Epic Games Launcher).
        foreach (var r in list)
            if (r.Key == byKey || Squash(r.Key) == squashed || Squash(r.Name) == squashed) return r;
        // 3. A program that comes with the app (Epic's web helper, Fortnite's game program).
        foreach (var r in list)
            if (Families.TryGetValue(Squash(r.Name), out var fam) || Families.TryGetValue(Squash(r.Key), out fam))
                if (fam.Contains(name)) return r;
        // 4. The program's name starts with the app's ("FortniteClient-Win64-Shipping.exe" for Fortnite). Not for very short names.
        AppRule? best = null;
        foreach (var r in list)
        {
            var k = Squash(r.Name);
            if (k.Length >= 5 && squashed.StartsWith(k) && (best == null || k.Length > Squash(best.Name).Length)) best = r;
        }
        if (best != null) return best;
        // 5. The game's own folder: C:\XboxGames\Minecraft- Java Edition\..., ...\steamapps\common\Portal 2\..., ...\Epic Games\Fortnite\...
        if (GameFolder(p.Path) is { Length: >= 3 } folder)
            foreach (var r in list)
            {
                var k = Squash(r.Name);
                if (k == folder || (k.Length >= 5 && folder.StartsWith(k)) || (folder.Length >= 5 && k.StartsWith(folder))) return r;
            }
        return null;
    }

    private static readonly string[] GameRoots = { "xboxgames", "common", "epic games" };

    /// <summary>The squashed name of the game folder a program lives in, under a store's games folder (or null).</summary>
    internal static string? GameFolder(string path)
    {
        var parts = path.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length - 2; i++)
        {
            var seg = parts[i].ToLowerInvariant();
            if (seg == "common" && (i == 0 || !parts[i - 1].Equals("steamapps", StringComparison.OrdinalIgnoreCase))) continue;
            if (GameRoots.Contains(seg)) return Squash(parts[i + 1]);
        }
        return null;
    }

    /// <param name="pinned">Rules that only count for programs in one folder (rule key → folder), so a copy of the program somewhere else doesn't count.</param>
    public static List<Classified> ClassifyAll(IEnumerable<ProcInfo> procs, IReadOnlyList<AppRule> rules, string systemRoot, IReadOnlyDictionary<string, string>? pinned = null)
    {
        var list = procs.ToList();
        var direct = new Dictionary<int, AppRule>();
        foreach (var p in list)
            if (!IsSystem(p, systemRoot) && MatchRule(p, rules) is { } r && (pinned == null || !pinned.TryGetValue(r.Key, out var dir) || Under(p.Path, dir))) direct[p.Pid] = r;
        var anchors = list.Where(p => direct.ContainsKey(p.Pid) && Depth(DirOf(p.Path)) >= 3).Select(p => (Dir: DirOf(p.Path), Rule: direct[p.Pid])).ToList();
        var result = new List<Classified>();
        foreach (var p in list)
        {
            if (IsSystem(p, systemRoot)) { result.Add(new Classified(p, Verdict.Ignore, null)); continue; }
            var rule = direct.GetValueOrDefault(p.Pid);
            // A helper that lives inside an app's own folder belongs to that app.
            if (rule == null && !(pinned != null && MatchRule(p, rules) is { } pr && pinned.ContainsKey(pr.Key)))
            {
                var a = anchors.OrderByDescending(x => x.Dir.Length).FirstOrDefault(x => x.Dir.Equals(DirOf(p.Path), StringComparison.OrdinalIgnoreCase) || Under(p.Path, x.Dir));
                if (a.Rule != null) rule = a.Rule;
            }
            if (rule == null) result.Add(new Classified(p, Verdict.Block, null));
            else if (!rule.Allowed) result.Add(new Classified(p, Verdict.Block, rule));
            else result.Add(new Classified(p, rule.Budgeted ? Verdict.AllowBudgeted : Verdict.Allow, rule));
        }
        return result;
    }
}
