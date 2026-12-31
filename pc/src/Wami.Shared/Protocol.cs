using System.Text.Json;
using System.Text.Json.Serialization;

namespace Wami.Shared;

/// <summary>
/// The engine (Windows service) and the app (tray + dashboard) talk over a local
/// named pipe. One JSON object per line: the app sends a Request, the engine
/// answers with a Response. Nothing here ever leaves the PC.
/// </summary>
public static class Pipe
{
    public const string Name = "wami-engine";

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };
}

public static class Cmd
{
    // No token needed
    public const string Hello = "hello";     // -> HelloInfo
    public const string SetPin = "setPin";   // args: pin (only when no PIN exists yet)
    public const string Unlock = "unlock";   // args: pin -> UnlockResult

    // Token needed (owner only)
    public const string Lock = "lock";
    public const string ChangePin = "changePin"; // args: oldPin (current), pin (new, 6+ chars)
    public const string Live = "live";           // -> LiveSnapshot
    public const string Usage = "usage";         // args: from, to (unix seconds UTC) -> List<UsageRow>
    public const string Daily = "daily";         // args: days -> List<DayRow>
    public const string Hourly = "hourly";       // args: days -> List<HourRow>
    public const string Drops = "drops";         // args: days -> List<DropRow>
    public const string GetSettings = "getSettings"; // -> WamiSettings
    public const string SaveSettings = "saveSettings"; // args: settings (json)
    public const string SetMode = "setMode";     // args: profile (a profile id, or "off" for Normal)
    public const string Pause = "pause";         // args: path - block one app until unpaused or PC restart
    public const string Unpause = "unpause";     // args: path
    public const string Shutdown = "shutdown";   // quit WAMI completely: lift all blocks, stop the engine until it's started again
    public const string NetFix = "netFix";       // args: kind (NetFix.*) - starts a one-click fix in the background
    public const string NetFixStatus = "netFixStatus"; // -> NetFixStatus (poll until Done)
}

/// <summary>One-click fixes on the Tools tab (run by the engine, which has admin rights).</summary>
public static class NetFix
{
    public const string FlushDns = "flushDns";             // ipconfig /flushdns
    public const string RenewIp = "renewIp";               // ipconfig /release + /renew (internet adapter only)
    public const string RestartAdapter = "restartAdapter"; // switch the internet adapter off and on
}

public sealed class NetFixStatus
{
    public string? Kind { get; set; }
    public bool Done { get; set; }
    public bool Ok { get; set; }
    public string Message { get; set; } = "";
    public long Utc { get; set; }
}

public sealed class Request
{
    public string Cmd { get; set; } = "";
    public string? Token { get; set; }
    public Dictionary<string, string>? Args { get; set; }

    public string? Arg(string key) =>
        Args != null && Args.TryGetValue(key, out var v) ? v : null;
}

public sealed class Response
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public JsonElement? Data { get; set; }

    public static Response Fail(string error) => new() { Ok = false, Error = error };

    public static Response Success(object? data = null) => new()
    {
        Ok = true,
        Data = data == null ? null : JsonSerializer.SerializeToElement(data, data.GetType(), Pipe.Json),
    };

    public T? As<T>() => Data is { } d ? d.Deserialize<T>(Pipe.Json) : default;
}

public sealed class HelloInfo
{
    public string Version { get; set; } = "";
    public bool HasPin { get; set; }
}

public sealed class UnlockResult
{
    public string Token { get; set; } = "";
    public int ExpiresInMinutes { get; set; }
    /// <summary>True when the PIN is shorter than today's minimum (set before v0.5) - suggest changing it.</summary>
    public bool WeakPin { get; set; }
}

/// <summary>Live speed of one app over the last second.</summary>
public sealed class AppRate
{
    public string App { get; set; } = "";       // e.g. "chrome.exe"
    public string? Path { get; set; }            // full exe path when known
    public long DownBps { get; set; }            // bytes per second
    public long UpBps { get; set; }
    public bool Blocked { get; set; }
}

public enum LinkState
{
    Online,          // internet reachable
    CarrierProblem,  // laptop <-> phone hotspot fine, but phone -> internet failing (tower / Hutch side)
    HotspotProblem,  // laptop can't even reach the phone (Wi-Fi link to hotspot)
    Unknown,
}

public sealed class ProbeStatus
{
    public LinkState State { get; set; } = LinkState.Unknown;
    public int? LatencyMs { get; set; }          // to the internet (1.1.1.1)
    public int? HotspotLatencyMs { get; set; }   // to the phone (gateway)
    public int DropsToday { get; set; }
    public long? LastDropUtc { get; set; }
}

public sealed class LiveSnapshot
{
    public long Utc { get; set; }
    public long DownBps { get; set; }
    public long UpBps { get; set; }
    public List<AppRate> Apps { get; set; } = new();
    public ProbeStatus Probe { get; set; } = new();
    /// <summary>Id of the active profile, or null for Normal (nothing blocked).</summary>
    public string? Profile { get; set; }
    public string? ProfileName { get; set; }
    public List<string> BlockedNow { get; set; } = new();   // exe paths blocked by the current mode
    public List<string> Paused { get; set; } = new();       // exe paths you paused by hand
    public bool WindowsSlowed { get; set; }
    public bool PerAppAvailable { get; set; } = true;        // false if the traffic monitor couldn't start
}

public sealed class UsageRow
{
    public string App { get; set; } = "";
    public long Down { get; set; }   // bytes
    public long Up { get; set; }
}

public sealed class DayRow
{
    public string Date { get; set; } = "";   // yyyy-MM-dd, local time
    public long Down { get; set; }
    public long Up { get; set; }
    public int Drops { get; set; }
    public double? AvgLatencyMs { get; set; }
}

/// <summary>One local hour of the day (0-23) averaged over N days: shows busy / peak time.</summary>
public sealed class HourRow
{
    public int Hour { get; set; }
    public double? AvgLatencyMs { get; set; }
    public double LossPercent { get; set; }
    public int Drops { get; set; }
    public long Down { get; set; }
    public long Up { get; set; }
}

public sealed class DropRow
{
    public long StartUtc { get; set; }
    public long? EndUtc { get; set; }
    public LinkState Kind { get; set; }
}

/// <summary>
/// A profile = a named list of apps that keep the internet while it's on. Everything else waits.
/// Stream, Call and Gaming are built in (can be renamed and edited, not deleted); users add their own.
/// An allow entry without a backslash matches the exe name ("obs64.exe"); one ending in a backslash
/// matches everything inside that folder ("D:\Games\Genshin Impact\").
/// </summary>
public sealed class Profile
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool BuiltIn { get; set; }
    public List<string> Allow { get; set; } = new();
}

public sealed class WamiSettings
{
    public const int MaxProfiles = 20;
    public const int MaxNameLength = 32;
    public const int MaxAllowEntries = 200;

    public List<Profile> Profiles { get; set; } = DefaultProfiles();

    /// <summary>Old (v0.1/v0.2) lists - only read once to move them into profiles.</summary>
    public List<string>? StreamAllow { get; set; }
    public List<string>? CallAllow { get; set; }

    /// <summary>While a profile is on, cap Windows Update / Delivery Optimization (KB/s). 0 = don't touch.</summary>
    public int WindowsUpdateCapKBps { get; set; } = 64;

    /// <summary>Seconds between internet checks. Each check is one tiny ping (~150 bytes).</summary>
    public int ProbeIntervalSeconds { get; set; } = 5;

    /// <summary>How many days of history to keep.</summary>
    public int KeepDays { get; set; } = 180;

    public static List<Profile> DefaultProfiles() => new()
    {
        new Profile { Id = "stream", Name = "Stream", BuiltIn = true,
            Allow = new() { "obs64.exe", "obs32.exe", "chrome.exe", "msedgewebview2.exe" } },
        new Profile { Id = "call", Name = "Call", BuiltIn = true,
            Allow = new() { "chrome.exe", "msedge.exe", "Teams.exe", "ms-teams.exe", "Zoom.exe", "Discord.exe", "WhatsApp.exe" } },
        new Profile { Id = "gaming", Name = "Gaming", BuiltIn = true,
            Allow = new() { "steam.exe", "steamwebhelper.exe", "Discord.exe" } },
    };

    /// <summary>
    /// Makes any settings safe to use: moves old lists into profiles, keeps the built-ins,
    /// trims names, removes duplicates and enforces the limits.
    /// </summary>
    public WamiSettings Normalize()
    {
        var list = Profiles ?? new List<Profile>();

        // Built-ins always exist (missing ones come back with their defaults).
        foreach (var d in DefaultProfiles())
            if (!list.Any(p => p.Id == d.Id)) list.Insert(Math.Min(list.Count, DefaultProfiles().FindIndex(x => x.Id == d.Id)), d);

        // One-time migration from v0.2.
        if (StreamAllow != null) list.First(p => p.Id == "stream").Allow = StreamAllow;
        if (CallAllow != null) list.First(p => p.Id == "call").Allow = CallAllow;
        StreamAllow = null;
        CallAllow = null;

        var seen = new HashSet<string>();
        var clean = new List<Profile>();
        foreach (var p in list)
        {
            if (p == null || string.IsNullOrWhiteSpace(p.Id) || p.Id.Length > 40 || !seen.Add(p.Id)) continue;
            p.BuiltIn = DefaultProfiles().Any(d => d.Id == p.Id);
            p.Name = (p.Name ?? "").Trim();
            if (p.Name.Length == 0) p.Name = "My profile";
            if (p.Name.Length > MaxNameLength) p.Name = p.Name[..MaxNameLength];
            p.Allow = (p.Allow ?? new List<string>())
                .Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxAllowEntries).ToList();
            clean.Add(p);
            if (clean.Count == MaxProfiles) break;
        }
        Profiles = clean;
        WindowsUpdateCapKBps = Math.Max(0, WindowsUpdateCapKBps);
        ProbeIntervalSeconds = Math.Clamp(ProbeIntervalSeconds, 2, 300);
        KeepDays = Math.Clamp(KeepDays, 7, 3650);
        return this;
    }

    public Profile? Find(string? id) => id == null ? null : Profiles.FirstOrDefault(p => p.Id == id);
}
