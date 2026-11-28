# WAMI architecture

```
                 ┌──────────────────────── PC (Windows 11) ────────────────────────┐
                 │                                                                  │
 Windows kernel  │   WamiEngine.exe  (Windows service, runs as SYSTEM)              │
 network events ─┼─▶  TrafficMonitor  per-process bytes (ETW, no driver)            │
                 │    ProcessNames    pid → chrome.exe + path                       │
 ping phone  ◀───┼──  Prober          hotspot ping + internet ping → drops, quality │
 ping 1.1.1.1 ◀──┼──                                                                │
                 │    ModeController  Stream / Call / Pause                         │
 Firewall rules ◀┼──    ├ Firewall      block rules (group "WAMI")                  │
 TCP table     ◀─┼──    ├ TcpKiller     cut already-open connections                │
 DO registry   ◀─┼──    └ WU throttle   cap Windows Update, stop P2P upload         │
                 │    Store           SQLite, per-minute history                    │
                 │    OwnerAuth       PIN hash, lockout, session tokens             │
                 │    PipeServer      \\.\pipe\wami-engine  (local only)            │
                 │            ▲                                                     │
                 │            │ JSON lines (token on every owner command)           │
                 │            ▼                                                     │
                 │   WAMI.exe  (tray + dashboard, WPF, runs as you)                 │
                 └──────────────────────────────────────────────────────────────────┘

                 ┌──────── Phone (Android 13) — planned ────────┐
                 │  WAMI agent: signal, cell, drops, per-app,   │◀── paired, signed commands
                 │  local-VPN blocker, hotspot totals           │──▶ reports to the PC over the hotspot
                 └──────────────────────────────────────────────┘
```

## Why it's split in two
- **Engine = service.** It needs admin rights (kernel network events, firewall). It has to keep running when the dashboard is closed, so the history has no gaps. It starts with Windows, even before you sign in.
- **App = normal user program.** It needs no admin rights and only runs while you're looking at it. Closing the window sends it to the tray; *Exit* closes the app but the engine keeps watching.

## Heartbeat (Engine.cs)
| every | what |
|---|---|
| 1 s | read per-app bytes → live speeds → let Stream/Call mode block new apps → publish snapshot |
| 5 s (setting) | ping the phone + ping the internet → state (Online / CarrierProblem / HotspotProblem) |
| 1 min | save that minute to SQLite (bytes per app, ping stats) |
| 1 day | delete history older than *Keep history* days |

## How drops are diagnosed
Two failed internet checks in a row (≈10 s) = a drop. At that moment:
- the **phone answers but the internet doesn't** → `CarrierProblem` (tower busy, Hutch side, 4G↔3G switch)
- the **phone doesn't answer either** → `HotspotProblem` (the Wi-Fi link between laptop and phone)
- **not connected to Wi-Fi at all** → `HotspotProblem`

## What counts as "internet"
Only traffic where one side is a public IP address. Laptop ↔ phone, LAN, loopback and multicast traffic are ignored, so the numbers match what eats your data plan.

## Stream / Call mode rules
1. On the mode's allow list (exe name, or a folder ending in `\`) → full speed.
2. Part of Windows (`C:\Windows\…`, Defender) or WAMI itself → never blocked. Windows Update gets capped instead (Delivery Optimization policy, restored afterwards).
3. Anything else that uses the internet while the mode is on → firewall block rule + its open TCP connections cut.
4. Mode off / engine start → every `WAMI` rule removed. So "blocked until I restart" really means that.

## Owner lock
- PIN → PBKDF2-SHA256 (200k iterations, random salt), stored in `C:\ProgramData\WAMI` (SYSTEM + Administrators only).
- `unlock` returns a random 256-bit token that expires after 30 minutes idle. Every command except `hello`/`setPin`/`unlock` needs it.
- 5 wrong PINs → 5-minute lockout.
- The pipe denies network logons, so other computers can't connect to it.
- Reset only with `WamiEngine.exe --reset-pin`, which needs administrator rights.

## Tech
C# / .NET 10, Microsoft.Diagnostics.Tracing.TraceEvent (ETW), Microsoft.Data.Sqlite, WPF + WinForms NotifyIcon. No other dependencies.
