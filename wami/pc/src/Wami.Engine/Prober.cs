using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Wami.Shared;

namespace Wami.Engine;

/// <summary>
/// Checks whether the internet *really* works (not just "connected"), every few seconds.
/// Two pings per check:
///   1. laptop -> phone hotspot (the default gateway): free, never leaves the hotspot
///   2. laptop -> internet (1.1.1.1, falls back to 8.8.8.8): about 150 bytes
/// Comparing them tells you WHERE it broke:
///   hotspot OK + internet failing  => CarrierProblem (tower / Hutch side, not your devices)
///   hotspot failing too            => HotspotProblem (Wi-Fi link between laptop and phone)
/// </summary>
public sealed class Prober
{
    private static readonly IPAddress[] Targets = { IPAddress.Parse("1.1.1.1"), IPAddress.Parse("8.8.8.8") };
    private const int FailsBeforeDrop = 2;

    private readonly Store _store;
    private readonly ILogger<Prober> _log;
    private readonly object _lock = new();

    private int _failStreak;
    private bool _hotspotEverAnswered;
    private long? _openDropId;
    private DateTime _today = DateTime.Today;

    // per-minute accumulator (flushed by the engine)
    private int _pings, _lost, _latMax, _hotspotLost;
    private long _latSum;

    public ProbeStatus Status { get; private set; } = new();

    public Prober(Store store, ILogger<Prober> log)
    {
        _store = store;
        _log = log;
        _store.CloseOpenDrops(Now());
        var startOfToday = new DateTimeOffset(DateTime.Today).ToUnixTimeSeconds();
        var todays = _store.Drops(startOfToday);
        Status.DropsToday = todays.Count;
        Status.LastDropUtc = todays.FirstOrDefault()?.StartUtc;
    }

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    public async Task CheckAsync()
    {
        var gateway = FindGateway();

        var hotspotTask = gateway == null ? Task.FromResult<long?>(null) : PingAsync(gateway, 1000);
        long? internet = await PingAsync(Targets[0], 1500);
        if (internet == null) internet = await PingAsync(Targets[1], 1500);
        long? hotspot = await hotspotTask;

        if (hotspot != null) _hotspotEverAnswered = true;

        lock (_lock)
        {
            if (DateTime.Today != _today) { _today = DateTime.Today; Status.DropsToday = 0; }

            _pings++;
            if (internet is long ms) { _latSum += ms; _latMax = Math.Max(_latMax, (int)ms); }
            else _lost++;
            if (gateway != null && hotspot == null) _hotspotLost++;

            var s = new ProbeStatus
            {
                LatencyMs = internet is long l ? (int)l : null,
                HotspotLatencyMs = hotspot is long h ? (int)h : null,
                DropsToday = Status.DropsToday,
                LastDropUtc = Status.LastDropUtc,
            };

            if (internet != null)
            {
                _failStreak = 0;
                s.State = LinkState.Online;
                if (_openDropId is long id) { _store.EndDrop(id, Now()); _openDropId = null; }
            }
            else
            {
                _failStreak++;
                s.State = Classify(gateway, hotspot);
                if (_failStreak == FailsBeforeDrop && _openDropId == null)
                {
                    _openDropId = _store.StartDrop(Now(), s.State);
                    s.DropsToday++;
                    s.LastDropUtc = Now();
                    _log.LogInformation("Internet drop started: {Kind}", s.State);
                }
            }

            Status = s;
        }
    }

    private LinkState Classify(IPAddress? gateway, long? hotspot)
    {
        if (gateway == null) return LinkState.HotspotProblem;          // not connected to any Wi-Fi
        if (hotspot != null) return LinkState.CarrierProblem;          // phone answers, internet doesn't
        return _hotspotEverAnswered ? LinkState.HotspotProblem         // phone used to answer, now doesn't
                                    : LinkState.Unknown;               // phone never answers pings
    }

    /// <summary>Takes this minute's numbers and resets them.</summary>
    public (int Pings, int Lost, long LatSum, int LatMax, int HotspotLost) TakeMinute()
    {
        lock (_lock)
        {
            var r = (_pings, _lost, _latSum, _latMax, _hotspotLost);
            _pings = _lost = _latMax = _hotspotLost = 0;
            _latSum = 0;
            return r;
        }
    }

    private static async Task<long?> PingAsync(IPAddress ip, int timeoutMs)
    {
        try
        {
            using var p = new Ping();
            var reply = await p.SendPingAsync(ip, timeoutMs, new byte[32]);
            return reply.Status == IPStatus.Success ? reply.RoundtripTime : null;
        }
        catch { return null; }
    }

    /// <summary>The default gateway of the active Wi-Fi/Ethernet adapter - on your setup, the phone.</summary>
    private static IPAddress? FindGateway()
    {
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                foreach (var gw in nic.GetIPProperties().GatewayAddresses)
                {
                    var a = gw.Address;
                    if (a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any))
                        return a;
                }
            }
        }
        catch { }
        return null;
    }
}
