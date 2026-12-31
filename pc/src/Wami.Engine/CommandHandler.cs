using System.Text.Json;
using Wami.Shared;

namespace Wami.Engine;

/// <summary>Answers requests from the dashboard. Everything except hello/setPin/unlock needs the owner token.</summary>
public sealed class CommandHandler
{
    private readonly OwnerAuth _auth;
    private readonly Store _store;
    private readonly EngineState _state;
    private readonly ModeController _modes;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly ILogger<CommandHandler> _log;
    private readonly TrafficMonitor _monitor;
    private readonly NetFixes _fixes;

    public CommandHandler(OwnerAuth auth, Store store, EngineState state, ModeController modes,
                          IHostApplicationLifetime lifetime, ILogger<CommandHandler> log, TrafficMonitor monitor, NetFixes fixes)
    {
        _auth = auth; _store = store; _state = state; _modes = modes; _lifetime = lifetime; _log = log; _monitor = monitor; _fixes = fixes;
    }

    /// <param name="client">The Windows account (SID) that sent the request - lockouts are per account.</param>
    public Response Handle(Request r, string client)
    {
        switch (r.Cmd)
        {
            case Cmd.Hello:
                return Response.Success(new HelloInfo
                {
                    Version = typeof(CommandHandler).Assembly.GetName().Version?.ToString(3) ?? "0",
                    HasPin = _auth.HasPin,
                });

            case Cmd.SetPin:
                return _auth.SetFirstPin(r.Arg("pin")) is { } e1 ? Response.Fail(e1) : Unlock(r.Arg("pin"), client);

            case Cmd.Unlock:
                return Unlock(r.Arg("pin"), client);
        }

        if (!_auth.Check(r.Token, client)) return Response.Fail("locked");

        switch (r.Cmd)
        {
            case Cmd.Lock:
                _auth.Lock(r.Token, client);
                return Response.Success();

            case Cmd.ChangePin:
                if (_auth.ChangePin(r.Arg("oldPin"), r.Arg("pin"), client) is { } e2) return Response.Fail(e2);
                return Unlock(r.Arg("pin"), client);

            case Cmd.Live:
                return Response.Success(_state.Live);

            case Cmd.Usage:
                if (!long.TryParse(r.Arg("from"), out var from) || !long.TryParse(r.Arg("to"), out var to))
                    return Response.Fail("from/to required");
                return Response.Success(_store.Usage(from, to));

            case Cmd.Daily:
                return Response.Success(_store.Daily(Days(r, 14)));

            case Cmd.Hourly:
                return Response.Success(_store.Hourly(Days(r, 7)));

            case Cmd.Drops:
                return Response.Success(_store.Drops(DateTimeOffset.UtcNow.AddDays(-Days(r, 7)).ToUnixTimeSeconds()));

            case Cmd.GetSettings:
                return Response.Success(_store.LoadSettings());

            case Cmd.SaveSettings:
            {
                var json = r.Arg("settings");
                if (json == null) return Response.Fail("settings required");
                WamiSettings? s;
                try { s = JsonSerializer.Deserialize<WamiSettings>(json, Pipe.Json); }
                catch (JsonException) { return Response.Fail("bad settings"); }
                if (s == null) return Response.Fail("bad settings");
                s.Normalize();
                _store.SaveSettings(s);
                _modes.UpdateSettings(s);
                return Response.Success(s);
            }

            case Cmd.SetMode:
            {
                var id = r.Arg("profile");
                if (string.IsNullOrEmpty(id) || id == "off") id = null;

                // Audit M-7: without per-app tracking a profile can't see (or block) anything,
                // so turning one on would only pretend to work.
                if (id != null && !_monitor.Running)
                    return Response.Fail("Per-app tracking isn't working right now, so a profile couldn't block anything. " +
                                         "Restart the PC (or Quit WAMI and open it again) and try once more.");

                return _modes.SetProfile(id) is { } e4 ? Response.Fail(e4) : Response.Success();
            }

            case Cmd.Shutdown:
            {
                // Quit WAMI completely. The engine stops normally (exit code 0), so Windows does NOT
                // restart it; stopping runs the usual cleanup (blocks lifted, Windows Update restored).
                // It starts again when the dashboard is opened (it starts the service), or at the next boot.
                _log.LogInformation("Quit requested by the owner");
                _ = Task.Run(async () => { await Task.Delay(500); _lifetime.StopApplication(); });
                return Response.Success();
            }

            case Cmd.Pause:
            {
                var path = r.Arg("path");
                if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
                    return Response.Fail("This app has no file path, so it can't be paused.");
                return _modes.Pause(path, _state.PidsFor(path)) is { } e3 ? Response.Fail(e3) : Response.Success();
            }

            case Cmd.NetFix:
                return _fixes.Start(r.Arg("kind")) is { } e5 ? Response.Fail(e5) : Response.Success(_fixes.Status);

            case Cmd.NetFixStatus:
                return Response.Success(_fixes.Status);

            case Cmd.Unpause:
            {
                var path = r.Arg("path");
                if (string.IsNullOrWhiteSpace(path)) return Response.Fail("path required");
                _modes.Unpause(path);
                return Response.Success();
            }
        }

        return Response.Fail($"unknown command '{r.Cmd}'");
    }

    private Response Unlock(string? pin, string client)
    {
        var (token, weak, err) = _auth.Unlock(pin, client);
        return token == null
            ? Response.Fail(err ?? "Wrong PIN.")
            : Response.Success(new UnlockResult
            {
                Token = token,
                ExpiresInMinutes = (int)OwnerAuth.SessionIdle.TotalMinutes,
                WeakPin = weak,
            });
    }

    private static int Days(Request r, int fallback) =>
        int.TryParse(r.Arg("days"), out var d) ? Math.Clamp(d, 1, 365) : fallback;
}
