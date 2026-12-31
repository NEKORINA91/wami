using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using Wami.Shared;

namespace Wami.App;

/// <summary>A saved signal reading: "Hall", "My room"... so you can compare spots.</summary>
public sealed class SignalSpot
{
    public string Name { get; set; } = "";
    public int? SignalPercent { get; set; }
    public int? Rssi { get; set; }
    public long? PhonePingMs { get; set; }
    public double? RxMbps { get; set; }
    public DateTime At { get; set; } = DateTime.Now;
}

/// <summary>
/// Saved spots live only on this PC, for this Windows user: HKCU\Software\WAMI\SignalSpots
/// (removed with the rest of WAMI on uninstall).
/// </summary>
public static class SpotStore
{
    private const string KeyPath = @"Software\WAMI";
    private const string Value = "SignalSpots";
    public const int MaxSpots = 30;

    public static List<SignalSpot> Load()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
            if (key?.GetValue(Value) is string json)
                return JsonSerializer.Deserialize<List<SignalSpot>>(json) ?? new();
        }
        catch { }
        return new();
    }

    public static void Save(List<SignalSpot> spots)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(KeyPath);
            key.SetValue(Value, JsonSerializer.Serialize(spots.Take(MaxSpots).ToList()));
        }
        catch { }
    }
}

/// <summary>A plain-text network report you can save and send to someone (or your carrier).</summary>
public static class ReportBuilder
{
    public static string Build(NetSnapshot net, bool hideAddresses, HealthReport? health, PingResult? lastPing,
                               SpeedResult? lastSpeed, IReadOnlyList<SignalSpot> spots,
                               IReadOnlyList<DayRow> days, IReadOnlyList<DropRow> drops, IReadOnlyList<UsageRow> todayApps,
                               string version)
    {
        string Ip(string? v) => hideAddresses ? NetInfo.MaskIp(v) : v ?? "-";
        var sb = new StringBuilder();
        sb.AppendLine("WAMI - Who Ate My Internet · network report");
        sb.AppendLine($"Made {DateTime.Now:dddd dd MMMM yyyy, HH:mm} · WAMI {version} (pre-beta)");
        if (hideAddresses) sb.AppendLine("(IP and MAC addresses are hidden in this report)");
        sb.AppendLine(new string('=', 60));

        sb.AppendLine();
        sb.AppendLine("CONNECTION");
        sb.AppendLine($"  Adapter       {net.Adapter} ({net.Kind})");
        if (net.IsWifi)
        {
            sb.AppendLine($"  Wi-Fi signal  {(net.SignalPercent is int p ? $"{p}% · {NetSnapshot.SignalWord(p)}" : "unknown")}"
                          + (net.Rssi is int d ? $" ({d} dBm)" : ""));
            if (net.Band != null) sb.AppendLine($"  Band          {net.Band}, channel {net.Channel}");
            if (net.RxMbps is double rx) sb.AppendLine($"  Link rate     {rx:0} Mbps down / {net.TxMbps:0} Mbps up (laptop ↔ phone)");
            if (!hideAddresses && net.Ssid != null) sb.AppendLine($"  Network name  {net.Ssid}");
        }
        sb.AppendLine($"  IPv4          {Ip(net.Ipv4)}   mask {net.Mask ?? "-"}");
        sb.AppendLine($"  Gateway       {Ip(net.Gateway)}");
        sb.AppendLine($"  DNS servers   {(net.Dns.Length == 0 ? "-" : string.Join(", ", net.Dns.Select(Ip)))}");
        sb.AppendLine($"  MAC           {(hideAddresses ? NetInfo.MaskMac(net.Mac) : net.Mac ?? "-")}");

        sb.AppendLine();
        sb.AppendLine("HEALTH CHECK");
        if (health == null) sb.AppendLine("  (not run - press Check now on the Tools tab first)");
        else
        {
            sb.AppendLine($"  {health.Headline} ({health.At:HH:mm})");
            sb.AppendLine($"  {health.Advice}");
            foreach (var l in health.Lines)
                sb.AppendLine($"  [{(l.Verdict == Verdict.Good ? "GOOD " : l.Verdict == Verdict.Warn ? "SO-SO" : "BAD  ")}] {l.Name}: {l.Value}");
        }

        if (lastPing != null) { sb.AppendLine(); sb.AppendLine("LAST PING TEST"); sb.AppendLine("  " + (hideAddresses && System.Net.IPAddress.TryParse(lastPing.Target, out _) ? lastPing.Summary.Replace(lastPing.Target, NetInfo.MaskIp(lastPing.Target)) : lastPing.Summary)); }
        if (lastSpeed is { Error: null })
        {
            sb.AppendLine(); sb.AppendLine("LAST SPEED TEST (Cloudflare)");
            sb.AppendLine($"  Download {lastSpeed.DownMbps:0.0} Mbps · Upload {lastSpeed.UpMbps:0.0} Mbps · used {Format.Bytes(lastSpeed.BytesUsed)}");
        }

        if (spots.Count > 0)
        {
            sb.AppendLine(); sb.AppendLine("SAVED SIGNAL SPOTS");
            foreach (var s in spots.OrderByDescending(s => s.SignalPercent ?? -1))
                sb.AppendLine($"  {s.Name,-18} {(s.SignalPercent is int sp ? $"{sp}%" : "-"),5}"
                              + (s.Rssi is int r ? $"  {r} dBm" : "") + (s.PhonePingMs is long pp ? $"  phone ping {pp} ms" : "")
                              + $"  ({s.At:dd MMM HH:mm})");
        }

        sb.AppendLine(); sb.AppendLine("LAST 7 DAYS");
        if (days.Count == 0) sb.AppendLine("  (no history yet)");
        foreach (var d in days.Take(7))
            sb.AppendLine($"  {d.Date}  used {Format.Bytes(d.Down + d.Up),9}  drops {d.Drops,3}  avg ping {(d.AvgLatencyMs is double a ? $"{a:0} ms" : "-")}");

        sb.AppendLine(); sb.AppendLine("DROPS (last 7 days)");
        if (drops.Count == 0) sb.AppendLine("  none - nice");
        foreach (var x in drops.Take(30))
        {
            var lasted = x.EndUtc is long e ? Format.Duration(TimeSpan.FromSeconds(e - x.StartUtc)) : "still going";
            sb.AppendLine($"  {Format.Local(x.StartUtc)}  lasted {lasted,-8}  {Format.Where(x.Kind)}");
        }

        if (todayApps.Count > 0)
        {
            sb.AppendLine(); sb.AppendLine("TOP APPS TODAY");
            foreach (var a in todayApps.OrderByDescending(a => a.Down + a.Up).Take(10))
                sb.AppendLine($"  {a.App,-34} {Format.Bytes(a.Down + a.Up),9}");
        }

        sb.AppendLine();
        sb.AppendLine("Made by WAMI on this PC. Nothing was uploaded - you choose who gets this file.");
        return sb.ToString();
    }
}
