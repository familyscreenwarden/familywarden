using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FamilyScreenWarden.Core;

public static class AppKeys
{
    /// <summary>Same as the server: "Bloons TD 6" becomes "bloons-td-6".</summary>
    public static string Of(string name)
    {
        var s = name.ToLowerInvariant().Normalize(NormalizationForm.FormKD);
        s = Regex.Replace(s, "[^a-z0-9]+", "-").Trim('-');
        if (s.Length > 60) s = s[..60];
        return s.Length == 0 ? "app" : s;
    }

    /// <summary>"C:\Program Files\Foo\Foo App.exe" or "Foo App.EXE" becomes "foo app.exe".</summary>
    public static string ExeName(string pathOrName)
    {
        var p = pathOrName.Replace('/', '\\');
        var i = p.LastIndexOf('\\');
        return (i >= 0 ? p[(i + 1)..] : p).ToLower(CultureInfo.InvariantCulture);
    }

    private static readonly Regex InstallerRx = new(@"^(unins\d*|uninst.*|.*uninstall.*|setup|install|installer|update|updater|.*[-_ ]setup)\.exe$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex HelperRx = new(@"(helper|crashhandler|crashreporter|crashpad|errorreporter|bugreport|webhelper|service|updater|squirrel|elevate)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>An uninstaller, setup or updater ("uninstall.exe", "unins000.exe"): never the app itself.</summary>
    public static bool IsInstaller(string pathOrName) => InstallerRx.IsMatch(ExeName(pathOrName));

    /// <summary>Not something to open from the launcher: an installer, or a helper that runs alongside the app.</summary>
    public static bool IsNotLauncher(string pathOrName) => IsInstaller(pathOrName) || HelperRx.IsMatch(ExeName(pathOrName));
}
