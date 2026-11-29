using System.Text.Json;
using Microsoft.Win32;

namespace FamilyScreenWarden.Service;

/// <summary>
/// Chrome, Edge and Firefox are pointed at our filter by machine-wide policy, which a standard user can't change.
/// The filter only restricts the kid's own connections (it looks up who owns each one).
/// </summary>
internal static class Browsers
{
    private static readonly string[] Policies = { @"SOFTWARE\Policies\Google\Chrome", @"SOFTWARE\Policies\Microsoft\Edge" };

    public static void Apply(int port)
    {
        foreach (var path in Policies)
        {
            using var k = Registry.LocalMachine.CreateSubKey(path);
            k.SetValue("ProxyMode", "fixed_servers", RegistryValueKind.String);
            k.SetValue("ProxyServer", $"127.0.0.1:{port}", RegistryValueKind.String);
            k.SetValue("QuicAllowed", 0, RegistryValueKind.DWord);
        }
        foreach (var dir in FirefoxDirs())
        {
            try
            {
                var d = Path.Combine(dir, "distribution");
                Directory.CreateDirectory(d);
                var proxy = $"127.0.0.1:{port}";
                var doc = new { policies = new { Proxy = new { Mode = "manual", Locked = true, HTTPProxy = proxy, SSLProxy = proxy, UseHTTPProxyForAllProtocols = true, Passthrough = "" } } };
                File.WriteAllText(Path.Combine(d, "policies.json"), JsonSerializer.Serialize(doc));
            }
            catch (Exception e) { Log.Write("Firefox policy: " + e.Message); }
        }
    }

    public static void Remove()
    {
        foreach (var path in Policies)
        {
            try
            {
                using var k = Registry.LocalMachine.OpenSubKey(path, true);
                if (k == null) continue;
                foreach (var v in new[] { "ProxyMode", "ProxyServer", "QuicAllowed" }) k.DeleteValue(v, false);
            }
            catch (Exception e) { Log.Write("Removing browser policy: " + e.Message); }
        }
        foreach (var dir in FirefoxDirs())
        {
            try
            {
                var f = Path.Combine(dir, "distribution", "policies.json");
                if (File.Exists(f) && File.ReadAllText(f).Contains("127.0.0.1:")) File.Delete(f);
            }
            catch (Exception e) { Log.Write("Removing Firefox policy: " + e.Message); }
        }
    }

    private static IEnumerable<string> FirefoxDirs()
    {
        foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
        {
            if (string.IsNullOrEmpty(root)) continue;
            var d = Path.Combine(root, "Mozilla Firefox");
            if (Directory.Exists(d)) yield return d;
        }
    }
}
