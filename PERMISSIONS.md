# What WAMI is allowed to do, and why

WAMI has two parts. Think of a shop: the **engine** is the worker in the back room with the keys
(it needs them to do the job), and the **dashboard** is the counter you talk to. The counter
can't open anything by itself - it can only ask the worker, and only after you show your PIN.

## The engine - `WamiEngine.exe` (Windows service, runs as SYSTEM)

| What it does | Why it needs it | Undone when |
|---|---|---|
| Reads Windows' own network events (ETW kernel trace "WAMI-Net") | To see how much data each program uses. Same data Resource Monitor shows. No driver is installed. | WAMI stops |
| Adds/removes **Windows Firewall** rules (group `WAMI`, names `WAMI block: app.exe [code] in/out`) | Profiles (Stream, Call, Gaming, yours) and Pause block apps this way | The profile ends, Pause is lifted, the engine starts, Emergency Stop, uninstall |
| Closes open TCP connections of a blocked app (IPv4) | So a blocked app stops right away instead of finishing a big download | - |
| Writes 3 values under `HKLM\SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization` | Slows Windows Update while a profile is on (instead of blocking it). The old values are saved first, exactly as they were | The profile ends, the next engine start after a crash, Emergency Stop, uninstall. If WAMI created the key, it deletes it again when empty |
| Restarts the Delivery Optimization service (`DoSvc`) | So the new speed cap applies now | - |
| Sends a small ping every few seconds to 1.1.1.1 (and 8.8.8.8 if that fails) and to your phone/router | To notice drops and tell whether it's the tower or the hotspot link | - |
| Runs `ipconfig /flushdns`-style flush, `ipconfig /release` + `/renew`, `netsh interface set interface ... disabled/enabled` | Only when you press Flush DNS, Renew IP or Restart Wi-Fi on the Tools tab. Only on the adapter your internet uses; WAMI picks it itself | Restart Wi-Fi always switches the adapter back on (and tries twice) |
| Keeps its data in `C:\ProgramData\WAMI` | History database, settings, PIN hash, log. Locked to SYSTEM + Administrators; WAMI refuses to use the folder if someone else made it or turned it into a link | Uninstall deletes it |
| Opens the local pipe `\\.\pipe\wami-engine` | So the dashboard can talk to it. Signed-in users on this PC can connect; other computers can't. Everything except "hello" and "unlock" needs your owner PIN session | WAMI stops |

**Never blocked by a profile:** Windows' own programs (except a few folders normal users can write
to, like `C:\Windows\Temp`), Microsoft Defender, WAMI itself, and VPN apps (Cloudflare WARP,
WireGuard, OpenVPN, Tailscale, NordVPN, Proton VPN, ExpressVPN, Mullvad, Surfshark and others).

## The dashboard and tray - `WAMI.exe` (runs as you, no admin rights)

| What it does | Why |
|---|---|
| Reads your Wi-Fi signal (Windows Native Wi-Fi API) and network details (IP, mask, gateway, DNS, MAC) | For the Tools tab. On newer Windows 11 the Wi-Fi *name* is only shown if "Let desktop apps access your location" is on - WAMI doesn't need it and never asks for your location |
| Pings and one DNS lookup when you press Check now / Ping | Health check and ping test |
| Downloads/uploads test data from speed.cloudflare.com | Only when you press Start on the Speed test |
| Saves your look (night/day) and signal spots in `HKCU\Software\WAMI` | Your choices, for your Windows account. Removed on uninstall |
| Can **start** the WAMI service (not stop or change it) | So opening WAMI after "Quit" just asks for your PIN. The installer gives signed-in users only this one right on the service |
| Opens links (GitHub, YouTube) in your browser | Only when you click them |

## The installer
Needs administrator rights once, to install the service and put WAMI in `C:\Program Files\WAMI`.
The uninstaller removes the service, every `WAMI` firewall rule, the Windows Update values it set,
`C:\ProgramData\WAMI`, `HKCU\Software\WAMI` and its shortcuts.

## Who can do what
| | Owner (knows the PIN) | Another Windows account on this PC | A Windows administrator |
|---|---|---|---|
| See the dashboard, history, Tools | yes | no (needs the PIN) | can reset the PIN |
| Switch profiles, Pause, settings, fixes | yes | no | can reset the PIN |
| Emergency Stop | yes | yes (it only turns WAMI off) | yes |
| Lock the owner out with wrong PINs | - | no: wrong tries are counted per Windows account | - |
