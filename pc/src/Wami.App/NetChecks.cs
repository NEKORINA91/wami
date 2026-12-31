using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Wami.App;

/// <summary>Result of a few pings in a row.</summary>
public sealed class PingResult
{
    public string Target { get; set; } = "";
    public int Sent { get; set; }
    public int Received { get; set; }
    public long? Min { get; set; }
    public long? Avg { get; set; }
    public long? Max { get; set; }
    public long? Jitter { get; set; }   // average change between one ping and the next
    public double LossPercent => Sent == 0 ? 0 : 100.0 * (Sent - Received) / Sent;

    public string Summary => Received == 0
        ? $"{Target}: no answer ({Sent} tries)"
        : $"{Target}: avg {Avg} ms (best {Min}, worst {Max}), jitter {Jitter} ms, lost {LossPercent:0}%";
}

public sealed class SpeedResult
{
    public double? DownMbps { get; set; }
    public double? UpMbps { get; set; }
    public long BytesUsed { get; set; }
    public string? Error { get; set; }
}

public enum Verdict { Good, Warn, Bad }

public sealed class HealthLine
{
    public string Name { get; set; } = "";
    public string Value { get; set; } = "";
    public Verdict Verdict { get; set; }
}

public sealed class HealthReport
{
    public DateTime At { get; set; } = DateTime.Now;
    public string Headline { get; set; } = "";
    public string Advice { get; set; } = "";
    public Verdict Overall { get; set; }
    public List<HealthLine> Lines { get; set; } = new();
}

public static class NetChecks
{
    // ------------------------------------------------------------ ping

    /// <summary>Accepts an IP address or a normal host name (letters, digits, dots, dashes).</summary>
    public static bool ValidHost(string host) =>
        !string.IsNullOrWhiteSpace(host) && host.Length <= 253
        && (IPAddress.TryParse(host, out _) || host.All(c => char.IsLetterOrDigit(c) || c is '.' or '-'));

    public static async Task<PingResult> PingSeriesAsync(string host, int count, int gapMs = 250,
                                                         CancellationToken ct = default, IProgress<string>? progress = null)
    {
        var r = new PingResult { Target = host };
        var times = new List<long>();
        using var p = new Ping();
        for (var i = 0; i < count && !ct.IsCancellationRequested; i++)
        {
            r.Sent++;
            try
            {
                var reply = await p.SendPingAsync(host, 2000);
                if (reply.Status == IPStatus.Success)
                {
                    r.Received++;
                    times.Add(reply.RoundtripTime);
                    progress?.Report($"Reply {i + 1}/{count}: {reply.RoundtripTime} ms");
                }
                else progress?.Report($"Reply {i + 1}/{count}: {reply.Status}");
            }
            catch (PingException ex) { progress?.Report($"Reply {i + 1}/{count}: {ex.InnerException?.Message ?? ex.Message}"); }
            if (i < count - 1) { try { await Task.Delay(gapMs, ct); } catch (OperationCanceledException) { break; } }
        }
        if (times.Count > 0)
        {
            r.Min = times.Min();
            r.Max = times.Max();
            r.Avg = (long)Math.Round(times.Average());
            r.Jitter = times.Count > 1
                ? (long)Math.Round(times.Zip(times.Skip(1), (a, b) => Math.Abs(a - b)).Average())
                : 0;
        }
        return r;
    }

    // ------------------------------------------------------------ DNS

    [DllImport("dnsapi.dll", CharSet = CharSet.Unicode, EntryPoint = "DnsQuery_W")]
    private static extern int DnsQuery(string name, ushort type, uint options, IntPtr extra, out IntPtr results, IntPtr reserved);

    [DllImport("dnsapi.dll")]
    private static extern void DnsRecordListFree(IntPtr list, int freeType);

    /// <summary>How long a fresh DNS lookup takes (skips Windows' saved answers). Null = failed.</summary>
    public static Task<long?> DnsLookupMsAsync(string name = "one.one.one.one") => Task.Run(() =>
    {
        const ushort TypeA = 1;
        const uint BypassCache = 0x8;
        var sw = Stopwatch.StartNew();
        var rc = DnsQuery(name, TypeA, BypassCache, IntPtr.Zero, out var res, IntPtr.Zero);
        sw.Stop();
        if (res != IntPtr.Zero) DnsRecordListFree(res, 1);
        return rc == 0 ? (long?)sw.ElapsedMilliseconds : null;
    });

    // ------------------------------------------------------------ health

    /// <summary>
    /// One-button check. Your internet travels two hops - tower -> phone (4G) and phone -> laptop (Wi-Fi).
    /// Pinging the phone tests the second hop; pinging 1.1.1.1 tests both. Comparing them says where it hurts.
    /// </summary>
    public static async Task<HealthReport> CheckHealthAsync(int dropsToday, CancellationToken ct = default)
    {
        var rep = new HealthReport();
        var net = NetInfo.Read();
        var gw = net.Gateway;

        Task<PingResult>? gwTask = gw != null ? PingSeriesAsync(gw, 10, 200, ct) : null;
        var netTask = PingSeriesAsync("1.1.1.1", 10, 200, ct);
        var dnsTask = DnsLookupMsAsync();
        var all = new List<Task> { netTask, dnsTask };
        if (gwTask != null) all.Add(gwTask);
        await Task.WhenAll(all);
        PingResult? gwr = gwTask?.Result;
        var inet = netTask.Result;
        var dns = dnsTask.Result;

        if (net.IsWifi)
        {
            var pct = net.SignalPercent;
            rep.Lines.Add(new HealthLine
            {
                Name = "Wi-Fi signal (laptop ↔ phone)",
                Value = pct is int p ? $"{p}% · {NetSnapshot.SignalWord(p)}" + (net.Rssi is int d ? $" ({d} dBm)" : "") : "unknown",
                Verdict = pct is null ? Verdict.Warn : pct >= 60 ? Verdict.Good : pct >= 35 ? Verdict.Warn : Verdict.Bad,
            });
        }
        if (gwr != null)
            rep.Lines.Add(new HealthLine
            {
                Name = "Ping to the phone / router",
                Value = gwr.Received == 0 ? "no answer" : $"{gwr.Avg} ms, lost {gwr.LossPercent:0}%",
                Verdict = gwr.Received == 0 ? Verdict.Warn // some phones simply don't answer pings
                        : gwr.LossPercent > 20 || gwr.Avg > 100 ? Verdict.Bad
                        : gwr.LossPercent > 0 || gwr.Avg > 30 ? Verdict.Warn : Verdict.Good,
            });
        rep.Lines.Add(new HealthLine
        {
            Name = "Ping to the internet (1.1.1.1)",
            Value = inet.Received == 0 ? "no answer" : $"{inet.Avg} ms, lost {inet.LossPercent:0}%",
            Verdict = inet.Received == 0 || inet.LossPercent > 10 || inet.Avg > 250 ? Verdict.Bad
                    : inet.LossPercent > 0 || inet.Avg > 120 ? Verdict.Warn : Verdict.Good,
        });
        rep.Lines.Add(new HealthLine
        {
            Name = "Steadiness (jitter)",
            Value = inet.Jitter is long j ? $"{j} ms" : "-",
            Verdict = inet.Jitter is null ? Verdict.Warn : inet.Jitter > 50 ? Verdict.Bad : inet.Jitter > 20 ? Verdict.Warn : Verdict.Good,
        });
        rep.Lines.Add(new HealthLine
        {
            Name = "Website lookups (DNS)",
            Value = dns is long ms ? $"{ms} ms" : "failed",
            Verdict = dns is null ? Verdict.Bad : dns > 500 ? Verdict.Bad : dns > 150 ? Verdict.Warn : Verdict.Good,
        });
        rep.Lines.Add(new HealthLine
        {
            Name = "Drops today",
            Value = dropsToday.ToString(),
            Verdict = dropsToday == 0 ? Verdict.Good : dropsToday < 3 ? Verdict.Warn : Verdict.Bad,
        });

        // The verdict, in plain words - check the nearest hop first.
        var wifiBad = (net.IsWifi && net.SignalPercent is < 35)
                      || (gwr is { Received: > 0 } && (gwr.LossPercent > 20 || gwr.Avg > 100));
        if (net.Adapter == "Not connected")
        {
            (rep.Overall, rep.Headline, rep.Advice) = (Verdict.Bad, "Not connected",
                "The laptop isn't connected to any network. Turn the phone's hotspot on and connect to it.");
        }
        else if (wifiBad)
        {
            (rep.Overall, rep.Headline, rep.Advice) = (Verdict.Bad, "The hotspot link is weak",
                "The problem is between the laptop and the phone. Move them closer, keep walls and metal out of the way, " +
                "or try Restart Wi-Fi below.");
        }
        else if (inet.Received == 0 || inet.LossPercent > 10 || inet.Avg > 250)
        {
            (rep.Overall, rep.Headline, rep.Advice) = (Verdict.Bad, "The phone can't reach the internet well",
                "The laptop ↔ phone link is fine, so it's the tower / carrier side. Try the phone near a window " +
                "or higher up, or toggle airplane mode on the phone for 5 seconds.");
        }
        else if (dns is null || dns > 500)
        {
            (rep.Overall, rep.Headline, rep.Advice) = (Verdict.Warn, "Websites are slow to start",
                "Pings are fine but looking up website names is slow. Try Flush DNS below.");
        }
        else if (inet.Jitter > 50)
        {
            (rep.Overall, rep.Headline, rep.Advice) = (Verdict.Warn, "Connection is jumpy",
                "Speed is OK but it keeps changing - calls and games may stutter. Busy hours or a weak 4G signal usually cause this.");
        }
        else if (rep.Lines.Any(l => l.Verdict != Verdict.Good))
        {
            (rep.Overall, rep.Headline, rep.Advice) = (Verdict.Warn, "Mostly fine",
                "Everything works, a couple of numbers are just a bit off. Check the yellow lines.");
        }
        else
        {
            (rep.Overall, rep.Headline, rep.Advice) = (Verdict.Good, "All good",
                "Signal, pings and website lookups all look healthy.");
        }
        return rep;
    }

    // ------------------------------------------------------------ speed test

    /// <summary>
    /// Speed test against Cloudflare's public speed test (speed.cloudflare.com). Only runs when the
    /// owner presses Start. Uses about <paramref name="downBytes"/> + <paramref name="upBytes"/> of data.
    /// </summary>
    public static async Task<SpeedResult> SpeedTestAsync(long downBytes, long upBytes,
        IProgress<(string Phase, double Fraction, double? Mbps)>? progress, CancellationToken ct)
    {
        var res = new SpeedResult();
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(90) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("WAMI-speedtest");
        try
        {
            // Download
            var sw = Stopwatch.StartNew();
            using (var resp = await http.GetAsync($"https://speed.cloudflare.com/__down?bytes={downBytes}",
                                                  HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                await using var stream = await resp.Content.ReadAsStreamAsync(ct);
                var buf = new byte[64 * 1024];
                long got = 0;
                int n;
                sw.Restart();
                while ((n = await stream.ReadAsync(buf, ct)) > 0)
                {
                    got += n;
                    var mbps = got * 8 / Math.Max(0.001, sw.Elapsed.TotalSeconds) / 1e6;
                    progress?.Report(("Download", (double)got / downBytes, mbps));
                }
                sw.Stop();
                res.BytesUsed += got;
                res.DownMbps = got * 8 / Math.Max(0.001, sw.Elapsed.TotalSeconds) / 1e6;
            }

            // Upload
            progress?.Report(("Upload", 0, null));
            var payload = new byte[upBytes];
            using var content = new ByteArrayContent(payload);
            sw.Restart();
            using (var resp = await http.PostAsync("https://speed.cloudflare.com/__up", content, ct))
            {
                sw.Stop();
                resp.EnsureSuccessStatusCode();
            }
            res.BytesUsed += upBytes;
            res.UpMbps = upBytes * 8 / Math.Max(0.001, sw.Elapsed.TotalSeconds) / 1e6;
            progress?.Report(("Upload", 1, res.UpMbps));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { res.Error = "Stopped."; }
        catch (Exception ex) { res.Error = "Speed test failed: " + ex.Message; }
        return res;
    }
}
