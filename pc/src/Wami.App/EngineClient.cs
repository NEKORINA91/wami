using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Wami.Shared;

namespace Wami.App;

/// <summary>
/// Talks to the WAMI engine service over the local named pipe.
/// Before anything is sent (including the PIN), it checks that the program answering on the pipe
/// is the real WAMI service and not an impostor that grabbed the pipe name (audit H-1).
/// </summary>
public sealed class EngineClient : IDisposable
{
    public const string ImpostorError =
        "Security warning: something other than WAMI's engine is answering. Nothing was sent - your PIN is safe. " +
        "Restart the PC; if this keeps happening, run the Emergency stop and reinstall WAMI.";

    private sealed class EngineIdentityException : Exception
    {
        public EngineIdentityException(string message) : base(message) { }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint serverPid);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private NamedPipeClientStream? _pipe;
    private StreamReader? _reader;
    private StreamWriter? _writer;

    /// <summary>Owner session token from Unlock. Null = locked.</summary>
    public string? Token { get; set; }

    public bool Unlocked => Token != null;

    public async Task<Response> SendAsync(string cmd, Dictionary<string, string>? args = null)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    await EnsureConnectedAsync().ConfigureAwait(false);
                    var req = new Request { Cmd = cmd, Token = Token, Args = args };
                    await _writer!.WriteLineAsync(JsonSerializer.Serialize(req, Pipe.Json)).ConfigureAwait(false);
                    var line = await _reader!.ReadLineAsync().ConfigureAwait(false);
                    if (line == null) throw new IOException("Engine closed the connection.");

                    var resp = JsonSerializer.Deserialize<Response>(line, Pipe.Json) ?? Response.Fail("Bad reply from engine.");
                    if (!resp.Ok && resp.Error == "locked") Token = null;
                    return resp;
                }
                catch (EngineIdentityException)
                {
                    Reset();
                    Token = null; // never keep talking to something we don't trust
                    return Response.Fail(ImpostorError);
                }
                catch (Exception ex)
                {
                    Reset();
                    if (attempt >= 1)
                        return Response.Fail("Can't reach the WAMI engine - is the WAMI service running? (" + ex.Message + ")");
                }
            }
        }
        finally { _gate.Release(); }
    }

    public Task<Response> SendAsync(string cmd, string key, string value) =>
        SendAsync(cmd, new Dictionary<string, string> { [key] = value });

    private async Task EnsureConnectedAsync()
    {
        if (_pipe is { IsConnected: true }) return;
        Reset();
        // "Identification": the engine may see which Windows account is asking (for per-account
        // PIN lockouts) but can never act as this user.
        _pipe = new NamedPipeClientStream(".", Pipe.Name, PipeDirection.InOut, PipeOptions.Asynchronous,
            System.Security.Principal.TokenImpersonationLevel.Identification);
        try
        {
            await _pipe.ConnectAsync(2000).ConfigureAwait(false);
        }
        catch (UnauthorizedAccessException)
        {
            // WAMI's real engine always lets signed-in users connect. "Access denied" means some
            // other program is holding WAMI's pipe name (audit H-1) - treat it as an impostor.
            throw new EngineIdentityException("Access to WAMI's pipe was refused by its current owner.");
        }
        VerifyServer(_pipe);
        _reader = new StreamReader(_pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
        _writer = new StreamWriter(_pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };
    }

    /// <summary>The answering process must be the process Windows started as the WAMI service.</summary>
    private static void VerifyServer(NamedPipeClientStream pipe)
    {
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var serverPid))
            throw new EngineIdentityException("Couldn't identify the program answering on WAMI's pipe.");

        var servicePid = EngineService.ServiceProcessId();
#if DEBUG
        // Developer builds may talk to an engine started by hand (not as the service).
        if (servicePid == 0 && Environment.GetEnvironmentVariable("WAMI_DEV_ENGINE") == "1") return;
#endif
        if (servicePid == 0 || serverPid != servicePid)
            throw new EngineIdentityException($"Pipe answered by process {serverPid}, WAMI service is {servicePid}.");
    }

    private void Reset()
    {
        try { _reader?.Dispose(); } catch { }
        try { _writer?.Dispose(); } catch { }
        try { _pipe?.Dispose(); } catch { }
        _reader = null; _writer = null; _pipe = null;
    }

    public void Dispose() => Reset();
}
