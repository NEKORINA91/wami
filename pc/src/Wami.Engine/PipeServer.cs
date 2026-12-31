using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Wami.Shared;

namespace Wami.Engine;

/// <summary>
/// Local named pipe \\.\pipe\wami-engine.
///
/// Security (audit H-1): the engine must OWN the pipe name. Whenever WAMI has no live pipe instance,
/// the next one is created with FirstPipeInstance, which fails if any other program already holds
/// the name - WAMI then refuses to share it and logs an error, instead of quietly joining an
/// impostor's pipe. The dashboard also checks that whoever answers is the real WAMI service
/// (EngineClient.VerifyServer) before it sends anything, including the PIN. Signed-in users on this PC can connect (the PIN
/// protects the actual data and controls); connections from other computers on the
/// network are denied outright.
/// </summary>
public sealed class PipeServer : BackgroundService
{
    // Audit L-1: a request line may be at most 64 KB. The line is checked WHILE it's read,
    // so a program sending endless text without a line break can't fill up memory.
    private const int MaxLine = 64 * 1024;
    // Audit L-2: a connection that sends nothing for 10 minutes is closed (the dashboard
    // reconnects by itself), so idle or stuck clients can't hold the 8 pipe slots forever.
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(10);
    private int _live; // pipe instances WAMI currently holds (listening or connected)
    private readonly CommandHandler _handler;
    private readonly ILogger<PipeServer> _log;

    public PipeServer(CommandHandler handler, ILogger<PipeServer> log)
    {
        _handler = handler;
        _log = log;
    }

    private static PipeSecurity Security()
    {
        var sec = new PipeSecurity();
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            PipeAccessRights.ReadWrite, AccessControlType.Allow));
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        return sec;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            var counted = false;
            try
            {
                // No instance of ours alive = the name is free, so claim it exclusively.
                var options = PipeOptions.Asynchronous;
                if (Volatile.Read(ref _live) == 0) options |= PipeOptions.FirstPipeInstance;

                try
                {
                    server = NamedPipeServerStreamAcl.Create(Pipe.Name, PipeDirection.InOut,
                        maxNumberOfServerInstances: 8, PipeTransmissionMode.Byte,
                        options, 0, 0, Security());
                }
                catch (Exception ex) when ((options & PipeOptions.FirstPipeInstance) != 0 &&
                                           ex is UnauthorizedAccessException or IOException)
                {
                    _log.LogError("SECURITY: another program is holding WAMI's pipe name (\\.\\pipe\\{Name}). " +
                                  "WAMI will not share it. Retrying every 5 s.", Pipe.Name);
                    await Task.Delay(5000, ct);
                    continue;
                }

                Interlocked.Increment(ref _live);
                counted = true;
                await server.WaitForConnectionAsync(ct);
                var s = server;
                server = null;
                counted = false; // Serve() now owns the instance and the count
                _ = Task.Run(() => Serve(s, ct));
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Pipe accept failed");
                await Task.Delay(1000, ct).ContinueWith(_ => { });
            }
            finally
            {
                server?.Dispose();
                if (counted) Interlocked.Decrement(ref _live);
            }
        }
    }

    private async Task Serve(NamedPipeServerStream pipe, CancellationToken ct)
    {
        try { await ServeCore(pipe, ct); }
        finally { Interlocked.Decrement(ref _live); }
    }

    private async Task ServeCore(NamedPipeServerStream pipe, CancellationToken ct)
    {
        await using var _ = pipe;
        var reader = new LineReader(pipe, MaxLine);
        await using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };
        string? client = null;
        try
        {
            while (!ct.IsCancellationRequested && pipe.IsConnected)
            {
                string? line;
                using (var idle = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    idle.CancelAfter(IdleTimeout);
                    try { line = await reader.ReadLineAsync(idle.Token); }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested) { break; } // idle too long
                }
                if (line == null) break; // client left, or the line was too long

                // Which Windows account is this? (Windows only allows asking after the first read.)
                client ??= ClientAccount(pipe);

                Response resp;
                try
                {
                    var req = JsonSerializer.Deserialize<Request>(line, Pipe.Json);
                    resp = req == null ? Response.Fail("empty request") : _handler.Handle(req, client);
                }
                catch (JsonException) { resp = Response.Fail("bad json"); }
                catch (Exception ex)
                {
                    // Audit L-9: details go to wami.log only; the caller just learns that it failed.
                    _log.LogError(ex, "Command failed");
                    resp = Response.Fail("Something went wrong in WAMI's engine (details are in wami.log).");
                }

                await writer.WriteLineAsync(JsonSerializer.Serialize(resp, Pipe.Json));
            }
        }
        catch (IOException) { /* client went away */ }
        catch (OperationCanceledException) { }
    }

    /// <summary>
    /// Reads UTF-8 lines from the pipe with a hard size limit. Returns null when the client
    /// disconnects or a line goes over the limit (the connection is then closed).
    /// </summary>
    private sealed class LineReader
    {
        private readonly Stream _s;
        private readonly int _max;
        private readonly byte[] _buf = new byte[4096];
        private int _pos, _len;

        public LineReader(Stream s, int max) { _s = s; _max = max; }

        public async Task<string?> ReadLineAsync(CancellationToken ct)
        {
            using var line = new MemoryStream();
            while (true)
            {
                if (_pos == _len)
                {
                    _len = await _s.ReadAsync(_buf.AsMemory(0, _buf.Length), ct);
                    _pos = 0;
                    if (_len == 0) return null;
                }
                var nl = Array.IndexOf(_buf, (byte)'\n', _pos, _len - _pos);
                var end = nl < 0 ? _len : nl;
                if (line.Length + (end - _pos) > _max) return null;
                line.Write(_buf, _pos, end - _pos);
                _pos = nl < 0 ? _len : nl + 1;
                if (nl >= 0)
                {
                    var text = Encoding.UTF8.GetString(line.GetBuffer(), 0, (int)line.Length);
                    return text.EndsWith('\r') ? text[..^1] : text;
                }
            }
        }
    }

    /// <summary>
    /// The connecting Windows account's SID. The dashboard connects with "Identification" level,
    /// which lets the engine see who it is but never act as that user.
    /// </summary>
    private static string ClientAccount(NamedPipeServerStream pipe)
    {
        string? sid = null;
        try
        {
            pipe.RunAsClient(() =>
            {
                using var id = WindowsIdentity.GetCurrent(TokenAccessLevels.Query);
                sid = id.User?.Value;
            });
        }
        catch { }
        return sid ?? "unknown";
    }
}
