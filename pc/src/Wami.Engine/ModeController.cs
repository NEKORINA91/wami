using Wami.Shared;

namespace Wami.Engine;

/// <summary>
/// Profiles (Stream, Call, Gaming, your own...) and per-app Pause.
///
///  - Apps on the active profile's allow list (OBS, Chrome, your games...) keep full speed.
///  - Windows' own parts (anything in C:\Windows, Defender) are never blocked, because that
///    can break Wi-Fi, DNS or sign-in. Instead Windows Update gets capped (slower, not stopped).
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

    public static bool IsProtected(string path) =>
        path.StartsWith(WinDir, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(OwnDir, StringComparison.OrdinalIgnoreCase)
        || path.Contains(@"\Windows Defender\", StringComparison.OrdinalIgnoreCase);

    private void SafeBlock(string path)
    {
        try { Firewall.Block(path, Path.GetFileName(path)); }
        catch (Exception ex) { _log.LogWarning(ex, "Could not block {Path}", path); }
    }

    private void SafeUnblock(string path)
    {
        try { Firewall.Unblock(path); }
        catch (Exception ex) { _log.LogWarning(ex, "Could not unblock {Path}", path); }
    }
}
