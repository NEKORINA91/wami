using System;
using System.IO;
using System.Linq;

namespace Wami.App;

/// <summary>
/// Turns a picked app into an allow-list entry.
/// Games usually have a launcher AND a separate game exe (e.g. Genshin: launcher.exe +
/// GenshinImpact.exe in a subfolder), so WAMI allows the app's whole install folder
/// whenever that folder is specific to the app. Broad folders (C:\Program Files, your
/// user folder, Downloads...) are never allowed as a whole - then only the exe is allowed.
/// </summary>
public static class AllowRules
{
    private static readonly string[] BroadFolders = new[]
    {
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
        Path.GetTempPath(),
    }.Where(p => !string.IsNullOrEmpty(p)).Select(Norm).ToArray();

    private static readonly string WinDir = Norm(Environment.GetFolderPath(Environment.SpecialFolder.Windows));

    private static string Norm(string p) => p.TrimEnd('\\', '/');

    /// <summary>Best allow-list entry for an exe: its folder ("C:\Games\Genshin\") or just "game.exe".</summary>
    public static string EntryForExe(string exePath)
    {
        var dir = Path.GetDirectoryName(exePath);
        return dir != null && IsSpecificFolder(dir) ? Norm(dir) + "\\" : Path.GetFileName(exePath);
    }

    /// <summary>Entry for a folder the user (or a game library) picked.</summary>
    public static string? EntryForFolder(string folder) =>
        IsSpecificFolder(folder) ? Norm(folder) + "\\" : null;

    public static bool IsSpecificFolder(string folder)
    {
        var d = Norm(folder);
        var root = Path.GetPathRoot(d);
        if (string.IsNullOrEmpty(root) || string.Equals(Norm(root), d, StringComparison.OrdinalIgnoreCase)) return false; // drive root
        if (d.StartsWith(WinDir, StringComparison.OrdinalIgnoreCase)) return false;
        return !BroadFolders.Any(b => string.Equals(b, d, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Short, friendly name for an entry, for lists.</summary>
    public static string Title(string entry)
    {
        if (entry.EndsWith("\\"))
        {
            var name = Path.GetFileName(Norm(entry));
            return string.IsNullOrEmpty(name) ? entry : name;
        }
        return entry;
    }

    public static string Detail(string entry) =>
        entry.EndsWith("\\") ? "Whole folder: " + entry : "Any app named " + entry;
}
