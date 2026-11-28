# WAMI — Who Ate My Internet

**WAMI** shows which app is using your internet, how fast, and when your connection really drops. It also gives you one-tap **Stream mode** and **Call mode**, which make everything else get out of the way.

It's built for a setup where a laptop runs on a phone hotspot with a capped mobile data plan. Every byte counts there, and "full bars" doesn't mean the internet works.

> Status: **v0.1 — PC engine + dashboard.** The Android phone agent and PC ↔ phone pairing are next (see [ROADMAP](docs/ROADMAP.md)).

---

## What it does (v0.1, Windows 11)

| | |
|---|---|
| **Live per-app speed** | Download/upload speed of every app, refreshed every second, with a 2-minute graph |
| **Who used it** | Data per app for today, yesterday, the last 7 days, and the last 30 days |
| **Day by day** | Compare days: data used, number of drops, and average ping |
| **Busy hours** | Ping, lost pings and drops for each hour of the day, so you can see when the tower is busy and the best time for big downloads |
| **Drop detector** | Logs every time the internet *really* stops working, how long it lasted, and **where it broke**: the phone ↔ internet side (tower / carrier) or the laptop ↔ phone side (hotspot Wi-Fi) |
| **Stream mode** | Your allowed apps (OBS, Chrome, games…) keep full speed. Windows Update gets slowed down. Any other app that tries to use the internet is blocked until you turn the mode off or restart. |
| **Call mode** | The same, but with your call apps allowed |
| **Pause an app** | Block one app by hand until you unpause it or restart the PC |
| **Owner lock** | The dashboard and every control need your owner PIN (5 wrong tries = 5-minute lockout). Only a Windows administrator can reset it. |

### Light by design
- The **engine** is a small Windows service. It reads Windows' own network counters (the same source as Resource Monitor), so there's no driver and no packet capture.
- The **dashboard** only does work while its window is open. When it's minimized or closed to the tray, it stops refreshing.
- The internet check is one tiny ping every 5 seconds, about 2.5 MB of data per day. You can change this in Settings.

### Private by design
- **Nothing leaves your PC.** No account, no cloud, no telemetry.
- WAMI only records **app name + bytes**: no websites, no URLs, no content.
- History is stored in `C:\ProgramData\WAMI`, which only administrators can open.

---

## Set up the repo (GitHub Desktop)

1. Unzip this folder somewhere, e.g. `Documents\GitHub\wami`.
2. In GitHub Desktop: **File → Add local repository…** → pick the folder → when it says "not a Git repository", click **create a repository** there.
3. Write a commit message like `Initial WAMI base`, then click **Commit to main**.
4. Click **Publish repository** (choose public or private).

After that, every push builds automatically on GitHub (**Actions** tab), so you'll know right away if something breaks.

## Install on your PC

1. Install the **.NET 10 SDK** if you don't have it (Visual Studio 2026 already includes it): https://dotnet.microsoft.com/download/dotnet/10.0
2. Open **PowerShell as administrator** inside the repo folder and run:
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\pc\scripts\install.ps1
   ```
3. WAMI opens. **Create your owner PIN**, and you're in.

Run the same command again any time to update to your latest code.

### 🛑 Emergency stop
If anything acts weird (an app can't connect, the internet seems blocked), use any of these:
- the **WAMI Emergency Stop** shortcut on your desktop
- **tray icon → Emergency stop**
- double-click **`pc\scripts\PANIC.cmd`** in the repo (works even if WAMI was never installed properly)

Click **Yes** when Windows asks for admin. It closes WAMI, **stops and disables the engine** (so it stays off after restarts), **removes every block**, and removes the Windows Update caps. It doesn't need your PIN or the engine, so it works even if WAMI is broken. Your history is kept. Run `install.ps1` again to turn WAMI back on.

**Uninstall:** `.\pc\scripts\uninstall.ps1` (add `-KeepHistory` to keep your data).
**Forgot your PIN:** `.\pc\scripts\reset-pin.ps1` (run it as administrator).

---

## Using it

- **Tray icon** (purple **W**): right-click it to switch Normal / Stream / Call mode, lock, or open the dashboard.
- **Live tab:** right-click an app → *Always allow in Stream mode* / *Call mode*. Use the **Pause** button to stop one app.
- **Allow a whole games folder:** in Settings, add a line like `D:\Games\` (with the backslash at the end).
- **Busy hours** needs a day or two of history before it means anything.

### Common reasons the hotspot feels slow
- **Closing the lid doesn't always stop the laptop.** Many Windows 11 laptops use *Modern Standby*: they stay online while "asleep" and keep downloading updates, Steam, or OneDrive syncs. Check *Who used it* the next morning.
- **Windows shares updates with other PCs** (Delivery Optimization). Stream/Call mode turns that off while the mode is on.
- **Set the hotspot as metered:** Settings → Network & internet → Wi-Fi → your hotspot → *Metered connection* ON. Windows then holds back big downloads by itself.
- **Full bars ≠ working internet.** If the *Drops* tab says "Carrier / tower" again and again at the same hours, the problem is the tower being busy, not your apps.

---

## Project layout

```
pc/
  src/Wami.Shared   messages between app and engine (pipe protocol)
  src/Wami.Engine   Windows service: traffic monitor, pings, history, modes, owner lock
  src/Wami.App      tray icon + dashboard (WPF)
  scripts/          install / uninstall / reset-pin
android/            phone agent (planned - Kotlin, Android 13)
docs/               architecture, phone pairing security design, roadmap
```

Read more: [Architecture](docs/ARCHITECTURE.md) · [Phone pairing & security](docs/PHONE-PAIRING.md) · [Roadmap](docs/ROADMAP.md)

## Known limits (v0.1)
- Blocking uses Windows Defender Firewall. If you use a third-party firewall, blocking won't work.
- "Slower but not blocked" for normal apps needs a packet-shaping driver (WinDivert). That's planned. For now, non-allowed apps are **blocked**, and only Windows Update is **slowed**.
- A blocked app's already-open TCP connections are cut. Some apps using QUIC/UDP (e.g. a video already playing) can take a few seconds to stop.

## License
MIT. See [LICENSE](LICENSE).
