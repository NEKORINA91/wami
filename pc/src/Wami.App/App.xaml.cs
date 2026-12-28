using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using Wami.Shared;
using WinForms = System.Windows.Forms;

namespace Wami.App;

/// <summary>
/// Lives in the system tray. The dashboard window is created when you open it and thrown
/// away when you close it, so while you stream/game the app is just a tray icon.
/// </summary>
public partial class App : Application
{
    public static EngineClient Engine { get; } = new();
    public static bool Exiting { get; private set; }

    /// <summary>Last profiles / live state seen (kept by the dashboard, used by the tray menu).</summary>
    public static List<Profile> KnownProfiles { get; set; } = new();
    public static string? ActiveProfile { get; set; }

    private Mutex? _single;
    private WinForms.NotifyIcon? _tray;
    private WinForms.ContextMenuStrip? _menu;
    private MainWindow? _window;

    protected override void OnStartup(StartupEventArgs e)
    {
        _single = new Mutex(true, @"Local\WAMI-App", out var first);
        if (!first)
        {
            MessageBox.Show("WAMI is already running - look for it in the system tray.", "WAMI");
            Shutdown();
            return;
        }

        base.OnStartup(e);
        Theme.Init();

        _menu = new WinForms.ContextMenuStrip();
        _menu.Opening += (_, _) => BuildMenu();
        BuildMenu();

        _tray = new WinForms.NotifyIcon
        {
            Icon = LoadIcon(),
            Text = "WAMI - Who Ate My Internet",
            ContextMenuStrip = _menu,
            Visible = true,
        };
        _tray.DoubleClick += (_, _) => ShowWindow();

        if (!e.Args.Contains("--tray")) ShowWindow();
        else TrimMemory();
    }

    private static Icon LoadIcon()
    {
        try
        {
            var res = GetResourceStream(new Uri("pack://application:,,,/WAMI;component/Assets/wami.ico"));
            if (res != null) using (res.Stream) return new Icon(res.Stream, 32, 32);
        }
        catch { }
        return SystemIcons.Application;
    }

    /// <summary>Rebuilt every time the menu opens, so it always lists your current profiles.</summary>
    private void BuildMenu()
    {
        if (_menu == null) return;
        _menu.Items.Clear();

        var status = Engine.Unlocked
            ? "WAMI · " + (KnownProfiles.FirstOrDefault(p => p.Id == ActiveProfile)?.Name is string n ? n + " on" : "Normal")
            : "WAMI · locked";
        _menu.Items.Add(new WinForms.ToolStripMenuItem(status) { Enabled = false });
        _menu.Items.Add("Open WAMI", null, (_, _) => ShowWindow());
        _menu.Items.Add(new WinForms.ToolStripSeparator());

        if (Engine.Unlocked && KnownProfiles.Count > 0)
        {
            _menu.Items.Add(new WinForms.ToolStripMenuItem("Normal", null, (_, _) => SetProfile(null)) { Checked = ActiveProfile == null });
            foreach (var p in KnownProfiles)
            {
                var id = p.Id;
                _menu.Items.Add(new WinForms.ToolStripMenuItem(p.Name, null, (_, _) => SetProfile(id)) { Checked = ActiveProfile == id });
            }
        }
        else
        {
            _menu.Items.Add("Profiles... (unlock to switch)", null, (_, _) => ShowWindow());
        }

        _menu.Items.Add(new WinForms.ToolStripSeparator());
        _menu.Items.Add("Lock dashboard", null, (_, _) => LockNow());
        _menu.Items.Add("Quit WAMI completely", null, (_, _) => QuitCompletely());
        _menu.Items.Add(new WinForms.ToolStripSeparator());
        _menu.Items.Add("Emergency stop (if something's broken)", null, (_, _) => EmergencyStop());
        _menu.Items.Add("Hide tray icon (WAMI keeps watching)", null, (_, _) => ExitApp());
    }

    public void ShowWindow()
    {
        if (_window == null)
        {
            _window = new MainWindow();
            if (_window.Icon == null)
            {
                try { _window.Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/WAMI;component/Assets/wami.ico")); }
                catch { }
            }
            _window.Closed += (_, _) =>
            {
                _window = null;
                TrimMemory(); // give the dashboard's memory back to Windows
            };
        }
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    public void Notify(string title, string text) =>
        _tray?.ShowBalloonTip(6000, title, text, WinForms.ToolTipIcon.Info);

    private async void SetProfile(string? id)
    {
        if (!Engine.Unlocked) { ShowWindow(); return; }
        var r = await Engine.SendAsync(Cmd.SetMode, "profile", id ?? "off");
        if (!r.Ok)
        {
            if (!Engine.Unlocked) ShowWindow();
            else Notify("WAMI", r.Error ?? "Couldn't switch profile.");
            return;
        }
        ActiveProfile = id;
        var name = KnownProfiles.FirstOrDefault(p => p.Id == id)?.Name;
        Notify("WAMI", name == null ? "Back to normal - everything allowed." : $"{name} is on - only its apps get the internet.");
    }

    private async void LockNow()
    {
        if (Engine.Unlocked) await Engine.SendAsync(Cmd.Lock);
        Engine.Token = null;
        _window?.ShowLock();
    }

    /// <summary>
    /// The normal way to switch WAMI off: needs the PIN (an unlocked dashboard), lifts every block,
    /// stops the engine until it's started again (opening WAMI starts it, or the next boot).
    /// </summary>
    public async void QuitCompletely()
    {
        if (!Engine.Unlocked)
        {
            ShowWindow();
            MessageBox.Show("Unlock WAMI with your PIN first, then choose Quit again.", "WAMI");
            return;
        }
        var ok = MessageBox.Show(
            "Quit WAMI completely?\n\nAll blocks are lifted and WAMI stops watching. It starts again when you open WAMI and type your PIN, or when you restart the PC.",
            "WAMI", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (ok != MessageBoxResult.OK) return;

        var r = await Engine.SendAsync(Cmd.Shutdown);
        if (!r.Ok) { MessageBox.Show(r.Error ?? "Couldn't quit.", "WAMI"); return; }
        Notify("WAMI is off", "Everything is unblocked. Open WAMI and type your PIN to start it again.");
        await System.Threading.Tasks.Task.Delay(1500);
        ExitApp();
    }

    /// <summary>Starts the engine service again (Windows asks for admin). Also re-enables it after an Emergency stop.</summary>
    public static bool StartEngine()
    {
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
                "/c sc.exe config WAMI start= auto >nul & sc.exe start WAMI >nul")
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden,
            });
            p?.WaitForExit(15000);
            return true;
        }
        catch (System.ComponentModel.Win32Exception) { return false; } // "No" on the admin prompt
    }

    /// <summary>
    /// Runs panic.ps1 as admin. It doesn't need the engine or the PIN on purpose:
    /// it must work even if WAMI itself is broken.
    /// </summary>
    private void EmergencyStop()
    {
        // WAMI's own engine program does the emergency stop (no PowerShell, time limits everywhere).
        var engine = System.IO.Path.GetFullPath(System.IO.Path.Combine(AppContext.BaseDirectory, "..", "Engine", "WamiEngine.exe"));
        var script = System.IO.Path.GetFullPath(System.IO.Path.Combine(AppContext.BaseDirectory, "..", "panic.ps1"));
        System.Diagnostics.ProcessStartInfo psi;
        if (System.IO.File.Exists(engine))
            psi = new System.Diagnostics.ProcessStartInfo(engine, "--emergency-stop");
        else if (System.IO.File.Exists(script))
            psi = new System.Diagnostics.ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -File \"{script}\"");
        else
        {
            MessageBox.Show("WAMI's emergency stop wasn't found.\nUse Start menu > WAMI Emergency Stop, or pc\\scripts\\PANIC.cmd from the repo.", "WAMI");
            return;
        }
        psi.UseShellExecute = true;
        psi.Verb = "runas"; // Windows asks "allow admin?" - click Yes
        try { System.Diagnostics.Process.Start(psi); }
        catch (System.ComponentModel.Win32Exception) { /* "No" on the admin prompt - nothing happens */ }
    }

    private void ExitApp()
    {
        Exiting = true;
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
        _window?.Close();
        Engine.Dispose();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        _single?.Dispose();
        base.OnExit(e);
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr min, IntPtr max);

    /// <summary>Free unused memory and hand it back to Windows (what Task Manager shows drops).</summary>
    public static void TrimMemory()
    {
        try
        {
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect();
            SetProcessWorkingSetSize(GetCurrentProcess(), (IntPtr)(-1), (IntPtr)(-1));
        }
        catch { }
    }
}
