using System.Diagnostics;
using Microsoft.Win32;

namespace Wami.Engine;

/// <summary>
/// Emergency stop and uninstall cleanup, built into WamiEngine.exe (audit M-4/M-5):
///   WamiEngine.exe --emergency-stop   (Start menu / desktop "WAMI Emergency Stop", tray, PANIC.cmd)
///   WamiEngine.exe --cleanup          (run by the uninstaller)
///
/// No PowerShell needed, and nothing can hang: every step has a time limit, and a stuck engine
/// is force-closed. Each step runs even if an earlier one failed. Neither mode opens the database
/// or the data folder, so they also work when WAMI itself is broken.
/// </summary>
public static class Maintenance
{
    private const int StopTimeoutSeconds = 15;

    public static int EmergencyStop(bool pause)
    {
        Say("=== WAMI EMERGENCY STOP ===", ConsoleColor.Red);
        Step("Closing the WAMI app", () => KillAll("WAMI"));
        Step("Turning the engine off for good (stays off after restarts)", () => Run("sc.exe", "config WAMI start= disabled", 10));
        Step("Stopping the engine", StopEngine);
        Step("Stopping WAMI's traffic counter", () => Run("logman.exe", "stop WAMI-Net -ets", 10));
        Step("Removing every WAMI firewall block", Firewall.RemoveAll);
        Step("Removing WAMI's Windows Update speed caps", RemoveWindowsUpdateCaps);

        Say("\nWAMI is fully OFF. Nothing is blocked. It stays off after restarts.", ConsoleColor.Green);
        Say("Your history is kept. To turn WAMI back on: open WAMI and press \"Turn WAMI back on\", or run the installer again.");
        if (pause && Environment.UserInteractive && !Console.IsInputRedirected)
        {
            Console.WriteLine("\nPress Enter to close.");
            Console.ReadLine();
        }
        return 0;
    }

    public static int Cleanup()
    {
        Step("Closing the WAMI app", () => KillAll("WAMI"));
        Step("Stopping the engine", StopEngine);
        Step("Removing the engine service", () => Run("sc.exe", "delete WAMI", 10));
        Step("Stopping WAMI's traffic counter", () => Run("logman.exe", "stop WAMI-Net -ets", 10));
        Step("Removing WAMI firewall rules", Firewall.RemoveAll);
        Step("Removing WAMI's Windows Update caps", RemoveWindowsUpdateCaps);
        Step("Removing start-at-sign-in entries", () =>
        {
            DeleteValue(Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Run", "WAMI");
            DeleteValue(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run", "WAMI");
        });
        Step("Removing the theme choice", () => Registry.CurrentUser.DeleteSubKeyTree(@"Software\WAMI", throwOnMissingSubKey: false));
        Step("Removing shortcuts left by the developer install", () =>
        {
            TryDelete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs", "WAMI.lnk"));
            TryDelete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "WAMI Emergency Stop.lnk"));
            TryDelete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "WAMI Emergency Stop.lnk"));
        });
        Step("Deleting WAMI's data", () =>
        {
            var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            DeleteTreeNoFollow(Paths.DataDir);
            foreach (var d in Directory.EnumerateDirectories(programData, "WAMI.untrusted-*"))
                DeleteTreeNoFollow(d);
        });
        return 0;
    }

    // ---------- steps ----------

    private static void StopEngine()
    {
        Run("sc.exe", "stop WAMI", 10); // asks the engine to stop; it lifts its blocks on the way out
        var deadline = DateTime.UtcNow.AddSeconds(StopTimeoutSeconds);
        while (DateTime.UtcNow < deadline && OtherEngines().Any()) Thread.Sleep(500);
        KillAll("WamiEngine"); // still running after 15 s = stuck: force it closed
    }

    private static void RemoveWindowsUpdateCaps()
    {
        // Only if WAMI's marker says the caps are WAMI's (never touch values someone else set).
        if (File.Exists(Path.Combine(Paths.DataDir, "wu-capped.flag")))
            WindowsUpdateThrottle.RemoveOwnValues();
    }

    // ---------- helpers ----------

    private static IEnumerable<Process> OtherEngines() =>
        Process.GetProcessesByName("WamiEngine").Where(p => p.Id != Environment.ProcessId);

    private static void KillAll(string name)
    {
        foreach (var p in Process.GetProcessesByName(name))
        {
            using (p)
            {
                if (p.Id == Environment.ProcessId) continue;
                try { p.Kill(entireProcessTree: true); p.WaitForExit(5000); } catch { }
            }
        }
    }

    /// <summary>Runs a Windows tool with a time limit; a tool that doesn't finish in time is closed.</summary>
    private static void Run(string exe, string args, int timeoutSeconds)
    {
        using var p = Process.Start(new ProcessStartInfo(exe, args)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        });
        if (p == null) return;
        if (!p.WaitForExit(timeoutSeconds * 1000))
        {
            try { p.Kill(); } catch { }
        }
    }

    private static void DeleteValue(RegistryKey root, string path, string name)
    {
        using var key = root.OpenSubKey(path, writable: true);
        key?.DeleteValue(name, throwOnMissingValue: false);
    }

    private static void TryDelete(string file)
    {
        try { if (File.Exists(file)) File.Delete(file); } catch { }
    }

    /// <summary>
    /// Deletes a folder tree WITHOUT following junctions/links inside it: a link is removed as a
    /// link, so nothing outside the folder can ever be deleted by accident.
    /// </summary>
    private static void DeleteTreeNoFollow(string dir)
    {
        var info = new DirectoryInfo(dir);
        if (!info.Exists) return;
        if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) { info.Delete(); return; }

        foreach (var entry in info.EnumerateFileSystemInfos())
        {
            try
            {
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    entry.Delete();                        // a link: remove the link itself only
                else if (entry is DirectoryInfo sub)
                    DeleteTreeNoFollow(sub.FullName);
                else
                {
                    entry.Attributes = FileAttributes.Normal; // clear read-only
                    entry.Delete();
                }
            }
            catch { }
        }
        try { info.Delete(); } catch { }
    }

    private static void Step(string what, Action action)
    {
        Console.Write($"- {what}... ");
        try
        {
            action();
            Say("done", ConsoleColor.Green);
        }
        catch (Exception ex)
        {
            Say($"skipped ({ex.Message})", ConsoleColor.Yellow);
        }
    }

    private static void Say(string text, ConsoleColor? color = null)
    {
        try
        {
            if (color is ConsoleColor c) Console.ForegroundColor = c;
            Console.WriteLine(text);
        }
        catch { }
        finally
        {
            try { Console.ResetColor(); } catch { }
        }
    }
}
