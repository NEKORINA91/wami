# WAMI architecture

```
                 ┌──────────────────────── PC (Windows 11) ────────────────────────┐
                 │                                                                  │
 Windows kernel  │   WamiEngine.exe  (Windows service, runs as SYSTEM)              │
 network events ─┼─▶  TrafficMonitor  per-process bytes (ETW, no driver)            │
                 │    ProcessNames    pid → chrome.exe + path                       │
 ping phone  ◀───┼──  Prober          hotspot ping + internet ping → drops, quality │
 ping 1.1.1.1 ◀──┼──                                                                │
                 │    ModeController  profiles (Stream/Call/Gaming/yours) / Pause   │
 Firewall rules ◀┼──    ├ Firewall      block rules (group "WAMI")                  │
 TCP table     ◀─┼──    ├ TcpKiller     cut already-open connections                │
 DO registry   ◀─┼──    └ WU throttle   cap Windows Update, stop P2P upload         │
                 │    Store           SQLite, per-minute history                    │
                 │    OwnerAuth       PIN hash, lockout, session tokens             │
                 │    NetFixes        Tools: flush DNS / renew IP / restart Wi-Fi   │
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

## Profile rules (Stream, Call, Gaming, your own)
1. On the profile's allow list (exe name, or a folder ending in `\`) → full speed.
2. Never blocked: part of Windows (`C:\Windows\…` except folders normal users can write to, like `Temp` and `Tasks`), Microsoft Defender (its exact folders), WAMI itself, and VPN apps (WARP, WireGuard, OpenVPN, Tailscale, NordVPN, Proton...). Windows Update gets capped instead (Delivery Optimization policy, saved exactly and restored afterwards).
3. Anything else that uses the internet while the profile is on → firewall block rule (`WAMI block: app.exe [8-character path code] in/out`) + its open IPv4 TCP connections cut.
4. Every 15 s the engine checks each blocked app still has its rules; missing ones are added back, or the app leaves the "Blocked right now" list.
5. Profile off / engine start → every `WAMI` rule removed. So "blocked until I restart" really means that.

## Owner lock
- PIN (6-64 characters, easy ones refused) → PBKDF2-SHA256 (200k iterations, random salt), stored in `C:\ProgramData\WAMI` (SYSTEM + Administrators only).
- `unlock` returns a random 256-bit token that expires after 30 minutes idle and only works for the Windows account that unlocked. Every command except `hello`/`setPin`/`unlock` needs it.
- Wrong PINs are counted per Windows account: 5 free tries, then 1, 2, 4, 8... minutes (max 24 h), saved across restarts. Changing the PIN needs the current PIN.
- The pipe denies network logons, reads at most 64 KB per request and closes connections idle for 10 minutes. The dashboard checks it's talking to the real WAMI service.
- Reset only with `WamiEngine.exe --reset-pin` (service stopped), which needs administrator rights.

## Tools tab
- Runs in the dashboard (as you): Wi-Fi signal (Native Wi-Fi API), network details, health check (pings + one DNS lookup), ping test, speed test (speed.cloudflare.com, only on Start), report.
- Runs in the engine (admin): Flush DNS, Renew IP, Restart Wi-Fi - in the background, the dashboard polls `netFixStatus`. The engine picks the internet adapter itself; Windows tools are started with argument lists, never a shell.

## Tech
C# / .NET 10, Microsoft.Diagnostics.Tracing.TraceEvent (ETW), Microsoft.Data.Sqlite, WPF + WinForms NotifyIcon. No other dependencies.
