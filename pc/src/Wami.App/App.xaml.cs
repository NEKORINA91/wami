using System;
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

    private Mutex? _single;
    private WinForms.NotifyIcon? _tray;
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

        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("Open WAMI", null, (_, _) => ShowWindow());
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Normal", null, (_, _) => SetMode(Mode.Off));
        menu.Items.Add("Stream mode", null, (_, _) => SetMode(Mode.Stream));
        menu.Items.Add("Call mode", null, (_, _) => SetMode(Mode.Call));
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Lock dashboard", null, (_, _) => LockNow());
        menu.Items.Add("Emergency stop (turn WAMI fully off)", null, (_, _) => EmergencyStop());
        menu.Items.Add("Exit tray icon (the engine keeps watching)", null, (_, _) => ExitApp());

        _tray = new WinForms.NotifyIcon
        {
            Icon = TrayIcon.Create(),
            Text = "WAMI - Who Ate My Internet",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.DoubleClick += (_, _) => ShowWindow();

        if (!e.Args.Contains("--tray")) ShowWindow();
        else TrimMemory();
    }

    public void ShowWindow()
    {
        if (_window == null)
        {
            _window = new MainWindow();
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

    private async void SetMode(Mode mode)
    {
        if (!Engine.Unlocked) { ShowWindow(); return; }
        var r = await Engine.SendAsync(Cmd.SetMode, "mode", mode.ToString().ToLowerInvariant());
        if (!r.Ok)
        {
            if (!Engine.Unlocked) ShowWindow();
            else Notify("WAMI", r.Error ?? "Couldn't change mode.");
            return;
        }
        Notify("WAMI", mode switch
        {
            Mode.Stream => "Stream mode on - only your allowed apps get the internet.",
            Mode.Call => "Call mode on - only your call apps get the internet.",
            _ => "Back to normal - everything unblocked.",
        });
    }

    private async void LockNow()
    {
        if (Engine.Unlocked) await Engine.SendAsync(Cmd.Lock);
        Engine.Token = null;
        _window?.ShowLock();
    }

    /// <summary>
    /// Runs panic.ps1 as admin. It doesn't need the engine or the PIN on purpose:
    /// it must work even if WAMI itself is broken.
    /// </summary>
    private void EmergencyStop()
    {
        var script = System.IO.Path.GetFullPath(System.IO.Path.Combine(AppContext.BaseDirectory, "..", "panic.ps1"));
        if (!System.IO.File.Exists(script))
        {
            MessageBox.Show("panic.ps1 not found next to WAMI.\nRun pc\\scripts\\PANIC.cmd from the repo instead.", "WAMI");
            return;
        }
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powershell.exe",
                $"-NoProfile -ExecutionPolicy Bypass -File \"{script}\"")
            {
                UseShellExecute = true,
                Verb = "runas", // Windows asks "allow admin?" - click Yes
            });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // You clicked "No" on the admin prompt - nothing happens.
        }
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

/// <summary>Draws the tray icon in code so there's no .ico file to keep around.</summary>
internal static class TrayIcon
{
    public static Icon Create()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.Clear(System.Drawing.Color.Transparent);
            using var bg = new SolidBrush(System.Drawing.Color.FromArgb(0, 120, 212));
            g.FillEllipse(bg, 1, 1, 30, 30);
            using var font = new Font("Segoe UI", 15, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel);
            using var fg = new SolidBrush(System.Drawing.Color.White);
            var size = g.MeasureString("W", font);
            g.DrawString("W", font, fg, (32 - size.Width) / 2, (32 - size.Height) / 2);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }
}
