using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json.Serialization;
using FamilyScreenWarden.Core;

namespace FamilyScreenWarden.Service;

/// <summary>One kid's Windows account on this PC, paired as its own computer in the family's Family Screen Warden account.</summary>
internal sealed class KidLink
{
    public string WindowsUser { get; set; } = "";
    public string ComputerId { get; set; } = "";
    public string MemberId { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Log what would be closed, but don't close it (switched in the parent console).</summary>
    public bool ObserveOnly { get; set; }
    public string TokenProtected { get; set; } = "";
    public string SecretProtected { get; set; } = "";
    [JsonIgnore] public string Token => Config.Unprotect(TokenProtected);
    [JsonIgnore] public string Secret => Config.Unprotect(SecretProtected);
    /// <summary>This kid's own counters and rules (time used, the last snapshot).</summary>
    [JsonIgnore] public string StateFile => Path.Combine(Paths.DataDir, $"state-{(ComputerId.Length > 0 ? ComputerId : "kid")}.json");
}

internal sealed class Config
{
    public string ServerUrl { get; set; } = "";
    /// <summary>This PC (a hash of Windows' machine id): ties the kids' computers on this PC together on the server.</summary>
    public string MachineId { get; set; } = "";
    public string PcName { get; set; } = "";
    public int ProxyPort { get; set; } = 18740;
    /// <summary>Every kid's Windows account on this PC.</summary>
    public List<KidLink> Kids { get; set; } = new();

    // The older settings file had one kid per PC: these are read once and moved into Kids.
    public string? WindowsUser { get; set; }
    public string? ComputerId { get; set; }
    public bool? ObserveOnly { get; set; }
    public string? TokenProtected { get; set; }
    public string? SecretProtected { get; set; }

    /// <summary>Moves an older settings file (one kid) into the list. True when something changed.</summary>
    public bool Upgrade()
    {
        if (string.IsNullOrEmpty(TokenProtected) || Kids.Count > 0) return false;
        Kids.Add(new KidLink
        {
            WindowsUser = WindowsUser ?? "",
            ComputerId = ComputerId ?? "",
            ObserveOnly = ObserveOnly ?? false,
            TokenProtected = TokenProtected!,
            SecretProtected = SecretProtected ?? "",
        });
        // Its counters carry over.
        var legacy = Path.Combine(Paths.DataDir, "state.json");
        try { if (File.Exists(legacy) && !File.Exists(Kids[0].StateFile)) File.Move(legacy, Kids[0].StateFile); } catch { }
        WindowsUser = ComputerId = TokenProtected = SecretProtected = null;
        ObserveOnly = null;
        return true;
    }

    public static string Protect(string plain) => Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), null, DataProtectionScope.LocalMachine));
    public static string Unprotect(string b64) => Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(b64), null, DataProtectionScope.LocalMachine));

    public static Config? Load()
    {
        try
        {
            if (!File.Exists(Paths.ConfigFile)) return null;
            var c = Json.From<Config>(File.ReadAllText(Paths.ConfigFile));
            if (c != null && c.Upgrade()) { c.Save(); Log.Write("Moved the settings to the new format (several kids per PC)"); }
            return c;
        }
        catch (Exception e) { Log.Write("Config unreadable: " + e.Message); return null; }
    }

    public void Save()
    {
        EnsureDataDir();
        var tmp = Paths.ConfigFile + ".tmp";
        File.WriteAllText(tmp, Json.To(this));
        File.Move(tmp, Paths.ConfigFile, true);
    }

    /// <summary>Only the system and administrators can read or change the data folder (the kid's account can't).</summary>
    public static void EnsureDataDir()
    {
        Directory.CreateDirectory(Paths.DataDir);
        var di = new DirectoryInfo(Paths.DataDir);
        var sec = new DirectorySecurity();
        sec.SetAccessRuleProtection(true, false);
        var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        di.SetAccessControl(sec);
    }
}

internal static class StateStore
{
    public static LocalState Load(string file)
    {
        try { if (File.Exists(file)) return Json.From<LocalState>(File.ReadAllText(file)) ?? new LocalState(); }
        catch (Exception e) { Log.Write("State unreadable, starting fresh: " + e.Message); }
        return new LocalState();
    }

    public static void Save(string file, LocalState s)
    {
        try
        {
            var tmp = file + ".tmp";
            File.WriteAllText(tmp, Json.To(s));
            File.Move(tmp, file, true);
        }
        catch (Exception e) { Log.Write("Couldn't save state: " + e.Message); }
    }
}
