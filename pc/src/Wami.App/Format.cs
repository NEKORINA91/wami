using System;
using Wami.Shared;

namespace Wami.App;

public static class Format
{
    public static string Bytes(long b)
    {
        if (b < 1024) return $"{b} B";
        double v = b;
        string[] units = { "KB", "MB", "GB", "TB" };
        var i = -1;
        do { v /= 1024; i++; } while (v >= 1024 && i < units.Length - 1);
        return v >= 100 ? $"{v:0} {units[i]}" : $"{v:0.0} {units[i]}";
    }

    public static string Speed(long bytesPerSecond) => bytesPerSecond == 0 ? "-" : Bytes(bytesPerSecond) + "/s";

    public static string Local(long unixUtc) =>
        DateTimeOffset.FromUnixTimeSeconds(unixUtc).ToLocalTime().ToString("ddd dd MMM, HH:mm:ss");

    public static string Duration(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes}m"
        : t.TotalMinutes >= 1 ? $"{t.Minutes}m {t.Seconds}s"
        : $"{t.Seconds}s";

    public static string State(ProbeStatus p) => p.State switch
    {
        LinkState.Online => p.LatencyMs is int ms ? $"Online  ·  ping {ms} ms" : "Online",
        LinkState.CarrierProblem => "Internet down - phone is fine, so it's the tower / Hutch side",
        LinkState.HotspotProblem => "Can't reach the phone hotspot - Wi-Fi link problem",
        _ => "Checking...",
    };

    public static string Where(LinkState s) => s switch
    {
        LinkState.CarrierProblem => "Carrier / tower",
        LinkState.HotspotProblem => "Hotspot Wi-Fi link",
        LinkState.Online => "-",
        _ => "Unknown",
    };
}
