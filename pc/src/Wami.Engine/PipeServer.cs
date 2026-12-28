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
    private const int MaxLine = 256 * 1024;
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
        using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
        await using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };
        string? client = null;
        try
        {
            while (!ct.IsCancellationRequested && pipe.IsConnected)
            {
                var line = await reader.ReadLineAsync(ct);
                if (line == null) break;
                if (line.Length > MaxLine) break;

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
                    _log.LogError(ex, "Command failed");
                    resp = Response.Fail("engine error: " + ex.Message);
                }

                await writer.WriteLineAsync(JsonSerializer.Serialize(resp, Pipe.Json));
            }
        }
        catch (IOException) { /* client went away */ }
        catch (OperationCanceledException) { }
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
