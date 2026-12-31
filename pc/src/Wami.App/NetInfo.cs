using System;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace Wami.App;

/// <summary>What the laptop's network looks like right now (read locally, nothing is sent anywhere).</summary>
public sealed class NetSnapshot
{
    public string Adapter { get; set; } = "-";
    public string Kind { get; set; } = "-";          // Wi-Fi / Ethernet / ...
    public string? Ipv4 { get; set; }
    public string? Mask { get; set; }
    public string? Gateway { get; set; }
    public string[] Dns { get; set; } = Array.Empty<string>();
    public string? Ipv6 { get; set; }
    public string? Mac { get; set; }
    public string? LinkSpeed { get; set; }

    // Wi-Fi only (null when not on Wi-Fi or Windows hides it)
    public bool IsWifi { get; set; }
    public string? Ssid { get; set; }
    public int? SignalPercent { get; set; }
    public int? Rssi { get; set; }                   // dBm, e.g. -55
    public int? Channel { get; set; }
    public string? Band { get; set; }
    public double? RxMbps { get; set; }
    public double? TxMbps { get; set; }
    public string? WifiNote { get; set; }            // e.g. why details are hidden

    /// <summary>"Excellent / Good / OK / Weak / Very weak" for a signal percentage.</summary>
    public static string SignalWord(int? pct) => pct switch
    {
        null => "Unknown",
        >= 80 => "Excellent",
        >= 60 => "Good",
        >= 40 => "OK",
        >= 20 => "Weak",
        _ => "Very weak",
    };
}

public static class NetInfo
{
    /// <summary>The adapter that carries the internet (has a gateway); Wi-Fi preferred.</summary>
    public static NetworkInterface? InternetAdapter() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up
                        && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                        && n.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork
                                                                       && !g.Address.Equals(IPAddress.Any)))
            .OrderByDescending(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
            .FirstOrDefault();

    public static IPAddress? Gateway() =>
        InternetAdapter()?.GetIPProperties().GatewayAddresses
            .Select(g => g.Address)
            .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));

    public static NetSnapshot Read()
    {
        var s = new NetSnapshot();
        var nic = InternetAdapter();
        if (nic == null) { s.Adapter = "Not connected"; return s; }

        var ip = nic.GetIPProperties();
        s.Adapter = nic.Name;
        s.IsWifi = nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;
        s.Kind = s.IsWifi ? "Wi-Fi" : nic.NetworkInterfaceType == NetworkInterfaceType.Ethernet ? "Ethernet" : nic.NetworkInterfaceType.ToString();
        var v4 = ip.UnicastAddresses.FirstOrDefault(u => u.Address.AddressFamily == AddressFamily.InterNetwork);
        s.Ipv4 = v4?.Address.ToString();
        s.Mask = v4?.IPv4Mask?.ToString();
        s.Ipv6 = ip.UnicastAddresses.FirstOrDefault(u => u.Address.AddressFamily == AddressFamily.InterNetworkV6
                                                         && !u.Address.IsIPv6LinkLocal)?.Address.ToString();
        s.Gateway = ip.GatewayAddresses.Select(g => g.Address)
            .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any))?.ToString();
        s.Dns = ip.DnsAddresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork).Select(a => a.ToString()).ToArray();
        var mac = nic.GetPhysicalAddress().GetAddressBytes();
        s.Mac = mac.Length == 6 ? string.Join(":", mac.Select(b => b.ToString("X2"))) : null;
        if (nic.Speed > 0) s.LinkSpeed = nic.Speed >= 1_000_000_000 ? $"{nic.Speed / 1e9:0.#} Gbps" : $"{nic.Speed / 1e6:0} Mbps";

        if (s.IsWifi)
        {
            try { Wlan.Fill(s); }
            catch (Exception ex) { s.WifiNote = "Couldn't read Wi-Fi details: " + ex.Message; }
        }
        return s;
    }

    // ---------- hiding addresses (for screenshots / streams) ----------

    public static string MaskIp(string? ip)
    {
        if (string.IsNullOrEmpty(ip)) return "-";
        var parts = ip.Split('.');
        if (parts.Length == 4) return $"{parts[0]}.{parts[1]}.•••.•••";
        var v6 = ip.Split(':');
        return v6.Length > 2 ? $"{v6[0]}:{v6[1]}:••••" : "•••";
    }

    public static string MaskMac(string? mac) =>
        string.IsNullOrEmpty(mac) ? "-" : mac.Length >= 8 ? mac[..8] + ":••:••:••" : "••";
}

/// <summary>
/// Windows' Native Wi-Fi API (wlanapi.dll): signal strength between this laptop and the hotspot.
/// Note: on newer Windows 11, the network name (SSID) is only shown to apps when
/// "Let desktop apps access your location" is on - WAMI still gets the signal strength.
/// </summary>
internal static class Wlan
{
    private const int CurrentConnection = 7;      // wlan_intf_opcode_current_connection
    private const int ChannelNumber = 8;          // wlan_intf_opcode_channel_number
    private const int RssiOpcode = 0x10000102;    // wlan_intf_opcode_rssi
    private const int ErrorAccessDenied = 5;

    [DllImport("wlanapi.dll")] private static extern int WlanOpenHandle(int clientVersion, IntPtr reserved, out int negotiated, out IntPtr handle);
    [DllImport("wlanapi.dll")] private static extern int WlanCloseHandle(IntPtr handle, IntPtr reserved);
    [DllImport("wlanapi.dll")] private static extern int WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);
    [DllImport("wlanapi.dll")] private static extern int WlanQueryInterface(IntPtr handle, ref Guid iface, int opcode, IntPtr reserved,
                                                                            out int dataSize, out IntPtr data, IntPtr opcodeValueType);
    [DllImport("wlanapi.dll")] private static extern void WlanFreeMemory(IntPtr memory);

    public static void Fill(NetSnapshot s)
    {
        if (WlanOpenHandle(2, IntPtr.Zero, out _, out var h) != 0) { s.WifiNote = "Wi-Fi service isn't running."; return; }
        try
        {
            if (WlanEnumInterfaces(h, IntPtr.Zero, out var list) != 0) return;
            try
            {
                // WLAN_INTERFACE_INFO_LIST: count, index, then 532-byte WLAN_INTERFACE_INFO items
                // (GUID 16 + description 512 + state 4). State 1 = connected.
                var count = Marshal.ReadInt32(list, 0);
                for (var i = 0; i < count; i++)
                {
                    var item = list + 8 + i * 532;
                    var state = Marshal.ReadInt32(item, 16 + 512);
                    if (state != 1) continue;
                    var guid = Marshal.PtrToStructure<Guid>(item);
                    ReadConnection(h, guid, s);
                    return;
                }
                s.WifiNote = "Wi-Fi isn't connected.";
            }
            finally { WlanFreeMemory(list); }
        }
        finally { WlanCloseHandle(h, IntPtr.Zero); }
    }

    private static void ReadConnection(IntPtr h, Guid guid, NetSnapshot s)
    {
        // RSSI (dBm) - doesn't reveal location, so Windows allows it without the location setting.
        if (WlanQueryInterface(h, ref guid, RssiOpcode, IntPtr.Zero, out _, out var r, IntPtr.Zero) == 0)
        {
            s.Rssi = Marshal.ReadInt32(r);
            WlanFreeMemory(r);
        }
        if (WlanQueryInterface(h, ref guid, ChannelNumber, IntPtr.Zero, out _, out var c, IntPtr.Zero) == 0)
        {
            s.Channel = Marshal.ReadInt32(c);
            WlanFreeMemory(c);
            s.Band = s.Channel <= 14 ? "2.4 GHz" : "5 GHz";
        }

        // WLAN_CONNECTION_ATTRIBUTES, read by offset:
        //   0 state, 4 mode, 8 profile name (512), 520 SSID length, 524 SSID (32), 556 BSS type,
        //   560 BSSID (6) + 2 padding, 568 PHY type, 572 PHY index, 576 signal quality (0-100),
        //   580 receive rate (kbps), 584 transmit rate (kbps)
        var err = WlanQueryInterface(h, ref guid, CurrentConnection, IntPtr.Zero, out var size, out var d, IntPtr.Zero);
        if (err == 0)
        {
            try
            {
                if (size >= 588)
                {
                    var len = Math.Clamp(Marshal.ReadInt32(d, 520), 0, 32);
                    var bytes = new byte[len];
                    Marshal.Copy(d + 524, bytes, 0, len);
                    s.Ssid = len > 0 ? Encoding.UTF8.GetString(bytes) : null;
                    s.SignalPercent = Math.Clamp(Marshal.ReadInt32(d, 576), 0, 100);
                    s.RxMbps = (uint)Marshal.ReadInt32(d, 580) / 1000.0;
                    s.TxMbps = (uint)Marshal.ReadInt32(d, 584) / 1000.0;
                }
            }
            finally { WlanFreeMemory(d); }
        }
        else if (err == ErrorAccessDenied)
        {
            s.WifiNote = "Windows hides the Wi-Fi name unless Settings > Privacy & security > Location > " +
                         "\"Let desktop apps access your location\" is on. Signal strength still works.";
        }

        // No percentage from Windows? Work it out from RSSI (-100 dBm = 0 %, -50 dBm = 100 %).
        if (s.SignalPercent == null && s.Rssi is int dbm)
            s.SignalPercent = Math.Clamp(2 * (dbm + 100), 0, 100);
    }
}
