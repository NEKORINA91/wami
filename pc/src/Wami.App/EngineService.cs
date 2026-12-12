using System;
using System.Runtime.InteropServices;

namespace Wami.App;

/// <summary>
/// Starts the WAMI engine service when the dashboard opens, without an admin prompt.
/// The installer lets signed-in users START (only start - not stop or change) the WAMI service,
/// so after "Quit WAMI completely" you just open WAMI, type your PIN and you're in.
/// </summary>
public static class EngineService
{
    public enum Result
    {
        Running,        // was already running
        Started,        // we just started it
        Disabled,       // turned off by Emergency stop - needs "Turn WAMI back on" (admin)
        NeedsAdmin,     // older install without the start permission - needs the admin prompt once
        NotInstalled,
        Failed,
    }

    private const uint SC_MANAGER_CONNECT = 0x0001;
    private const uint SERVICE_QUERY_STATUS = 0x0004;
    private const uint SERVICE_START = 0x0010;
    private const uint SERVICE_RUNNING = 0x00000004;
    private const uint SERVICE_START_PENDING = 0x00000002;
    private const int ERROR_ACCESS_DENIED = 5;
    private const int ERROR_SERVICE_ALREADY_RUNNING = 1056;
    private const int ERROR_SERVICE_DISABLED = 1058;
    private const int ERROR_SERVICE_DOES_NOT_EXIST = 1060;

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS
    {
        public uint ServiceType, CurrentState, ControlsAccepted, Win32ExitCode,
                    ServiceSpecificExitCode, CheckPoint, WaitHint;
    }

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenSCManagerW(string? machine, string? database, uint access);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenServiceW(IntPtr scm, string name, uint access);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool QueryServiceStatus(IntPtr service, out SERVICE_STATUS status);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool StartServiceW(IntPtr service, uint argc, IntPtr argv);

    [DllImport("advapi32.dll")]
    private static extern bool CloseServiceHandle(IntPtr handle);

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS_PROCESS
    {
        public uint ServiceType, CurrentState, ControlsAccepted, Win32ExitCode,
                    ServiceSpecificExitCode, CheckPoint, WaitHint, ProcessId, ServiceFlags;
    }

    private const int SC_STATUS_PROCESS_INFO = 0;

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool QueryServiceStatusEx(IntPtr service, int infoLevel,
        out SERVICE_STATUS_PROCESS buffer, int bufSize, out int bytesNeeded);

    /// <summary>
    /// Process ID of the WAMI service, as Windows' Service Control Manager reports it,
    /// or 0 if it isn't running. Only Windows starts that process, from the admin-only install
    /// folder, so a matching PID proves the dashboard is talking to the real engine (audit H-1).
    /// </summary>
    public static uint ServiceProcessId()
    {
        var scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero) return 0;
        try
        {
            var svc = OpenServiceW(scm, "WAMI", SERVICE_QUERY_STATUS);
            if (svc == IntPtr.Zero) return 0;
            try
            {
                // ProcessId is non-zero whenever the service process exists (starting, running or stopping).
                return QueryServiceStatusEx(svc, SC_STATUS_PROCESS_INFO, out var st,
                           Marshal.SizeOf<SERVICE_STATUS_PROCESS>(), out _)
                    ? st.ProcessId : 0;
            }
            finally { CloseServiceHandle(svc); }
        }
        finally { CloseServiceHandle(scm); }
    }

    public static Result TryStart()
    {
        var scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero) return Result.Failed;
        try
        {
            // Ask for start + status; if the start right isn't granted (older install), ask for status only.
            var svc = OpenServiceW(scm, "WAMI", SERVICE_QUERY_STATUS | SERVICE_START);
            var canStart = svc != IntPtr.Zero;
            if (!canStart)
            {
                var err = Marshal.GetLastWin32Error();
                if (err == ERROR_SERVICE_DOES_NOT_EXIST) return Result.NotInstalled;
                if (err != ERROR_ACCESS_DENIED) return Result.Failed;
                svc = OpenServiceW(scm, "WAMI", SERVICE_QUERY_STATUS);
                if (svc == IntPtr.Zero) return Result.Failed;
            }
            try
            {
                if (QueryServiceStatus(svc, out var st) &&
                    (st.CurrentState == SERVICE_RUNNING || st.CurrentState == SERVICE_START_PENDING))
                    return Result.Running;

                if (!canStart) return Result.NeedsAdmin;
                if (StartServiceW(svc, 0, IntPtr.Zero)) return Result.Started;

                return Marshal.GetLastWin32Error() switch
                {
                    ERROR_SERVICE_ALREADY_RUNNING => Result.Running,
                    ERROR_SERVICE_DISABLED => Result.Disabled,
                    ERROR_ACCESS_DENIED => Result.NeedsAdmin,
                    _ => Result.Failed,
                };
            }
            finally { CloseServiceHandle(svc); }
        }
        finally { CloseServiceHandle(scm); }
    }
}
