using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace Wami.App;

/// <summary>Follows the Windows light/dark app setting, live.</summary>
internal static class Theme
{
    public static bool IsDark { get; private set; } = true;

    public static void Init()
    {
        Apply();
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category == UserPreferenceCategory.General)
                Application.Current?.Dispatcher.BeginInvoke(new Action(Apply));
        };
    }

    public static void Apply()
    {
        var light = false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            light = key?.GetValue("AppsUseLightTheme") is int v && v == 1;
        }
        catch { /* keep dark */ }

        if (Application.Current == null) return;
        IsDark = !light;

        var dict = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/WAMI;component/Themes/{(light ? "Light" : "Dark")}.xaml"),
        };
        var merged = Application.Current.Resources.MergedDictionaries;
        if (merged.Count > 0) merged[0] = dict;
        else merged.Add(dict);

        foreach (Window w in Application.Current.Windows) TitleBar(w);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

    /// <summary>Makes the window's title bar match the theme (Windows 11 / late Windows 10).</summary>
    public static void TitleBar(Window w)
    {
        var handle = new WindowInteropHelper(w).Handle;
        if (handle == IntPtr.Zero) return;
        var on = IsDark ? 1 : 0;
        try { DwmSetWindowAttribute(handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, sizeof(int)); } catch { }
    }
}
