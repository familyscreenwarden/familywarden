namespace FamilyScreenWarden.Service;

internal static class Paths
{
    public const string ServiceName = "ScreenWarden";
    /// <summary>The app's version (set by the build: Version in the .csproj, or -p:Version=… in CI).</summary>
    public static readonly string Version = typeof(Paths).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.0.0";
    public static string InstallDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Family Screen Warden");
    public static string DataDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FamilyScreenWarden");
    public static string ConfigFile => Path.Combine(DataDir, "config.json");
    public static string LogFile => Path.Combine(DataDir, "log.txt");
    public static string UiExe => Path.Combine(InstallDir, "ScreenWardenUi.exe");
    /// <summary>The bundled screen-sharing helper for remote desktop (windows/REMOTE.md). Built and pinned in CI.</summary>
    public static string RemoteHelperExe => Path.Combine(InstallDir, "ScreenWardenRemoteHelper.exe");
    public static string SystemRoot => Environment.GetFolderPath(Environment.SpecialFolder.Windows);
}

internal static class Log
{
    private static readonly object Gate = new();

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Paths.DataDir);
                var f = new FileInfo(Paths.LogFile);
                if (f.Exists && f.Length > 1_000_000) File.Move(Paths.LogFile, Paths.LogFile + ".old", true);
                File.AppendAllText(Paths.LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
            }
        }
        catch { /* logging must never break the service */ }
    }
}
