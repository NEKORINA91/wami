using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Wami.Shared;

namespace Wami.Engine;

/// <summary>
/// One-click network fixes from the Tools tab, so nobody has to type commands into CMD:
///   flushDns       - forget remembered website addresses (same as "ipconfig /flushdns")
///   renewIp        - ask the phone hotspot / router for a fresh address ("ipconfig /release" + "/renew")
///   restartAdapter - switch the internet adapter (Wi-Fi) off and on again
/// They run here because the engine has admin rights; the dashboard (owner PIN) only asks.
/// Fixes run in the background - the dashboard polls netFixStatus - so the pipe never waits.
/// WAMI decides which adapter to use itself (the one carrying the internet); the dashboard
/// can't pass names or commands, and Windows tools are started with arguments, never a shell.
/// </summary>
public sealed class NetFixes
{
    private readonly ILogger<NetFixes> _log;
    private readonly object _lock = new();
    private NetFixStatus _status = new() { Done = true, Ok = true };

    public NetFixes(ILogger<NetFixes> log) => _log = log;

    public NetFixStatus Status { get { lock (_lock) return _status; } }

    /// <summary>Starts a fix. Returns an error message, or null when it started.</summary>
    public string? Start(string? kind)
    {
        if (kind is not (NetFix.FlushDns or NetFix.RenewIp or NetFix.RestartAdapter)) return "Unknown fix.";
        lock (_lock)
        {
            if (!_status.Done) return "Another fix is still running - give it a few seconds.";
            _status = new NetFixStatus { Kind = kind, Done = false, Message = "Working on it...", Utc = Now() };
        }
        _ = Task.Run(() => Run(kind));
        return null;
    }

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    private void Finish(string kind, bool ok, string message)
    {
        lock (_lock) _status = new NetFixStatus { Kind = kind, Done = true, Ok = ok, Message = message, Utc = Now() };
        _log.LogInformation("Tools: {Kind} -> {Result}: {Message}", kind, ok ? "ok" : "failed", message);
    }

    private void Run(string kind)
    {
        try
        {
            switch (kind)
            {
                case NetFix.FlushDns:
                {
                    var ok = DnsFlushResolverCache();
                    Finish(kind, ok, ok ? "Done - Windows forgot its saved website addresses. Sites look them up fresh next time."
                                        : "Windows didn't flush its DNS cache this time - try again in a moment.");
                }
                    break;

                case NetFix.RenewIp:
                {
                    var nic = InternetAdapter();
                    if (nic == null) { Finish(kind, false, "No connected network adapter found."); return; }
                    var a = RunTool("ipconfig.exe", 30, "/release", nic.Name);
                    var b = RunTool("ipconfig.exe", 45, "/renew", nic.Name);
                    Finish(kind, b == 0,
                        b == 0 ? $"Done - \"{nic.Name}\" got a fresh address from the hotspot / router."
                               : $"Windows couldn't get a new address for \"{nic.Name}\" (code {b}). Try Restart Wi-Fi, or move closer to the phone.");
                    if (a != 0) _log.LogDebug("ipconfig /release exited {Code}", a);
                    break;
                }

                case NetFix.RestartAdapter:
                {
                    var nic = InternetAdapter();
                    if (nic == null) { Finish(kind, false, "No connected network adapter found."); return; }
                    var off = RunTool("netsh.exe", 30, "interface", "set", "interface", nic.Name, "disabled");
                    Thread.Sleep(3000);
                    var on = RunTool("netsh.exe", 30, "interface", "set", "interface", nic.Name, "enabled");
                    if (on != 0)
                    {
                        // Never leave the adapter switched off: try once more.
                        Thread.Sleep(2000);
                        on = RunTool("netsh.exe", 30, "interface", "set", "interface", nic.Name, "enabled");
                    }
                    Finish(kind, off == 0 && on == 0,
                        on != 0 ? $"\"{nic.Name}\" may still be off - open Windows Settings > Network and switch it on."
                        : off != 0 ? $"Windows didn't let WAMI switch \"{nic.Name}\" off (code {off})."
                        : $"Done - \"{nic.Name}\" was switched off and on. Windows reconnects by itself in a few seconds.");
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Tools fix {Kind} failed", kind);
            Finish(kind, false, "That didn't work: " + ex.Message);
        }
    }

    /// <summary>The adapter carrying the internet: up, has an IPv4 gateway; Wi-Fi preferred.</summary>
    public static NetworkInterface? InternetAdapter()
    {
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up
                        && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                        && n.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork
                                                                       && !g.Address.Equals(System.Net.IPAddress.Any)))
            .OrderByDescending(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
            .FirstOrDefault();
    }

    /// <summary>Runs a Windows tool from System32 with plain arguments (no shell). Returns its exit code.</summary>
    private static int RunTool(string exe, int timeoutSeconds, params string[] args)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, exe))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException(exe + " didn't start");
        _ = p.StandardOutput.ReadToEndAsync();
        _ = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeoutSeconds * 1000))
        {
            try { p.Kill(true); } catch { }
            return -1;
        }
        return p.ExitCode;
    }

    [DllImport("dnsapi.dll", EntryPoint = "DnsFlushResolverCache")]
    private static extern bool DnsFlushResolverCache();
}
