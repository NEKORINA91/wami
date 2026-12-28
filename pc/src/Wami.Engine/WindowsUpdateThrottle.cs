using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;

namespace Wami.Engine;

/// <summary>
/// "Windows stuff gets slower, not blocked." While Stream/Call mode is on, this caps
/// Windows Update / Store downloads using Windows' own Delivery Optimization limits,
/// and turns off peer-to-peer *uploading* of updates to other PCs. The old values are
/// saved first and put back when the mode ends (or on the next engine start after a crash).
/// </summary>
public sealed class WindowsUpdateThrottle
{
    private const string KeyPath = @"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization";
    private const string BackupKey = "doBackup";

    /// <summary>
    /// Marker file that exists only while WAMI's caps are in place. The emergency stop and the
    /// uninstaller check it, so they only remove Windows Update policy values that WAMI set.
    /// </summary>
    private static string Flag => Path.Combine(Paths.DataDir, "wu-capped.flag");
    private static readonly string[] Values =
    {
        "DOMaxBackgroundDownloadBandwidth",  // KB/s
        "DOMaxForegroundDownloadBandwidth",  // KB/s
        "DODownloadMode",                    // 0 = HTTP only, no sharing with other PCs
    };

    private readonly Store _store;
    private readonly ILogger _log;

    public bool Active => _store.Get(BackupKey) != null;

    public WindowsUpdateThrottle(Store store, ILogger log)
    {
        _store = store;
        _log = log;
    }

    public void Apply(int capKBps)
    {
        if (capKBps <= 0 || Active) return;
        try
        {
            using var key = Registry.LocalMachine.CreateSubKey(KeyPath, writable: true);
            var backup = Values.ToDictionary(v => v, v => key.GetValue(v) is int i ? (int?)i : null);
            _store.Set(BackupKey, JsonSerializer.Serialize(backup));

            key.SetValue("DOMaxBackgroundDownloadBandwidth", capKBps, RegistryValueKind.DWord);
            key.SetValue("DOMaxForegroundDownloadBandwidth", Math.Max(capKBps * 4, capKBps), RegistryValueKind.DWord);
            key.SetValue("DODownloadMode", 0, RegistryValueKind.DWord);
            try { File.WriteAllText(Flag, "WAMI capped Windows Update. Removed when the cap is lifted."); } catch { }
            RestartDeliveryOptimization();
            _log.LogInformation("Windows Update capped at {Cap} KB/s", capKBps);
        }
        catch (Exception ex) { _log.LogWarning(ex, "Could not cap Windows Update"); }
    }

    public void Restore()
    {
        var json = _store.Get(BackupKey);
        if (json == null)
        {
            // No backup but the marker exists = WAMI's caps are still set and the backup was lost
            // (e.g. the database was damaged). Remove WAMI's values so Windows Update is normal again.
            if (File.Exists(Flag)) RemoveOwnValues();
            return;
        }
        try
        {
            var backup = JsonSerializer.Deserialize<Dictionary<string, int?>>(json) ?? new();
            using var key = Registry.LocalMachine.CreateSubKey(KeyPath, writable: true);
            foreach (var v in Values)
            {
                if (backup.TryGetValue(v, out var old) && old is int i) key.SetValue(v, i, RegistryValueKind.DWord);
                else key.DeleteValue(v, throwOnMissingValue: false);
            }
            RestartDeliveryOptimization();
            _log.LogInformation("Windows Update limits restored");
        }
        catch (Exception ex) { _log.LogWarning(ex, "Could not restore Windows Update limits"); }
        finally
        {
            _store.Set(BackupKey, null);
            try { File.Delete(Flag); } catch { }
        }
    }

    /// <summary>Removes the three values WAMI sets (used only when the backup is gone).</summary>
    public static void RemoveOwnValues()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(KeyPath, writable: true);
            if (key != null)
                foreach (var v in Values) key.DeleteValue(v, throwOnMissingValue: false);
            RestartDeliveryOptimization();
        }
        catch { }
        try { File.Delete(Flag); } catch { }
    }

    /// <summary>
    /// Restarting the Delivery Optimization service makes it read the new limits now.
    /// Side effect (a good one here): a big update download in progress pauses and
    /// resumes later at the capped speed.
    /// </summary>
    private static void RestartDeliveryOptimization()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("sc.exe", "stop DoSvc")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
            });
            p?.WaitForExit(5000);
        }
        catch { }
    }
}
