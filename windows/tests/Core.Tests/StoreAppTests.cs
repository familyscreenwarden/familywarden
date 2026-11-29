using FamilyScreenWarden.Core;
using Xunit;

namespace FamilyScreenWarden.Tests;

public class StoreAppTests
{
    private const string Bedrock = """
        <?xml version="1.0" encoding="utf-8"?>
        <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10" xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10">
          <Identity Name="Microsoft.MinecraftUWP" Publisher="CN=Microsoft" Version="1.21.0.0" />
          <Properties><DisplayName>Minecraft for Windows</DisplayName><Logo>Assets\StoreLogo.png</Logo></Properties>
          <Applications>
            <Application Id="App" Executable="Minecraft.Windows.exe" EntryPoint="Windows.FullTrustApplication">
              <uap:VisualElements DisplayName="ms-resource:AppName" Square150x150Logo="Assets\Square150.png" Square44x44Logo="Assets\Square44.png" />
            </Application>
            <Application Id="Helper" Executable="Helper.exe"><uap:VisualElements DisplayName="Helper" AppListEntry="none" Square44x44Logo="a.png" Square150x150Logo="b.png"/></Application>
          </Applications>
        </Package>
        """;

    [Fact]
    public void ReadsTheAppFromItsManifest()
    {
        var apps = AppxManifest.Parse(Bedrock);
        var a = Assert.Single(apps); // the hidden helper is skipped
        Assert.Equal("App", a.Id);
        Assert.Equal("Minecraft.Windows.exe", a.Executable);
        Assert.Equal("Minecraft for Windows", a.DisplayName); // from the package when the app's name is a resource
        Assert.Equal(@"Assets\Square150.png", a.Logo);
        Assert.Empty(AppxManifest.Parse("not xml"));
    }

    private static readonly string Sys = @"C:\Windows";
    private static ProcInfo P(string path) => new(1, AppKeys.ExeName(path), path);

    [Fact]
    public void MinecraftFromTheStoreCanBeLimited()
    {
        var bedrock = P(@"C:\Program Files\WindowsApps\Microsoft.MinecraftUWP_1.21.0.0_x64__8wekyb3d8bbwe\Minecraft.Windows.exe");
        var photos = P(@"C:\Program Files\WindowsApps\Microsoft.Windows.Photos_2024.1.0_x64__8wekyb3d8bbwe\Photos.exe");
        Assert.False(ProcessPolicy.IsSystem(bedrock, Sys)); // used to be left alone like the rest of Windows
        Assert.True(ProcessPolicy.IsSystem(photos, Sys));
        var rules = new List<AppRule> { new() { Key = "minecraft", Name = "Minecraft", Allowed = true } };
        Assert.Equal("minecraft", ProcessPolicy.MatchRule(bedrock, rules)?.Key);
        // Java Edition runs as javaw.exe from the launcher's own Java.
        var java = P(@"C:\Users\kid\AppData\Roaming\.minecraft\runtime\java-runtime-delta\windows-x64\java-runtime-delta\bin\javaw.exe");
        Assert.Equal("minecraft", ProcessPolicy.MatchRule(java, rules)?.Key);
        var launcher = new List<AppRule> { new() { Key = "minecraft-launcher", Name = "Minecraft Launcher", Allowed = true } };
        Assert.Equal("minecraft-launcher", ProcessPolicy.MatchRule(java, launcher)?.Key);
        Assert.Equal("minecraft-launcher", ProcessPolicy.MatchRule(P(@"C:\Program Files\WindowsApps\Microsoft.4297127D64EC6_2.0.0.0_x64__8wekyb3d8bbwe\Minecraft.exe"), launcher)?.Key);
        // Not allowed: the Store copy is closed now.
        var blocked = ProcessPolicy.ClassifyAll(new[] { bedrock }, new List<AppRule>(), Sys);
        Assert.Equal(Verdict.Block, blocked[0].Verdict);
    }
}

public class XboxTests
{
    private static ProcInfo P(string path) => new(1, AppKeys.ExeName(path), path);

    [Fact]
    public void GameBarAndTheXboxAppFollowTheOneSwitch()
    {
        var bar = P(@"C:\Program Files\WindowsApps\Microsoft.XboxGamingOverlay_7.325.0.0_x64__8wekyb3d8bbwe\GameBar.exe");
        var app = P(@"C:\Program Files\WindowsApps\Microsoft.GamingApp_2509.1001.0.0_x64__8wekyb3d8bbwe\XboxPcApp.exe");
        var signIn = P(@"C:\Program Files\WindowsApps\Microsoft.XboxIdentityProvider_12.115.0.0_x64__8wekyb3d8bbwe\XboxIdp.exe");
        Assert.False(ProcessPolicy.IsSystem(bar, @"C:\Windows"));
        Assert.True(ProcessPolicy.IsSystem(signIn, @"C:\Windows")); // games still sign in with the switch off
        var on = new List<AppRule> { new() { Key = "xbox-game-bar", Name = "Xbox & Game Bar", Allowed = true } };
        Assert.Equal("xbox-game-bar", ProcessPolicy.MatchRule(bar, on)?.Key);
        Assert.Equal("xbox-game-bar", ProcessPolicy.MatchRule(app, on)?.Key);
        var off = new List<AppRule> { new() { Key = "xbox-game-bar", Name = "Xbox & Game Bar", Allowed = false } };
        Assert.Equal(Verdict.Block, ProcessPolicy.ClassifyAll(new[] { bar }, off, @"C:\Windows")[0].Verdict);
        Assert.Equal(Verdict.Allow, ProcessPolicy.ClassifyAll(new[] { bar }, on, @"C:\Windows")[0].Verdict);
        // The Xbox pieces aren't listed as apps of their own (the switch covers them); Minecraft is.
        Assert.False(AppxManifest.IsMicrosoftGame("Microsoft.XboxGamingOverlay_7.325.0.0_x64__8wekyb3d8bbwe"));
        Assert.True(AppxManifest.IsMicrosoftGame("Microsoft.MinecraftUWP_1.21.0.0_x64__8wekyb3d8bbwe"));
    }

    [Fact]
    public void XboxGamesFolderAndStubsMatchTheirGame()
    {
        var rules = new List<AppRule>
        {
            new() { Key = "minecraft-java-edition", Name = "Minecraft: Java Edition", Allowed = true },
            new() { Key = "portal-2", Name = "Portal 2", Allowed = true },
            new() { Key = "xbox-game-bar", Name = "Xbox & Game Bar", Allowed = true },
        };
        Assert.Equal("minecraft-java-edition", ProcessPolicy.MatchRule(P(@"C:\XboxGames\Minecraft- Java Edition\Content\MCPlaceholderStub.exe"), rules)?.Key);
        Assert.Equal("minecraft-java-edition", ProcessPolicy.MatchRule(P(@"C:\XboxGames\Minecraft- Java Edition\Content\gamelaunchhelper.exe"), rules)?.Key);
        Assert.Equal("portal-2", ProcessPolicy.MatchRule(P(@"D:\SteamLibrary\steamapps\common\Portal 2\portal2.exe"), rules)?.Key);
        Assert.Equal("xbox-game-bar", ProcessPolicy.MatchRule(P(@"C:\Program Files\WindowsApps\Microsoft.GamingApp_1_x64__8wekyb3d8bbwe\XboxPcTray.exe"), rules)?.Key);
        Assert.Null(ProcessPolicy.MatchRule(P(@"C:\Program Files\Common Files\Something\helper.exe"), rules));
    }

    [Fact]
    public void FindsTheAppsOwnProgramNotTheUninstaller()
    {
        IEnumerable<string> Files(string dir) => dir switch
        {
            @"C:\Program Files (x86)\Steam" => new[] { @"C:\Program Files (x86)\Steam\steam.exe", @"C:\Program Files (x86)\Steam\uninstall.exe", @"C:\Program Files (x86)\Steam\steamerrorreporter.exe" },
            @"D:\SteamLibrary\steamapps\common\Farming Simulator 22" => new[] { @"D:\SteamLibrary\steamapps\common\Farming Simulator 22\FarmingSimulator2022.exe", @"D:\SteamLibrary\steamapps\common\Farming Simulator 22\dedicatedServer.exe" },
            @"C:\Program Files (x86)\Minecraft Launcher" => new[] { @"C:\Program Files (x86)\Minecraft Launcher\MinecraftLauncher.exe", @"C:\Program Files (x86)\Minecraft Launcher\MinecraftLauncherhelper.exe" },
            _ => Array.Empty<string>(),
        };
        Assert.Equal(@"C:\Program Files (x86)\Steam\steam.exe", ExeFinder.Best("Steam", @"C:\Program Files (x86)\Steam\uninstall.exe", null, Files));
        Assert.Equal(@"D:\SteamLibrary\steamapps\common\Farming Simulator 22\FarmingSimulator2022.exe", ExeFinder.Best("Farming Simulator 22", @"C:\Program Files (x86)\Steam\steam\games\abc.ico", @"D:\SteamLibrary\steamapps\common\Farming Simulator 22", Files));
        Assert.Equal(@"C:\Program Files (x86)\Minecraft Launcher\MinecraftLauncher.exe", ExeFinder.Best("Minecraft Launcher", @"C:\Program Files (x86)\Minecraft Launcher\MinecraftLauncherhelper.exe", null, Files));
        Assert.True(AppKeys.IsInstaller("unins000.exe"));
        Assert.False(AppKeys.IsNotLauncher("steam.exe"));
        // An app whose only program name is the uninstaller is still matched by its name.
        var steam = new List<AppRule> { new() { Key = "steam", Name = "Steam", Exes = new[] { "uninstall.exe" }, Allowed = true } };
        Assert.Null(ProcessPolicy.MatchRule(P(@"C:\Program Files\Other\uninstall.exe"), steam));
        Assert.Equal("steam", ProcessPolicy.MatchRule(P(@"C:\Program Files (x86)\Steam\steam.exe"), steam)?.Key);
    }
}
