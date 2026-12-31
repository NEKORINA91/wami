using Wami.Shared;

namespace Wami.Engine;

/// <summary>
/// Profiles (Stream, Call, Gaming, your own...) and per-app Pause.
///
///  - Apps on the active profile's allow list (OBS, Chrome, your games...) keep full speed.
///  - Windows' own parts (C:\Windows, Defender) and VPN apps (Cloudflare WARP, WireGuard...) are
///    never blocked, because that can break Wi-Fi, DNS, sign-in - or, for a VPN that's on, the
///    whole internet. Instead Windows Update gets capped (slower, not stopped).
///  - Any other app that uses the internet while the mode is on gets blocked until the mode
///    ends or the PC restarts.
///  - Pause: block one app by hand, until you unpause it or restart.
/// </summary>
public sealed class ModeController
{
    public sealed record SampleApp(string Key, string Name, string? Path, long Down, long Up, IReadOnlySet<int> Pids);

    private readonly object _lock = new();
    private readonly WindowsUpdateThrottle _wu;
    private readonly ILogger<ModeController> _log;
    private readonly HashSet<string> _modeBlocked = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _paused = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _lastKill = new(StringComparer.OrdinalIgnoreCase);
    private WamiSettings _settings;

    private static readonly string WinDir =
        Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";
    private static readonly string OwnDir =
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..")).TrimEnd('\\') + "\\";

    // Audit M-8: folders inside C:\Windows that normal users can write to. A program started from
    // one of these is NOT treated as part of Windows (otherwise anything could hide there).
    private static readonly string[] UserWritableWinDirs =
    {
        @"Temp\", @"Tasks\", @"tracing\", @"debug\", @"Registration\CRMLog\",
        @"System32\Tasks\", @"System32\spool\", @"System32\com\dmp\", @"System32\Microsoft\Crypto\RSA\MachineKeys\",
        @"SysWOW64\Tasks\", @"SysWOW64\com\dmp\",
    };

    // Exact Defender folders (before v0.6.2 any folder *called* "Windows Defender" counted).
    private static readonly string[] DefenderDirs =
    {
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Defender") + "\\",
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Defender Advanced Threat Protection") + "\\",
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft", "Windows Defender", "Platform") + "\\",
    };

    // VPN apps: blocking one while it's connected cuts the whole internet, so they're never blocked.
    private static readonly string[] VpnExeNames =
    {
        "warp-svc.exe", "Cloudflare WARP.exe", "wireguard.exe", "openvpn.exe", "openvpnserv.exe", "openvpn-gui.exe",
        "tailscaled.exe", "tailscale-ipn.exe", "nordvpn-service.exe", "NordVPN.exe", "nordsec-threatprotection.exe",
        "ProtonVPN.exe", "ProtonVPN.Service.exe", "ProtonVPN.WireGuardService.exe", "expressvpnd.exe", "ExpressVPN.exe",
        "mullvad-daemon.exe", "Mullvad VPN.exe", "Surfshark.Service.exe", "Surfshark.exe", "WindscribeService.exe",
        "Windscribe.exe", "pia-service.exe", "pia-client.exe", "zerotier-one_x64.exe", "hsscp.exe", "vpnagent.exe",
        "vpnui.exe", "FortiClient.exe", "fortitray.exe", "PanGPS.exe", "PanGPA.exe", "TunnelBear.exe", "TunnelBear.Maintenance.exe",
    };
    private static readonly string[] VpnFolderHints =
    {
        @"\Cloudflare\Cloudflare WARP\", @"\WireGuard\", @"\OpenVPN\", @"\Tailscale\", @"\NordVPN\", @"\Proton\VPN\",
        @"\ProtonVPN\", @"\ExpressVPN\", @"\Mullvad VPN\", @"\Surfshark\", @"\Windscribe\", @"\Private Internet Access\",
        @"\ZeroTier\", @"\Cisco AnyConnect", @"\Cisco Secure Client\", @"\Fortinet\FortiClient\", @"\Palo Alto Networks\GlobalProtect\",
    };

    /// <summary>The active profile, or null for Normal (nothing blocked by a profile).</summary>
    public Profile? Active { get; private set; }

    public ModeController(Store store, ILogger<ModeController> log)
    {
        _log = log;
        _wu = new WindowsUpdateThrottle(store, log);
        _settings = store.LoadSettings();
    }

    /// <summary>Called once at engine start: every start is a clean slate.</summary>
    public void Startup()
    {
        try { Firewall.RemoveAll(); } catch (Exception ex) { _log.LogWarning(ex, "Firewall cleanup failed"); }
        _wu.Restore();
    }

    public void Shutdown()
    {
        lock (_lock)
        {
            try { Firewall.RemoveAll(); } catch { }
            _wu.Restore();
            _modeBlocked.Clear();
            _paused.Clear();
            Active = null;
        }
    }

    public void UpdateSettings(WamiSettings s)
    {
        lock (_lock)
        {
            _settings = s;
            // The active profile may have been edited (use the new copy) or deleted (go back to Normal).
            if (Active != null)
            {
                var updated = s.Find(Active.Id);
                if (updated == null) { SetProfileLocked(null); return; }
                Active = updated;
            }
            // Re-check apps already blocked: if you just added one to the allow list, free it.
            foreach (var path in _modeBlocked.ToList())
            {
                if (IsAllowed(path))
                {
                    _modeBlocked.Remove(path);
                    if (!_paused.Contains(path)) SafeUnblock(path);
                }
            }
        }
    }

    /// <summary>Switch to a profile by id, or to Normal with null. Returns an error message or null.</summary>
    public string? SetProfile(string? id)
    {
        lock (_lock)
        {
            if (id != null && _settings.Find(id) == null) return "That profile doesn't exist any more.";
            SetProfileLocked(id);
            return null;
        }
    }

    private void SetProfileLocked(string? id)
    {
        if (id == Active?.Id) return;

        foreach (var path in _modeBlocked)
            if (!_paused.Contains(path)) SafeUnblock(path);
        _modeBlocked.Clear();

        Active = _settings.Find(id);
        if (Active == null) _wu.Restore();
        else _wu.Apply(_settings.WindowsUpdateCapKBps);

        _log.LogInformation("Profile: {Profile}", Active?.Name ?? "Normal");
    }

    public string? Pause(string path, IReadOnlySet<int> pids)
    {
        if (IsVpn(path)) return "That's a VPN - pausing it while it's connected would cut your whole internet.";
        if (IsProtected(path)) return "That's part of Windows - pausing it could cut your whole connection.";
        lock (_lock)
        {
            if (!_paused.Add(path)) return null;
            if (!_modeBlocked.Contains(path)) SafeBlock(path);
        }
        TcpKiller.KillConnections(pids);
        return null;
    }

    public void Unpause(string path)
    {
        lock (_lock)
        {
            if (!_paused.Remove(path)) return;
            if (!_modeBlocked.Contains(path)) SafeUnblock(path);
        }
    }

    public (List<string> ModeBlocked, List<string> Paused, bool WindowsSlowed) Snapshot()
    {
        lock (_lock) return (_modeBlocked.ToList(), _paused.ToList(), _wu.Active);
    }

    public bool IsBlocked(string? path)
    {
        if (path == null) return false;
        lock (_lock) return _modeBlocked.Contains(path) || _paused.Contains(path);
    }

    /// <summary>Called every second with the apps that used the internet in that second.</summary>
    public void OnSample(IEnumerable<SampleApp> apps)
    {
        var toKill = new HashSet<int>();
        lock (_lock)
        {
            var now = DateTime.UtcNow;
            foreach (var app in apps)
            {
                if (app.Path == null || app.Down + app.Up == 0) continue;

                var blocked = _modeBlocked.Contains(app.Path) || _paused.Contains(app.Path);
                if (!blocked && Active != null && !IsAllowed(app.Path) && !IsProtected(app.Path))
                {
                    _modeBlocked.Add(app.Path);
                    SafeBlock(app.Path);
                    blocked = true;
                    _log.LogInformation("{Profile} profile blocked {App}", Active.Name, app.Name);
                }

                // Still moving data after being blocked = an old connection; cut it (at most every 5 s).
                if (blocked && (!_lastKill.TryGetValue(app.Path, out var last) || now - last > TimeSpan.FromSeconds(5)))
                {
                    _lastKill[app.Path] = now;
                    toKill.UnionWith(app.Pids);
                }
            }
        }
        if (toKill.Count > 0)
        {
            try { TcpKiller.KillConnections(toKill); } catch (Exception ex) { _log.LogDebug(ex, "TCP kill failed"); }
        }
    }

    /// <summary>
    /// Every ~15 s: make sure each app WAMI says is blocked really has its firewall rules. If another
    /// program (some VPNs and security tools reset the firewall) removed them, add them back; if that
    /// fails, stop showing the app as blocked, so the "Blocked right now" strip never lies.
    /// </summary>
    public void Verify()
    {
        lock (_lock)
        {
            foreach (var path in _modeBlocked.Concat(_paused).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
            {
                bool present;
                try { present = Firewall.HasRules(path); }
                catch (Exception ex) { _log.LogDebug(ex, "Rule check failed for {Path}", path); continue; }
                if (present) continue;

                _log.LogWarning("The block for {Path} was missing (another program may have changed the firewall) - adding it again", path);
                SafeBlock(path);
                bool back;
                try { back = Firewall.HasRules(path); } catch { back = false; }
                if (!back)
                {
                    _log.LogWarning("Could not keep {Path} blocked - no longer showing it as blocked", path);
                    _modeBlocked.Remove(path);
                    _paused.Remove(path);
                }
            }
        }
    }

    private bool IsAllowed(string path)
    {
        var list = Active?.Allow;
        if (list == null) return true;
        var file = Path.GetFileName(path);
        foreach (var raw in list)
        {
            var entry = raw.Trim();
            if (entry.Length == 0) continue;
            if (entry.Contains('\\'))
            {
                if (path.StartsWith(entry.TrimEnd('*'), StringComparison.OrdinalIgnoreCase)) return true;
            }
            else if (string.Equals(file, entry, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>Never blocked: Windows' own parts, Defender, WAMI itself and VPN apps.</summary>
    public static bool IsProtected(string path)
    {
        if (path.StartsWith(OwnDir, StringComparison.OrdinalIgnoreCase)) return true;
        if (IsVpn(path)) return true;
        foreach (var d in DefenderDirs)
            if (path.StartsWith(d, StringComparison.OrdinalIgnoreCase)) return true;
        if (!path.StartsWith(WinDir, StringComparison.OrdinalIgnoreCase)) return false;
        var rest = path.Substring(WinDir.Length);
        foreach (var w in UserWritableWinDirs)
            if (rest.StartsWith(w, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    public static bool IsVpn(string path)
    {
        var file = Path.GetFileName(path);
        foreach (var n in VpnExeNames)
            if (string.Equals(file, n, StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var h in VpnFolderHints)
            if (path.Contains(h, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private void SafeBlock(string path)
    {
        try { Firewall.Block(path); }
        catch (Exception ex) { _log.LogWarning(ex, "Could not block {Path}", path); }
    }

    private void SafeUnblock(string path)
    {
        try { Firewall.Unblock(path); }
        catch (Exception ex) { _log.LogWarning(ex, "Could not unblock {Path}", path); }
    }
}
