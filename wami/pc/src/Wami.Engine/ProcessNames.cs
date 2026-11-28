using System.Runtime.InteropServices;
using System.Text;

namespace Wami.Engine;

/// <summary>Turns a process ID into "chrome.exe" + full path, with a short cache.</summary>
public sealed class ProcessNames
{
    public readonly record struct Info(string Name, string? Path);

    private readonly Dictionary<int, (Info Info, DateTime At)> _cache = new();
    private static readonly TimeSpan Ttl = TimeSpan.FromSeconds(30);

    public Info Resolve(int pid)
    {
        if (pid == 0) return new Info("System Idle", null);
        if (pid == 4) return new Info("System (Windows kernel)", null);

        var now = DateTime.UtcNow;
        if (_cache.TryGetValue(pid, out var hit) && now - hit.At < Ttl) return hit.Info;

        var path = ImagePath(pid);
        Info info;
        if (path != null)
        {
            var file = System.IO.Path.GetFileName(path);
            if (file.Equals("svchost.exe", StringComparison.OrdinalIgnoreCase))
                file = "svchost.exe (Windows services)";
            info = new Info(file, path);
        }
        else
        {
            info = new Info($"process {pid}", null);
        }

        _cache[pid] = (info, now);
        if (_cache.Count > 2000) Trim(now);
        return info;
    }

    private void Trim(DateTime now)
    {
        foreach (var pid in _cache.Where(kv => now - kv.Value.At >= Ttl).Select(kv => kv.Key).ToList())
            _cache.Remove(pid);
    }

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr h);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(IntPtr h, uint flags, StringBuilder buf, ref uint size);

    private static string? ImagePath(int pid)
    {
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            uint size = (uint)sb.Capacity;
            return QueryFullProcessImageNameW(h, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }
}
