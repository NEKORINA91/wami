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
    public const string ChangePin = "changePin"; // args: pin (new)
    public const string Live = "live";           // -> LiveSnapshot
    public const string Usage = "usage";         // args: from, to (unix seconds UTC) -> List<UsageRow>
    public const string Daily = "daily";         // args: days -> List<DayRow>
    public const string Hourly = "hourly";       // args: days -> List<HourRow>
    public const string Drops = "drops";         // args: days -> List<DropRow>
    public const string GetSettings = "getSettings"; // -> WamiSettings
    public const string SaveSettings = "saveSettings"; // args: settings (json)
    public const string SetMode = "setMode";     // args: mode (off|stream|call)
    public const string Pause = "pause";         // args: path - block one app until unpaused or PC restart
    public const string Unpause = "unpause";     // args: path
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

public enum Mode { Off, Stream, Call }

public sealed class HelloInfo
{
    public string Version { get; set; } = "";
    public bool HasPin { get; set; }
}

public sealed class UnlockResult
{
    public string Token { get; set; } = "";
    public int ExpiresInMinutes { get; set; }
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
    public Mode Mode { get; set; }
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

public sealed class WamiSettings
{
    /// <summary>
    /// Apps that keep full speed in Stream mode. An entry without a backslash matches the exe
    /// name ("obs64.exe"); an entry with a backslash matches a folder ("D:\Games\").
    /// </summary>
    public List<string> StreamAllow { get; set; } = new()
    {
        "obs64.exe", "obs32.exe", "chrome.exe", "msedgewebview2.exe",
    };

    public List<string> CallAllow { get; set; } = new()
    {
        "chrome.exe", "msedge.exe", "Teams.exe", "ms-teams.exe", "Zoom.exe", "Discord.exe", "WhatsApp.exe",
    };

    /// <summary>While a mode is on, cap Windows Update / Delivery Optimization (KB/s). 0 = don't touch.</summary>
    public int WindowsUpdateCapKBps { get; set; } = 64;

    /// <summary>Seconds between internet checks. Each check is one tiny ping (~150 bytes).</summary>
    public int ProbeIntervalSeconds { get; set; } = 5;

    /// <summary>How many days of history to keep.</summary>
    public int KeepDays { get; set; } = 180;
}
