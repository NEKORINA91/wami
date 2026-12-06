using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace Wami.App;

/// <summary>
/// Snowy night (dark) / sakura day (light).
/// Default: follow the Windows light/dark setting. The sun/moon button picks one and remembers it
/// for this Windows user (HKCU\Software\WAMI\Theme = system | night | day; removed on uninstall).
/// </summary>
internal static class Theme
{
    private const string KeyPath = @"Software\WAMI";

    public static bool IsDark { get; private set; } = true;

    /// <summary>"system", "night" or "day".</summary>
    public static string Preference { get; private set; } = "system";

    public static void Init()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
            if (key?.GetValue("Theme") is string p && (p == "night" || p == "day")) Preference = p;
        }
        catch { }

        Apply();
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category == UserPreferenceCategory.General && Preference == "system")
                Application.Current?.Dispatcher.BeginInvoke(new Action(Apply));
        };
    }

    /// <summary>The sun/moon button: switch to the other look and remember it.</summary>
    public static void Toggle()
    {
        Preference = IsDark ? "day" : "night";
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(KeyPath);
            key.SetValue("Theme", Preference);
        }
        catch { }
        Apply();
    }

    private static bool WindowsUsesLight()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 1;
        }
        catch { return false; }
    }

    public static void Apply()
    {
        if (Application.Current == null) return;
        var light = Preference switch
        {
            "day" => true,
            "night" => false,
            _ => WindowsUsesLight(),
        };
        IsDark = !light;

        var dict = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/WAMI;component/Themes/{(light ? "Light" : "Dark")}.xaml"),
        };
        var merged = Application.Current.Resources.MergedDictionaries;
        if (merged.Count > 0) merged[0] = dict;
        else merged.Add(dict);

        foreach (Window w in Application.Current.Windows) TitleBar(w);
        Changed?.Invoke();
    }

    /// <summary>Raised after the look changes (windows update their sun/moon icon).</summary>
    public static event Action? Changed;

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
