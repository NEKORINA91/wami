using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Wami.Shared;

namespace Wami.Engine;

/// <summary>
/// Local named pipe \\.\pipe\wami-engine. Signed-in users on this PC can connect (the PIN
/// protects the actual data and controls); connections from other computers on the
/// network are denied outright.
/// </summary>
public sealed class PipeServer : BackgroundService
{
    private const int MaxLine = 256 * 1024;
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
            try
            {
                server = NamedPipeServerStreamAcl.Create(Pipe.Name, PipeDirection.InOut,
                    maxNumberOfServerInstances: 8, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous, 0, 0, Security());
                await server.WaitForConnectionAsync(ct);
                var s = server;
                server = null;
                _ = Task.Run(() => Serve(s, ct), ct);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Pipe accept failed");
                await Task.Delay(1000, ct).ContinueWith(_ => { });
            }
            finally { server?.Dispose(); }
        }
    }

    private async Task Serve(NamedPipeServerStream pipe, CancellationToken ct)
    {
        await using var _ = pipe;
        using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
        await using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };
        try
        {
            while (!ct.IsCancellationRequested && pipe.IsConnected)
            {
                var line = await reader.ReadLineAsync(ct);
                if (line == null) break;
                if (line.Length > MaxLine) break;

                Response resp;
                try
                {
                    var req = JsonSerializer.Deserialize<Request>(line, Pipe.Json);
                    resp = req == null ? Response.Fail("empty request") : _handler.Handle(req);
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
}
