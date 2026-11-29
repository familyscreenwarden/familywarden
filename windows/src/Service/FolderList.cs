using System.Diagnostics;

namespace FamilyScreenWarden.Service;

/// <summary>
/// "Browse folders" from the parent console: one folder of this PC, listed for a parent picking a program to allow. Only drives,
/// folders and programs (.exe) are sent, never other files. The Windows folder and hidden or system folders are left out.
/// </summary>
internal static class FolderList
{
    public sealed record Item(string Name, string Kind, string? Label);

    public static (string Path, List<Item> Entries, string? Error) List(string path)
    {
        var list = new List<Item>();
        try
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable))
                {
                    string? label = null;
                    try { label = string.IsNullOrEmpty(d.VolumeLabel) ? d.Name.TrimEnd('\\') : $"{d.VolumeLabel} ({d.Name.TrimEnd('\\')})"; } catch { }
                    list.Add(new Item(d.Name, "drive", label));
                }
                return ("", list, null);
            }
            var full = Path.GetFullPath(path);
            if (full.Contains("..") || !Directory.Exists(full)) return (path, list, "That folder isn't there.");
            var win = Paths.SystemRoot.TrimEnd('\\');
            foreach (var dir in new DirectoryInfo(full).EnumerateDirectories().OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    if ((dir.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                    if (dir.FullName.Equals(win, StringComparison.OrdinalIgnoreCase) || dir.Name.Equals("WindowsApps", StringComparison.OrdinalIgnoreCase)) continue;
                    list.Add(new Item(dir.Name, "dir", null));
                }
                catch { }
                if (list.Count >= 400) break;
            }
            foreach (var f in new DirectoryInfo(full).EnumerateFiles("*.exe").OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
            {
                string? label = null;
                try { var d = FileVersionInfo.GetVersionInfo(f.FullName).FileDescription?.Trim(); if (!string.IsNullOrEmpty(d) && d.Length <= 80) label = d; } catch { }
                list.Add(new Item(f.Name, "exe", label));
                if (list.Count >= 550) break;
            }
            return (full, list, null);
        }
        catch (UnauthorizedAccessException) { return (path, list, "Windows doesn't let anyone list that folder."); }
        catch (Exception e) { return (path, list, e.Message); }
    }
}
