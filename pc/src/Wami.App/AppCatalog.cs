using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Wami.App;

/// <summary>One app you can pick in the app picker.</summary>
public sealed class PickItem
{
    public string Name { get; set; } = "";
    public string Source { get; set; } = "";   // "Blocked now", "Running", "Steam", "Epic", "Installed"
    public string Entry { get; set; } = "";    // what gets added to the allow list
    public string? IconExe { get; set; }
    public ImageSource? Icon { get; set; }
    public string Detail => AllowRules.Detail(Entry);
}

/// <summary>
/// Finds apps on this PC: things blocked right now, apps with an open window, Steam and
/// Epic games, and everything in the Start menu. Runs on a background thread.
/// Read-only: it never changes anything.
/// </summary>
public static class AppCatalog
{
    private static readonly string WinDir =
        Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";

    public static List<PickItem> Load(IEnumerable<string> blockedNow)
    {
        var items = new List<PickItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string name, string source, string? entry, string? iconExe)
        {
            if (string.IsNullOrWhiteSpace(entry) || !seen.Add(entry)) return;
            items.Add(new PickItem { Name = name, Source = source, Entry = entry, IconExe = iconExe });
        }

        foreach (var path in blockedNow)
            Add(FriendlyName(path), "Blocked now", AllowRules.EntryForExe(path), path);

        foreach (var (name, path) in Safe(Running)) Add(name, "Running", AllowRules.EntryForExe(path), path);
        foreach (var (name, folder, exe) in Safe(SteamGames)) Add(name, "Steam", AllowRules.EntryForFolder(folder), exe);
        foreach (var (name, folder, exe) in Safe(EpicGames)) Add(name, "Epic", AllowRules.EntryForFolder(folder), exe);
        foreach (var (name, path) in Safe(StartMenu)) Add(name, "Installed", AllowRules.EntryForExe(path), path);

        foreach (var item in items) item.Icon = IconOf(item.IconExe);
        return items;
    }

    private static IEnumerable<T> Safe<T>(Func<IEnumerable<T>> source)
    {
        try { return source().ToList(); }
        catch { return Array.Empty<T>(); }
    }

    // ---------- sources ----------

    /// <summary>Apps with a visible window right now (start your game, then pick it here).</summary>
    private static IEnumerable<(string, string)> Running()
    {
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                string? path = null;
                try
                {
                    if (p.MainWindowHandle == IntPtr.Zero) continue;
                    path = ImagePath(p.Id);
                }
                catch { }
                if (path == null || path.StartsWith(WinDir, StringComparison.OrdinalIgnoreCase)) continue;
                yield return (FriendlyName(path), path);
            }
        }
    }

    private static IEnumerable<(string, string)> StartMenu()
    {
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
        };
        var shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType == null) yield break;
        dynamic shell = Activator.CreateInstance(shellType)!;
        try
        {
            foreach (var root in roots.Where(Directory.Exists))
            {
                foreach (var lnk in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories))
                {
                    string target;
                    try { target = (string)shell.CreateShortcut(lnk).TargetPath; }
                    catch { continue; }

                    if (string.IsNullOrEmpty(target) || !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!File.Exists(target) || target.StartsWith(WinDir, StringComparison.OrdinalIgnoreCase)) continue;
                    var name = Path.GetFileNameWithoutExtension(lnk);
                    if (name.Contains("uninstall", StringComparison.OrdinalIgnoreCase)
                        || Path.GetFileName(target).StartsWith("unins", StringComparison.OrdinalIgnoreCase)) continue;

                    yield return (name, target);
                }
            }
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }

    private static IEnumerable<(string, string, string?)> SteamGames()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
        if (key?.GetValue("SteamPath") is not string steam) yield break;
        steam = steam.Replace('/', '\\');

        var libraries = new List<string> { steam };
        var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdf))
        {
            foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                libraries.Add(m.Groups[1].Value.Replace("\\\\", "\\"));
        }

        foreach (var lib in libraries.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var common = Path.Combine(lib, "steamapps", "common");
            if (!Directory.Exists(common)) continue;
            foreach (var game in Directory.EnumerateDirectories(common))
                yield return (Path.GetFileName(game), game, MainExeIn(game));
        }
    }

    private static IEnumerable<(string, string, string?)> EpicGames()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Epic", "EpicGamesLauncher", "Data", "Manifests");
        if (!Directory.Exists(dir)) yield break;

        foreach (var file in Directory.EnumerateFiles(dir, "*.item"))
        {
            string? name = null, folder = null, exe = null;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                var r = doc.RootElement;
                name = r.TryGetProperty("DisplayName", out var n) ? n.GetString() : null;
                folder = r.TryGetProperty("InstallLocation", out var l) ? l.GetString() : null;
                var launch = r.TryGetProperty("LaunchExecutable", out var x) ? x.GetString() : null;
                if (folder != null && launch != null) exe = Path.Combine(folder, launch);
            }
            catch { }
            if (name != null && folder != null && Directory.Exists(folder)) yield return (name, folder, exe);
        }
    }

    // ---------- helpers ----------

    private static string? MainExeIn(string folder)
    {
        try
        {
            return Directory.EnumerateFiles(folder, "*.exe", SearchOption.TopDirectoryOnly)
                .Where(f =>
                {
                    var n = Path.GetFileName(f);
                    return !n.StartsWith("unins", StringComparison.OrdinalIgnoreCase)
                        && !n.Contains("crash", StringComparison.OrdinalIgnoreCase)
                        && !n.Contains("redist", StringComparison.OrdinalIgnoreCase);
                })
                .OrderByDescending(f => new FileInfo(f).Length)
                .FirstOrDefault();
        }
        catch { return null; }
    }

    // Names app frameworks put in their files instead of the app's own name (e.g. GitHub Desktop says "Electron").
    private static readonly HashSet<string> GenericNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Electron", "Chromium", "CefSharp.BrowserSubprocess", "Node.js", "node", "nw.js", "NW.js", "Java(TM) Platform SE binary",
        "OpenJDK Platform binary", "Qt", "Unity", "UnityPlayer", "Microsoft Edge WebView2", "msedgewebview2", "Application",
    };

    public static string FriendlyName(string exePath)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(exePath);
            foreach (var candidate in new[] { info.FileDescription, info.ProductName })
            {
                var name = candidate?.Trim();
                if (!string.IsNullOrEmpty(name) && !GenericNames.Contains(name)) return name;
            }
        }
        catch { }
        // e.g. "GitHubDesktop.exe" -> "GitHubDesktop"
        return Path.GetFileNameWithoutExtension(exePath);
    }

    private static ImageSource? IconOf(string? exe)
    {
        if (exe == null || !File.Exists(exe)) return null;
        try
        {
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(exe);
            if (icon == null) return null;
            var src = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty,
                BitmapSizeOptions.FromWidthAndHeight(24, 24));
            src.Freeze(); // so the UI thread can use it
            return src;
        }
        catch { return null; }
    }

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr h);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(IntPtr h, uint flags, StringBuilder buf, ref uint size);

    private static string? ImagePath(int pid)
    {
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            uint size = (uint)sb.Capacity;
            return QueryFullProcessImageNameW(h, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }
}
