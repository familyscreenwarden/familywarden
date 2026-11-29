using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace FamilyScreenWarden.Service;

/// <summary>
/// Windows accounts for the setup wizard: list them, make a new one for a kid, make a kid's account a Standard user,
/// and automatic sign-in. Runs as the grown-up (an administrator) during setup only.
/// </summary>
internal static class LocalUsers
{
    public sealed record Account(string User, string FullName, bool Admin, bool Me);

    // ---------------------------------------------------------------- list
    /// <summary>Every enabled local account people sign in with (not the built-in Administrator, Guest or system ones).</summary>
    public static List<Account> List()
    {
        var list = new List<Account>();
        var me = Environment.UserName;
        IntPtr buf = IntPtr.Zero, resume = IntPtr.Zero;
        try
        {
            var rc = NetUserEnum(null, 1, FILTER_NORMAL_ACCOUNT, out buf, MAX_PREFERRED_LENGTH, out var read, out _, ref resume);
            if (rc != 0 && rc != ERROR_MORE_DATA) throw new InvalidOperationException("NetUserEnum " + rc);
            var size = Marshal.SizeOf<USER_INFO_1>();
            for (var i = 0; i < read; i++)
            {
                var u = Marshal.PtrToStructure<USER_INFO_1>(IntPtr.Add(buf, i * size));
                if ((u.usri1_flags & UF_ACCOUNTDISABLE) != 0) continue;
                var sid = SidOf(u.usri1_name);
                // Built-in accounts: Administrator (-500), Guest (-501), DefaultAccount (-503), WDAGUtilityAccount (-504).
                if (sid != null && new[] { "-500", "-501", "-503", "-504" }.Any(sid.EndsWith)) continue;
                list.Add(new Account(u.usri1_name, FullName(u.usri1_name), IsAdmin(u.usri1_name), string.Equals(u.usri1_name, me, StringComparison.OrdinalIgnoreCase)));
            }
        }
        finally { if (buf != IntPtr.Zero) NetApiBufferFree(buf); }
        return list.OrderBy(a => !a.Me).ThenBy(a => a.User, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string? SidOf(string user)
    {
        try { return ((SecurityIdentifier)new NTAccount(user).Translate(typeof(SecurityIdentifier))).Value; }
        catch { return null; }
    }

    private static string FullName(string user)
    {
        if (NetUserGetInfo(null, user, 10, out var buf) != 0) return "";
        try { return Marshal.PtrToStructure<USER_INFO_10>(buf).usri10_full_name ?? ""; }
        finally { NetApiBufferFree(buf); }
    }

    private static string GroupName(string sid) => ((NTAccount)new SecurityIdentifier(sid).Translate(typeof(NTAccount))).Value.Split('\\').Last();
    private const string AdminsSid = "S-1-5-32-544";
    private const string UsersSid = "S-1-5-32-545";

    public static bool IsAdmin(string user)
    {
        // The local Administrators group, directly (an account in it through another group is rare at home).
        IntPtr buf = IntPtr.Zero, resume = IntPtr.Zero;
        try
        {
            if (NetLocalGroupGetMembers(null, GroupName(AdminsSid), 3, out buf, MAX_PREFERRED_LENGTH, out var read, out _, ref resume) != 0) return false;
            var size = Marshal.SizeOf<LOCALGROUP_MEMBERS_INFO_3>();
            for (var i = 0; i < read; i++)
            {
                var m = Marshal.PtrToStructure<LOCALGROUP_MEMBERS_INFO_3>(IntPtr.Add(buf, i * size)).lgrmi3_domainandname ?? "";
                if (string.Equals(m.Split('\\').Last(), user, StringComparison.OrdinalIgnoreCase) && m.StartsWith(Environment.MachineName + "\\", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }
        catch { return false; }
        finally { if (buf != IntPtr.Zero) NetApiBufferFree(buf); }
    }

    // ---------------------------------------------------------------- create, make Standard
    /// <summary>A new Standard account (in Users, not Administrators). The password can be empty.</summary>
    public static void Create(string user, string fullName, string password)
    {
        var info = new USER_INFO_1
        {
            usri1_name = user,
            usri1_password = password,
            usri1_priv = USER_PRIV_USER,
            usri1_flags = UF_SCRIPT | UF_NORMAL_ACCOUNT | UF_DONT_EXPIRE_PASSWD | (password.Length == 0 ? UF_PASSWD_NOTREQD : 0),
            usri1_comment = "Made by Family Screen Warden setup",
        };
        var rc = NetUserAdd(null, 1, ref info, out var parm);
        if (rc != 0) throw new InvalidOperationException(rc switch
        {
            2224 => "There's already an account with that name.",
            2245 => "Windows wants a longer or harder password for new accounts on this PC.",
            _ => $"Windows couldn't make the account (error {rc}{(parm > 0 ? ", field " + parm : "")}).",
        });
        if (fullName.Length > 0)
        {
            var name = new USER_INFO_1011 { usri1011_full_name = fullName };
            NetUserSetInfo(null, user, 1011, ref name, out _);
        }
        AddTo(UsersSid, user); // NetUserAdd normally does this already
    }

    /// <summary>Takes a kid's account out of Administrators (and makes sure it's in Users).</summary>
    public static void MakeStandard(string user)
    {
        if (string.Equals(user, Environment.UserName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("That's the account you're using now. Sign in as another administrator to change it.");
        var otherAdmins = List().Count(a => a.Admin && !string.Equals(a.User, user, StringComparison.OrdinalIgnoreCase));
        if (otherAdmins == 0) throw new InvalidOperationException("It's the only administrator on this PC. Make a grown-up administrator account first.");
        AddTo(UsersSid, user);
        var m = new LOCALGROUP_MEMBERS_INFO_3 { lgrmi3_domainandname = Environment.MachineName + "\\" + user };
        var rc = NetLocalGroupDelMembers(null, GroupName(AdminsSid), 3, ref m, 1);
        if (rc != 0 && rc != ERROR_MEMBER_NOT_IN_ALIAS) throw new InvalidOperationException($"Windows couldn't change it (error {rc}).");
    }

    private static void AddTo(string groupSid, string user)
    {
        var m = new LOCALGROUP_MEMBERS_INFO_3 { lgrmi3_domainandname = Environment.MachineName + "\\" + user };
        var rc = NetLocalGroupAddMembers(null, GroupName(groupSid), 3, ref m, 1);
        if (rc != 0 && rc != ERROR_MEMBER_IN_ALIAS) Log.Write($"Adding {user} to a group: error {rc}");
    }

    // ---------------------------------------------------------------- automatic sign-in
    private const string WinlogonKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon";

    /// <summary>Signs in to this account by itself when the PC starts. The password is kept as an LSA secret
    /// (encrypted by Windows, the way Microsoft's Autologon tool does it), never in the registry in plain text.</summary>
    public static void SetAutoSignIn(string user, string password)
    {
        using (var k = Registry.LocalMachine.CreateSubKey(WinlogonKey))
        {
            k.SetValue("AutoAdminLogon", "1", RegistryValueKind.String);
            k.SetValue("DefaultUserName", user, RegistryValueKind.String);
            k.SetValue("DefaultDomainName", Environment.MachineName, RegistryValueKind.String);
            k.DeleteValue("DefaultPassword", false);
            k.DeleteValue("AutoLogonCount", false);
        }
        StoreSecret("DefaultPassword", password);
        // Windows 11 hides automatic sign-in for "Windows Hello only" PCs; this lets it work for local accounts.
        try
        {
            using var p = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\PasswordLess\Device");
            p.SetValue("DevicePasswordLessBuildVersion", 0, RegistryValueKind.DWord);
        }
        catch { }
    }

    /// <summary>Back to the normal sign-in screen (only if it was signing in automatically).</summary>
    public static void ClearAutoSignIn()
    {
        using var k = Registry.LocalMachine.CreateSubKey(WinlogonKey);
        if (k.GetValue("AutoAdminLogon") as string == "1") k.SetValue("AutoAdminLogon", "0", RegistryValueKind.String);
        k.DeleteValue("DefaultPassword", false);
        StoreSecret("DefaultPassword", null);
    }

    public static string? AutoSignInUser()
    {
        using var k = Registry.LocalMachine.OpenSubKey(WinlogonKey);
        return k?.GetValue("AutoAdminLogon") as string == "1" ? k.GetValue("DefaultUserName") as string : null;
    }

    private static void StoreSecret(string name, string? value)
    {
        var attrs = new LSA_OBJECT_ATTRIBUTES { Length = Marshal.SizeOf<LSA_OBJECT_ATTRIBUTES>() };
        var st = LsaOpenPolicy(IntPtr.Zero, ref attrs, POLICY_CREATE_SECRET, out var policy);
        if (st != 0) throw new InvalidOperationException("Windows refused automatic sign-in (" + LsaNtStatusToWinError(st) + ").");
        var key = Lsa(name);
        try
        {
            if (value == null) st = LsaStorePrivateData(policy, ref key, IntPtr.Zero);
            else
            {
                var data = Lsa(value);
                var p = Marshal.AllocHGlobal(Marshal.SizeOf<LSA_UNICODE_STRING>());
                try
                {
                    Marshal.StructureToPtr(data, p, false);
                    st = LsaStorePrivateData(policy, ref key, p);
                }
                finally { Marshal.FreeHGlobal(p); Free(data); }
            }
            // Deleting a secret that isn't there is fine.
            if (st != 0 && !(value == null && LsaNtStatusToWinError(st) == 2)) throw new InvalidOperationException("Windows couldn't keep the password (" + LsaNtStatusToWinError(st) + ").");
        }
        finally { Free(key); LsaClose(policy); }
    }

    private static LSA_UNICODE_STRING Lsa(string s) => new() { Buffer = Marshal.StringToHGlobalUni(s), Length = (ushort)(s.Length * 2), MaximumLength = (ushort)(s.Length * 2 + 2) };
    private static void Free(LSA_UNICODE_STRING s) { if (s.Buffer != IntPtr.Zero) Marshal.FreeHGlobal(s.Buffer); }

    // ---------------------------------------------------------------- this PC
    /// <summary>A stable id for this PC (a hash of Windows' own MachineGuid, so the GUID itself never leaves the PC).</summary>
    public static string MachineId()
    {
        string? guid = null;
        try
        {
            using var k = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            guid = k?.GetValue("MachineGuid") as string;
        }
        catch { }
        guid ??= Environment.MachineName;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("screenwarden:" + guid))).ToLowerInvariant()[..32];
    }

    // ---------------------------------------------------------------- Win32
    private const int FILTER_NORMAL_ACCOUNT = 2, MAX_PREFERRED_LENGTH = -1, ERROR_MORE_DATA = 234;
    private const int ERROR_MEMBER_IN_ALIAS = 1378, ERROR_MEMBER_NOT_IN_ALIAS = 1377;
    private const uint USER_PRIV_USER = 1, UF_SCRIPT = 0x1, UF_ACCOUNTDISABLE = 0x2, UF_PASSWD_NOTREQD = 0x20, UF_NORMAL_ACCOUNT = 0x200, UF_DONT_EXPIRE_PASSWD = 0x10000;
    private const uint POLICY_CREATE_SECRET = 0x20;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct USER_INFO_1
    {
        public string usri1_name;
        public string? usri1_password;
        public uint usri1_password_age;
        public uint usri1_priv;
        public string? usri1_home_dir;
        public string? usri1_comment;
        public uint usri1_flags;
        public string? usri1_script_path;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct USER_INFO_10 { public string usri10_name; public string? usri10_comment; public string? usri10_usr_comment; public string? usri10_full_name; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct USER_INFO_1011 { public string usri1011_full_name; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct LOCALGROUP_MEMBERS_INFO_3 { public string lgrmi3_domainandname; }

    [StructLayout(LayoutKind.Sequential)]
    private struct LSA_UNICODE_STRING { public ushort Length; public ushort MaximumLength; public IntPtr Buffer; }

    [StructLayout(LayoutKind.Sequential)]
    private struct LSA_OBJECT_ATTRIBUTES { public int Length; public IntPtr RootDirectory; public IntPtr ObjectName; public uint Attributes; public IntPtr SecurityDescriptor; public IntPtr SecurityQualityOfService; }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)] private static extern int NetUserEnum(string? server, int level, int filter, out IntPtr buf, int prefMax, out int read, out int total, ref IntPtr resume);
    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)] private static extern int NetUserGetInfo(string? server, string user, int level, out IntPtr buf);
    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)] private static extern int NetUserAdd(string? server, int level, ref USER_INFO_1 info, out int parmErr);
    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)] private static extern int NetUserSetInfo(string? server, string user, int level, ref USER_INFO_1011 info, out int parmErr);
    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)] private static extern int NetLocalGroupGetMembers(string? server, string group, int level, out IntPtr buf, int prefMax, out int read, out int total, ref IntPtr resume);
    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)] private static extern int NetLocalGroupAddMembers(string? server, string group, int level, ref LOCALGROUP_MEMBERS_INFO_3 member, int count);
    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)] private static extern int NetLocalGroupDelMembers(string? server, string group, int level, ref LOCALGROUP_MEMBERS_INFO_3 member, int count);
    [DllImport("netapi32.dll")] private static extern int NetApiBufferFree(IntPtr buf);
    [DllImport("advapi32.dll")] private static extern uint LsaOpenPolicy(IntPtr systemName, ref LSA_OBJECT_ATTRIBUTES attrs, uint access, out IntPtr handle);
    [DllImport("advapi32.dll")] private static extern uint LsaStorePrivateData(IntPtr policy, ref LSA_UNICODE_STRING key, IntPtr data);
    [DllImport("advapi32.dll")] private static extern uint LsaClose(IntPtr handle);
    [DllImport("advapi32.dll")] private static extern int LsaNtStatusToWinError(uint status);
}
