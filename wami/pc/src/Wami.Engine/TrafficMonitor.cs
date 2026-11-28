using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

namespace Wami.Engine;

/// <summary>
/// Counts internet bytes per process using Windows' own kernel network events (ETW).
/// This is the same data source Resource Monitor uses: no driver, no packet capture,
/// and it never looks inside the traffic - it only sees "process X received N bytes".
///
/// Traffic between two private addresses (laptop <-> phone hotspot, LAN, loopback)
/// is ignored, so only real internet use counts against your data plan.
/// </summary>
public sealed class TrafficMonitor : IDisposable
{
    private sealed class Counter { public long Down; public long Up; }

    private ConcurrentDictionary<int, Counter> _counters = new();
    private TraceEventSession? _session;
    private Thread? _thread;
    private readonly ILogger<TrafficMonitor> _log;

    public bool Running { get; private set; }

    public TrafficMonitor(ILogger<TrafficMonitor> log) => _log = log;

    public void Start()
    {
        try
        {
            // Windows 8+ allows a named private kernel session; an old one with the
            // same name (e.g. after a crash) is replaced automatically.
            // BufferSizeMB: the default is 64 MB of kernel buffers - far more than
            // network counters need. 4 MB keeps WAMI light.
            _session = new TraceEventSession("WAMI-Net") { StopOnDispose = true, BufferSizeMB = 4 };
            _session.EnableKernelProvider(KernelTraceEventParser.Keywords.NetworkTCPIP);

            var k = _session.Source.Kernel;
            k.TcpIpRecv += d => Add(d.ProcessID, d.size, true, d.saddr, d.daddr);
            k.TcpIpSend += d => Add(d.ProcessID, d.size, false, d.saddr, d.daddr);
            k.UdpIpRecv += d => Add(d.ProcessID, d.size, true, d.saddr, d.daddr);
            k.UdpIpSend += d => Add(d.ProcessID, d.size, false, d.saddr, d.daddr);
            k.TcpIpRecvIPV6 += d => Add(d.ProcessID, d.size, true, d.saddr, d.daddr);
            k.TcpIpSendIPV6 += d => Add(d.ProcessID, d.size, false, d.saddr, d.daddr);
            k.UdpIpRecvIPV6 += d => Add(d.ProcessID, d.size, true, d.saddr, d.daddr);
            k.UdpIpSendIPV6 += d => Add(d.ProcessID, d.size, false, d.saddr, d.daddr);

            _thread = new Thread(() =>
            {
                try { _session.Source.Process(); }
                catch (Exception ex) { _log.LogError(ex, "Traffic monitor stopped"); Running = false; }
            })
            { IsBackground = true, Name = "WAMI ETW" };
            _thread.Start();
            Running = true;
            _log.LogInformation("Per-app traffic monitor started");
        }
        catch (Exception ex)
        {
            // Usually: not running as admin. WAMI still works (pings, history of totals
            // from the dashboard won't have per-app rows).
            _log.LogError(ex, "Could not start per-app traffic monitor (needs admin / service)");
            Running = false;
        }
    }

    private void Add(int pid, int size, bool down, IPAddress? a, IPAddress? b)
    {
        if (size <= 0 || pid < 0) return;
        if (!IsInternet(a) && !IsInternet(b)) return;

        var c = _counters.GetOrAdd(pid, _ => new Counter());
        if (down) Interlocked.Add(ref c.Down, size);
        else Interlocked.Add(ref c.Up, size);
    }

    /// <summary>Returns bytes per process since the last call and starts counting again.</summary>
    public Dictionary<int, (long Down, long Up)> Drain()
    {
        var old = Interlocked.Exchange(ref _counters, new ConcurrentDictionary<int, Counter>());
        var result = new Dictionary<int, (long, long)>(old.Count);
        foreach (var (pid, c) in old)
            result[pid] = (Interlocked.Read(ref c.Down), Interlocked.Read(ref c.Up));
        return result;
    }

    /// <summary>True for public internet addresses; false for loopback, LAN, hotspot, link-local, multicast.</summary>
    public static bool IsInternet(IPAddress? ip)
    {
        if (ip == null || IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any))
            return false;

        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return !(b[0] == 10
                  || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                  || (b[0] == 192 && b[1] == 168)
                  || (b[0] == 169 && b[1] == 254)
                  || (b[0] == 100 && b[1] >= 64 && b[1] <= 127)   // carrier-grade NAT range
                  || b[0] >= 224                                   // multicast / broadcast
                  || b[0] == 0);
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = ip.GetAddressBytes();
            return !(ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast
                  || (b[0] & 0xFE) == 0xFC);                       // fc00::/7 unique local
        }

        return false;
    }

    public void Dispose()
    {
        try { _session?.Dispose(); } catch { }
        Running = false;
    }
}
