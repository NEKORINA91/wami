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

    /// <summary>
    /// Audit L-4: the backup keeps each old value exactly as it was (its type and data), not just
    /// whole numbers, so restoring never changes or drops a setting WAMI didn't make.
    /// Audit L-5: it also remembers whether the policy key existed; if WAMI created it, WAMI
    /// deletes it again once it's empty, leaving no trace.
    /// </summary>
    private sealed class Backup
    {
        public bool KeyExisted { get; set; } = true;
        public Dictionary<string, SavedValue?> Values { get; set; } = new();
    }

    private sealed class SavedValue
    {
        public RegistryValueKind Kind { get; set; }
        public long? Number { get; set; }
        public string? Text { get; set; }
    }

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
            bool existed;
            using (var probe = Registry.LocalMachine.OpenSubKey(KeyPath)) existed = probe != null;
            using var key = Registry.LocalMachine.CreateSubKey(KeyPath, writable: true);
            var backup = new Backup { KeyExisted = existed };
            foreach (var v in Values) backup.Values[v] = Save(key, v);
            _store.Set(BackupKey, JsonSerializer.Serialize(backup));

            // A value of an unusual type is left alone (WAMI couldn't put it back exactly).
            void Set(string name, int value)
            {
                if (backup.Values.TryGetValue(name, out var old) && old is { Kind: RegistryValueKind.Unknown }) return;
                key.SetValue(name, value, RegistryValueKind.DWord);
            }
            Set("DOMaxBackgroundDownloadBandwidth", capKBps);
            Set("DOMaxForegroundDownloadBandwidth", Math.Max(capKBps * 4, capKBps));
            Set("DODownloadMode", 0);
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
            var backup = ReadBackup(json);
            using (var key = Registry.LocalMachine.CreateSubKey(KeyPath, writable: true))
            {
                foreach (var v in Values)
                {
                    if (backup.Values.TryGetValue(v, out var old) && old != null) Put(key, v, old);
                    else key.DeleteValue(v, throwOnMissingValue: false);
                }
            }
            if (!backup.KeyExisted) DeleteKeyIfEmpty();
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
            using (var key = Registry.LocalMachine.OpenSubKey(KeyPath, writable: true))
                if (key != null)
                    foreach (var v in Values) key.DeleteValue(v, throwOnMissingValue: false);
            DeleteKeyIfEmpty();
            RestartDeliveryOptimization();
        }
        catch { }
        try { File.Delete(Flag); } catch { }
    }

    /// <summary>Deletes the Delivery Optimization policy key only if nothing at all is left in it.</summary>
    private static void DeleteKeyIfEmpty()
    {
        try
        {
            using (var key = Registry.LocalMachine.OpenSubKey(KeyPath))
                if (key == null || key.ValueCount > 0 || key.SubKeyCount > 0) return;
            Registry.LocalMachine.DeleteSubKey(KeyPath, throwOnMissingSubKey: false);
        }
        catch { }
    }

    private static SavedValue? Save(RegistryKey key, string name)
    {
        var data = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (data == null) return null;
        var kind = key.GetValueKind(name);
        return kind switch
        {
            RegistryValueKind.DWord => new SavedValue { Kind = kind, Number = (int)data },
            RegistryValueKind.QWord => new SavedValue { Kind = kind, Number = (long)data },
            RegistryValueKind.String or RegistryValueKind.ExpandString => new SavedValue { Kind = kind, Text = (string)data },
            _ => new SavedValue { Kind = RegistryValueKind.Unknown }, // odd type: leave it exactly as it is
        };
    }

    private static void Put(RegistryKey key, string name, SavedValue v)
    {
        switch (v.Kind)
        {
            case RegistryValueKind.DWord when v.Number is long n: key.SetValue(name, (int)n, RegistryValueKind.DWord); break;
            case RegistryValueKind.QWord when v.Number is long n: key.SetValue(name, n, RegistryValueKind.QWord); break;
            case RegistryValueKind.String or RegistryValueKind.ExpandString when v.Text != null: key.SetValue(name, v.Text, v.Kind); break;
            default: break; // unknown type: WAMI never wrote over it in a way it can't undo, so leave it
        }
    }

    /// <summary>Reads a backup, including the older v0.5-v0.7 format (name -> whole number or null).</summary>
    private static Backup ReadBackup(string json)
    {
        try
        {
            var b = JsonSerializer.Deserialize<Backup>(json);
            if (b != null && b.Values.Count > 0) return b;
        }
        catch (JsonException) { }
        var old = JsonSerializer.Deserialize<Dictionary<string, int?>>(json) ?? new();
        return new Backup
        {
            KeyExisted = true, // unknown in the old format: keep the key, to be safe
            Values = old.ToDictionary(kv => kv.Key,
                kv => kv.Value is int i ? new SavedValue { Kind = RegistryValueKind.DWord, Number = i } : null),
        };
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
