using System.Text.Json;
using Microsoft.Data.Sqlite;
using Wami.Shared;

namespace Wami.Engine;

/// <summary>
/// SQLite history. Everything is stored per minute so the file stays small:
/// roughly 1-3 MB per month for a normal laptop.
///   usage_min   - bytes per app per minute (no websites, no URLs - only app + bytes)
///   quality_min - ping results per minute (latency, losses) -> busy/peak hours
///   drops       - every time the internet went down, how long, and why
///   kv          - settings, owner PIN hash, backups
/// </summary>
public sealed class Store : IDisposable
{
    private readonly SqliteConnection _db;
    private readonly object _lock = new();

    /// <summary>Set when a damaged database was moved aside at start-up (logged by the engine).</summary>
    public static string? RecoveryNotice { get; private set; }

    public Store()
    {
        Paths.EnsureDataDir();
        try
        {
            _db = Open();
        }
        catch (Exception ex)
        {
            // Audit M-3: a damaged database (power cut, disk error...) must not stop WAMI from
            // starting - that would leave old blocks in place. Move it aside and start fresh.
            var aside = $"{Paths.Database}.damaged-{DateTime.UtcNow:yyyyMMddHHmmss}";
            SqliteConnection.ClearAllPools();
            foreach (var ext in new[] { "", "-wal", "-shm" })
            {
                try { if (File.Exists(Paths.Database + ext)) File.Move(Paths.Database + ext, aside + ext); }
                catch { }
            }
            RecoveryNotice = $"The WAMI database was damaged ({ex.Message}). It was moved to {aside} and a new one " +
                             "was started: history, profiles and the owner PIN start fresh (set a new PIN).";
            _db = Open();
        }
    }

    private static SqliteConnection Open()
    {
        var db = new SqliteConnection($"Data Source={Paths.Database}");
        try
        {
            db.Open();
            void Run(string sql) { using var c = db.CreateCommand(); c.CommandText = sql; c.ExecuteNonQuery(); }

            using (var check = db.CreateCommand())
            {
                check.CommandText = "PRAGMA quick_check;";
                var result = check.ExecuteScalar() as string;
                if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("integrity check failed: " + result);
            }

            Run("PRAGMA journal_mode=WAL;");
            Run("PRAGMA synchronous=NORMAL;");
            Run("""
                CREATE TABLE IF NOT EXISTS usage_min(
                    minute INTEGER NOT NULL, app TEXT NOT NULL, down INTEGER NOT NULL, up INTEGER NOT NULL,
                    PRIMARY KEY(minute, app));
                CREATE TABLE IF NOT EXISTS quality_min(
                    minute INTEGER PRIMARY KEY, pings INTEGER NOT NULL, lost INTEGER NOT NULL,
                    lat_sum INTEGER NOT NULL, lat_max INTEGER NOT NULL, hotspot_lost INTEGER NOT NULL);
                CREATE TABLE IF NOT EXISTS drops(
                    id INTEGER PRIMARY KEY AUTOINCREMENT, start_utc INTEGER NOT NULL, end_utc INTEGER, kind TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS kv(key TEXT PRIMARY KEY, value TEXT NOT NULL);
                """);
            return db;
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    // ---------- key/value ----------

    public string? Get(string key)
    {
        lock (_lock)
        {
            using var c = Cmd("SELECT value FROM kv WHERE key=$k", ("$k", key));
            return c.ExecuteScalar() as string;
        }
    }

    public void Set(string key, string? value)
    {
        lock (_lock)
        {
            using var c = value == null
                ? Cmd("DELETE FROM kv WHERE key=$k", ("$k", key))
                : Cmd("INSERT INTO kv(key,value) VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=$v",
                    ("$k", key), ("$v", value));
            c.ExecuteNonQuery();
        }
    }

    public WamiSettings LoadSettings()
    {
        var json = Get("settings");
        if (json == null) return new WamiSettings().Normalize();
        try { return (JsonSerializer.Deserialize<WamiSettings>(json, Pipe.Json) ?? new WamiSettings()).Normalize(); }
        catch { return new WamiSettings().Normalize(); }
    }

    public void SaveSettings(WamiSettings s) => Set("settings", JsonSerializer.Serialize(s.Normalize(), Pipe.Json));

    // ---------- writes ----------

    public void AddUsage(long minute, IReadOnlyDictionary<string, (long Down, long Up)> perApp)
    {
        if (perApp.Count == 0) return;
        lock (_lock)
        {
            using var tx = _db.BeginTransaction();
            using var c = Cmd("""
                INSERT INTO usage_min(minute,app,down,up) VALUES($m,$a,$d,$u)
                ON CONFLICT(minute,app) DO UPDATE SET down=down+$d, up=up+$u
                """);
            c.Transaction = tx;
            var pm = c.Parameters.Add("$m", SqliteType.Integer);
            var pa = c.Parameters.Add("$a", SqliteType.Text);
            var pd = c.Parameters.Add("$d", SqliteType.Integer);
            var pu = c.Parameters.Add("$u", SqliteType.Integer);
            foreach (var (app, v) in perApp)
            {
                pm.Value = minute; pa.Value = app; pd.Value = v.Down; pu.Value = v.Up;
                c.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public void AddQuality(long minute, int pings, int lost, long latSum, int latMax, int hotspotLost)
    {
        if (pings == 0) return;
        lock (_lock)
        {
            using var c = Cmd("""
                INSERT INTO quality_min(minute,pings,lost,lat_sum,lat_max,hotspot_lost) VALUES($m,$p,$l,$s,$x,$h)
                ON CONFLICT(minute) DO UPDATE SET pings=pings+$p, lost=lost+$l, lat_sum=lat_sum+$s,
                    lat_max=MAX(lat_max,$x), hotspot_lost=hotspot_lost+$h
                """, ("$m", minute), ("$p", pings), ("$l", lost), ("$s", latSum), ("$x", latMax), ("$h", hotspotLost));
            c.ExecuteNonQuery();
        }
    }

    public long StartDrop(long startUtc, LinkState kind)
    {
        lock (_lock)
        {
            using var c = Cmd("INSERT INTO drops(start_utc,kind) VALUES($s,$k); SELECT last_insert_rowid();",
                ("$s", startUtc), ("$k", kind.ToString()));
            return (long)c.ExecuteScalar()!;
        }
    }

    public void EndDrop(long id, long endUtc)
    {
        lock (_lock)
        {
            using var c = Cmd("UPDATE drops SET end_utc=$e WHERE id=$i", ("$e", endUtc), ("$i", id));
            c.ExecuteNonQuery();
        }
    }

    /// <summary>Close drops left open by a crash / power loss.</summary>
    public void CloseOpenDrops(long nowUtc)
    {
        lock (_lock)
        {
            using var c = Cmd("UPDATE drops SET end_utc=$e WHERE end_utc IS NULL", ("$e", nowUtc));
            c.ExecuteNonQuery();
        }
    }

    public void Prune(int keepDays)
    {
        var minMinute = DateTimeOffset.UtcNow.AddDays(-keepDays).ToUnixTimeSeconds() / 60;
        lock (_lock)
        {
            using var a = Cmd("DELETE FROM usage_min WHERE minute < $m", ("$m", minMinute)); a.ExecuteNonQuery();
            using var b = Cmd("DELETE FROM quality_min WHERE minute < $m", ("$m", minMinute)); b.ExecuteNonQuery();
            using var d = Cmd("DELETE FROM drops WHERE start_utc < $s", ("$s", minMinute * 60)); d.ExecuteNonQuery();
        }
    }

    // ---------- reads ----------

    public List<UsageRow> Usage(long fromUtc, long toUtc)
    {
        var list = new List<UsageRow>();
        lock (_lock)
        {
            using var c = Cmd("""
                SELECT app, SUM(down), SUM(up) FROM usage_min
                WHERE minute >= $f AND minute < $t GROUP BY app ORDER BY SUM(down)+SUM(up) DESC
                """, ("$f", fromUtc / 60), ("$t", (toUtc + 59) / 60));
            using var r = c.ExecuteReader();
            while (r.Read())
                list.Add(new UsageRow { App = r.GetString(0), Down = r.GetInt64(1), Up = r.GetInt64(2) });
        }
        return list;
    }

    public List<DropRow> Drops(long fromUtc)
    {
        var list = new List<DropRow>();
        lock (_lock)
        {
            using var c = Cmd("SELECT start_utc,end_utc,kind FROM drops WHERE start_utc >= $f ORDER BY start_utc DESC",
                ("$f", fromUtc));
            using var r = c.ExecuteReader();
            while (r.Read())
                list.Add(new DropRow
                {
                    StartUtc = r.GetInt64(0),
                    EndUtc = r.IsDBNull(1) ? null : r.GetInt64(1),
                    Kind = Enum.TryParse<LinkState>(r.GetString(2), out var k) ? k : LinkState.Unknown,
                });
        }
        return list;
    }

    /// <summary>Per-minute totals since fromUtc (for daily / hourly summaries done in local time).</summary>
    private List<(long Minute, long Down, long Up)> MinuteTotals(long fromUtc)
    {
        var list = new List<(long, long, long)>();
        lock (_lock)
        {
            using var c = Cmd("SELECT minute, SUM(down), SUM(up) FROM usage_min WHERE minute >= $f GROUP BY minute",
                ("$f", fromUtc / 60));
            using var r = c.ExecuteReader();
            while (r.Read()) list.Add((r.GetInt64(0), r.GetInt64(1), r.GetInt64(2)));
        }
        return list;
    }

    private List<(long Minute, int Pings, int Lost, long LatSum)> QualityRows(long fromUtc)
    {
        var list = new List<(long, int, int, long)>();
        lock (_lock)
        {
            using var c = Cmd("SELECT minute,pings,lost,lat_sum FROM quality_min WHERE minute >= $f",
                ("$f", fromUtc / 60));
            using var r = c.ExecuteReader();
            while (r.Read()) list.Add((r.GetInt64(0), r.GetInt32(1), r.GetInt32(2), r.GetInt64(3)));
        }
        return list;
    }

    private static DateTime LocalOf(long minute) =>
        DateTimeOffset.FromUnixTimeSeconds(minute * 60).ToLocalTime().DateTime;

    public List<DayRow> Daily(int days)
    {
        var from = new DateTimeOffset(DateTime.Today.AddDays(-(days - 1))).ToUnixTimeSeconds();
        var map = new SortedDictionary<string, DayRow>();
        DayRow Day(DateTime local)
        {
            var key = local.ToString("yyyy-MM-dd");
            if (!map.TryGetValue(key, out var d)) map[key] = d = new DayRow { Date = key };
            return d;
        }

        for (var i = 0; i < days; i++) Day(DateTime.Today.AddDays(-i));
        foreach (var (m, down, up) in MinuteTotals(from)) { var d = Day(LocalOf(m)); d.Down += down; d.Up += up; }

        var lat = new Dictionary<string, (long Sum, long Count)>();
        foreach (var (m, pings, lost, sum) in QualityRows(from))
        {
            var key = LocalOf(m).ToString("yyyy-MM-dd");
            lat.TryGetValue(key, out var v);
            lat[key] = (v.Sum + sum, v.Count + (pings - lost));
        }
        foreach (var (key, v) in lat)
            if (map.TryGetValue(key, out var d) && v.Count > 0) d.AvgLatencyMs = (double)v.Sum / v.Count;

        foreach (var drop in Drops(from))
            Day(DateTimeOffset.FromUnixTimeSeconds(drop.StartUtc).ToLocalTime().DateTime).Drops++;

        return map.Values.Reverse().ToList();
    }

    public List<HourRow> Hourly(int days)
    {
        var from = DateTimeOffset.UtcNow.AddDays(-days).ToUnixTimeSeconds();
        var rows = Enumerable.Range(0, 24).Select(h => new HourRow { Hour = h }).ToArray();
        var pings = new long[24]; var lost = new long[24]; var latSum = new long[24];

        foreach (var (m, down, up) in MinuteTotals(from)) { var h = LocalOf(m).Hour; rows[h].Down += down; rows[h].Up += up; }
        foreach (var (m, p, l, s) in QualityRows(from)) { var h = LocalOf(m).Hour; pings[h] += p; lost[h] += l; latSum[h] += s; }
        foreach (var drop in Drops(from)) rows[DateTimeOffset.FromUnixTimeSeconds(drop.StartUtc).ToLocalTime().Hour].Drops++;

        for (var h = 0; h < 24; h++)
        {
            var ok = pings[h] - lost[h];
            rows[h].AvgLatencyMs = ok > 0 ? (double)latSum[h] / ok : null;
            rows[h].LossPercent = pings[h] > 0 ? 100.0 * lost[h] / pings[h] : 0;
        }
        return rows.ToList();
    }

    // ---------- helpers ----------

    private void Exec(string sql)
    {
        using var c = _db.CreateCommand();
        c.CommandText = sql;
        c.ExecuteNonQuery();
    }

    private SqliteCommand Cmd(string sql, params (string Name, object Value)[] args)
    {
        var c = _db.CreateCommand();
        c.CommandText = sql;
        foreach (var (n, v) in args) c.Parameters.AddWithValue(n, v);
        return c;
    }

    public void Dispose() { lock (_lock) _db.Dispose(); }
}
