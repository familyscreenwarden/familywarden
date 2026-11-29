using System.Xml.Linq;

namespace FamilyScreenWarden.Core;

/// <summary>
/// Microsoft Store apps (MSIX/AppX: Minecraft for Windows, the Minecraft Launcher, Xbox games…) have no Start-menu
/// shortcut and no "installed programs" entry. Their AppxManifest.xml says what each app's program is.
/// </summary>
public static class AppxManifest
{
    public sealed record App(string Id, string? Executable, string? DisplayName, string? Logo);

    public static List<App> Parse(string xml)
    {
        var list = new List<App>();
        try
        {
            var doc = XDocument.Parse(xml);
            var root = doc.Root;
            if (root == null) return list;
            var props = root.Elements().FirstOrDefault(e => e.Name.LocalName == "Properties");
            var pkgName = props?.Elements().FirstOrDefault(e => e.Name.LocalName == "DisplayName")?.Value;
            var pkgLogo = props?.Elements().FirstOrDefault(e => e.Name.LocalName == "Logo")?.Value;
            var apps = root.Elements().FirstOrDefault(e => e.Name.LocalName == "Applications");
            foreach (var a in apps?.Elements().Where(e => e.Name.LocalName == "Application") ?? Enumerable.Empty<XElement>())
            {
                var id = (string?)a.Attribute("Id");
                if (string.IsNullOrEmpty(id)) continue;
                var visual = a.Elements().FirstOrDefault(e => e.Name.LocalName == "VisualElements");
                // Apps that ask not to be listed (helpers, background tasks) are skipped.
                if ((string?)visual?.Attribute("AppListEntry") == "none") continue;
                var name = (string?)visual?.Attribute("DisplayName");
                if (string.IsNullOrEmpty(name) || name.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) name = pkgName;
                if (name != null && name.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) name = null;
                var logo = (string?)visual?.Attribute("Square150x150Logo") ?? (string?)visual?.Attribute("Square44x44Logo") ?? pkgLogo;
                list.Add(new App(id, (string?)a.Attribute("Executable"), name, logo));
            }
        }
        catch { }
        return list;
    }

    /// <summary>Microsoft's own packages that are games or game launchers (listed like any app). Everything else from
    /// Microsoft in WindowsApps is part of Windows and left alone.</summary>
    public static readonly string[] MicrosoftGames =
    {
        "Microsoft.MinecraftUWP", "Microsoft.MinecraftEducationEdition", "Microsoft.MinecraftJavaEdition", "Microsoft.4297127D64EC6",
        "Microsoft.MicrosoftSolitaireCollection", "Microsoft.MicrosoftMahjong", "Microsoft.MicrosoftJigsaw", "Microsoft.MicrosoftSudoku",
    };

    /// <summary>Xbox pieces under the server's one "Xbox &amp; Game Bar" switch (not listed on their own). Xbox sign-in
    /// (Microsoft.XboxIdentityProvider) and the friends UI (Microsoft.Xbox.TCUI) stay part of Windows, so games still sign in.</summary>
    public static readonly string[] XboxParts =
    {
        "Microsoft.GamingApp", "Microsoft.XboxApp", "Microsoft.XboxGamingOverlay", "Microsoft.XboxSpeechToTextOverlay", "Microsoft.XboxDevices",
    };

    private static bool In(string[] list, string packageFolderOrPath)
        => list.Any(g => packageFolderOrPath.Contains("\\WindowsApps\\" + g + "_", StringComparison.OrdinalIgnoreCase)
                         || packageFolderOrPath.StartsWith(g + "_", StringComparison.OrdinalIgnoreCase));

    /// <summary>A Microsoft game: listed as an app, and limited like one.</summary>
    public static bool IsMicrosoftGame(string packageFolderOrPath) => In(MicrosoftGames, packageFolderOrPath);

    /// <summary>A Microsoft program that is limited (a game, or a part of Xbox &amp; Game Bar).</summary>
    public static bool IsLimitedMicrosoft(string packageFolderOrPath) => In(MicrosoftGames, packageFolderOrPath) || In(XboxParts, packageFolderOrPath);
}
