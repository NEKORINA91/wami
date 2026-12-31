using Wami.Shared;

namespace Wami.Engine;

/// <summary>Latest live numbers, shared between the sampler and the pipe.</summary>
public sealed class EngineState
{
    private volatile LiveSnapshot _live = new();
    private volatile IReadOnlyDictionary<string, IReadOnlySet<int>> _pidsByPath =
        new Dictionary<string, IReadOnlySet<int>>();

    public LiveSnapshot Live => _live;

    public void Publish(LiveSnapshot live, IReadOnlyDictionary<string, IReadOnlySet<int>> pidsByPath)
    {
        _live = live;
        _pidsByPath = pidsByPath;
    }

    public IReadOnlySet<int> PidsFor(string path) =>
        _pidsByPath.TryGetValue(path, out var p) ? p : new HashSet<int>();
}

/// <summary>
/// The heartbeat:
///   every 1 s  - read per-app bytes, update live speeds, let Stream/Call mode react
///   every N s  - ping check (default 5 s)
///   every 1 min - save the minute to history
///   every day  - delete history older than KeepDays
/// </summary>
public sealed class Engine : BackgroundService
{
    private readonly Store _store;
    private readonly TrafficMonitor _monitor;
    private readonly ProcessNames _names;
    private readonly Prober _prober;
    private readonly ModeController _modes;
    private readonly EngineState _state;
    private readonly ILogger<Engine> _log;

    private readonly Dictionary<string, (long Down, long Up)> _minute = new();
    private long _currentMinute = NowMinute();
    private DateTime _lastPrune = DateTime.MinValue;
    private long _ticks;

    public Engine(Store store, TrafficMonitor monitor, ProcessNames names, Prober prober,
                  ModeController modes, EngineState state, ILogger<Engine> log)
    {
        _store = store; _monitor = monitor; _names = names; _prober = prober;
        _modes = modes; _state = state; _log = log;
    }

    private static long NowMinute() => DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 60;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (Paths.Notice is string notice) _log.LogWarning("{Notice}", notice);
        if (Store.RecoveryNotice is string db) _log.LogWarning("{Notice}", db);
        _modes.Startup();
        _monitor.Start();

        var probeLoop = ProbeLoop(ct);

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                try { Tick(); }
                catch (Exception ex) { _log.LogError(ex, "Tick failed"); }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            FlushMinute();
            _modes.Shutdown();
            _monitor.Dispose();
            await probeLoop.ContinueWith(_ => { });
        }
    }

    private async Task ProbeLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await _prober.CheckAsync(); }
            catch (Exception ex) { _log.LogDebug(ex, "Probe failed"); }

            var interval = Math.Clamp(_store.LoadSettings().ProbeIntervalSeconds, 2, 300);
            try { await Task.Delay(TimeSpan.FromSeconds(interval), ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    private void Tick()
    {
        // 1. per-app bytes for the last second, grouped by exe
        var raw = _monitor.Drain();
        var apps = new Dictionary<string, (string Name, string? Path, long Down, long Up, HashSet<int> Pids)>();
        foreach (var (pid, (down, up)) in raw)
        {
            var info = _names.Resolve(pid);
            var key = info.Path ?? info.Name;
            if (!apps.TryGetValue(key, out var a)) a = (info.Name, info.Path, 0, 0, new HashSet<int>());
            a.Down += down; a.Up += up; a.Pids.Add(pid);
            apps[key] = a;
        }

        // 2. history (per minute)
        var minute = NowMinute();
        if (minute != _currentMinute) { FlushMinute(); _currentMinute = minute; }
        foreach (var (_, a) in apps)
        {
            _minute.TryGetValue(a.Name, out var m);
            _minute[a.Name] = (m.Down + a.Down, m.Up + a.Up);
        }

        // 3. let the profile react - but if per-app tracking has stopped, a profile can't block
        //    anything any more: go back to Normal instead of pretending (audit M-7).
        if (!_monitor.Running && _modes.Active != null)
        {
            _log.LogWarning("Per-app tracking stopped while {Profile} was on - switching to Normal", _modes.Active.Name);
            _modes.SetProfile(null);
        }
        var samples = apps.Select(kv => new ModeController.SampleApp(kv.Key, kv.Value.Name, kv.Value.Path,
            kv.Value.Down, kv.Value.Up, kv.Value.Pids)).ToList();
        _modes.OnSample(samples);
        if (++_ticks % 15 == 0) _modes.Verify(); // the "Blocked right now" strip must match the real rules

        // 4. publish live snapshot
        var (modeBlocked, paused, wuSlowed) = _modes.Snapshot();
        var live = new LiveSnapshot
        {
            Utc = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            DownBps = apps.Values.Sum(a => a.Down),
            UpBps = apps.Values.Sum(a => a.Up),
            Apps = apps.Values
                .OrderByDescending(a => a.Down + a.Up)
                .Take(40)
                .Select(a => new AppRate
                {
                    App = a.Name, Path = a.Path, DownBps = a.Down, UpBps = a.Up,
                    Blocked = _modes.IsBlocked(a.Path),
                })
                .ToList(),
            Probe = _prober.Status,
            Profile = _modes.Active?.Id,
            ProfileName = _modes.Active?.Name,
            BlockedNow = modeBlocked,
            Paused = paused,
            WindowsSlowed = wuSlowed,
            PerAppAvailable = _monitor.Running,
        };
        var pids = apps.Values.Where(a => a.Path != null)
            .ToDictionary(a => a.Path!, a => (IReadOnlySet<int>)a.Pids, StringComparer.OrdinalIgnoreCase);
        _state.Publish(live, pids);

        // 5. daily cleanup
        if (DateTime.UtcNow - _lastPrune > TimeSpan.FromHours(24))
        {
            _lastPrune = DateTime.UtcNow;
            _store.Prune(Math.Max(7, _store.LoadSettings().KeepDays));
        }
    }

    private void FlushMinute()
    {
        try
        {
            _store.AddUsage(_currentMinute, _minute);
            var q = _prober.TakeMinute();
            _store.AddQuality(_currentMinute, q.Pings, q.Lost, q.LatSum, q.LatMax, q.HotspotLost);
        }
        catch (Exception ex) { _log.LogError(ex, "Saving history failed"); }
        finally { _minute.Clear(); }
    }
}
