using System.Runtime.InteropServices;

namespace Wami.Engine;

/// <summary>
/// Firewall rules only stop NEW connections. A download that's already running keeps going,
/// so after blocking an app we also cut its open TCP connections (IPv4). The app sees
/// "connection lost", tries to reconnect, and the new firewall rule stops it.
/// </summary>
public static class TcpKiller
{
    private const int AF_INET = 2;
    private const int TCP_TABLE_OWNER_PID_ALL = 5;
    private const uint MIB_TCP_STATE_ESTAB = 5;
    private const uint MIB_TCP_STATE_DELETE_TCB = 12;

    [StructLayout(LayoutKind.Sequential)]
    private struct MIB_TCPROW_OWNER_PID
    {
        public uint State, LocalAddr, LocalPort, RemoteAddr, RemotePort, OwningPid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MIB_TCPROW
    {
        public uint State, LocalAddr, LocalPort, RemoteAddr, RemotePort;
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool sort, int af, int tableClass, uint reserved);

    [DllImport("iphlpapi.dll")]
    private static extern uint SetTcpEntry(ref MIB_TCPROW row);

    public static int KillConnections(IReadOnlySet<int> pids)
    {
        if (pids.Count == 0) return 0;
        int size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, AF_INET, TCP_TABLE_OWNER_PID_ALL, 0);
        if (size <= 0) return 0;

        size += 4096; // table may grow between calls
        var buf = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedTcpTable(buf, ref size, false, AF_INET, TCP_TABLE_OWNER_PID_ALL, 0) != 0) return 0;

            var count = Marshal.ReadInt32(buf);
            var rowSize = Marshal.SizeOf<MIB_TCPROW_OWNER_PID>();
            var killed = 0;
            for (var i = 0; i < count; i++)
            {
                var r = Marshal.PtrToStructure<MIB_TCPROW_OWNER_PID>(buf + 4 + i * rowSize);
                if (r.State != MIB_TCP_STATE_ESTAB || !pids.Contains((int)r.OwningPid)) continue;

                var row = new MIB_TCPROW
                {
                    State = MIB_TCP_STATE_DELETE_TCB,
                    LocalAddr = r.LocalAddr, LocalPort = r.LocalPort,
                    RemoteAddr = r.RemoteAddr, RemotePort = r.RemotePort,
                };
                if (SetTcpEntry(ref row) == 0) killed++;
            }
            return killed;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }
}
