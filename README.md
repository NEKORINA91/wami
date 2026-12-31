# WAMI — Who Ate My Internet

**WAMI** shows which app is using your internet, how fast, and when your connection really drops. It also gives you one-tap **profiles** (Stream, Call, Gaming, or your own), which make everything else get out of the way.

It's built for a setup where a laptop runs on a phone hotspot with a capped mobile data plan. Every byte counts there, and "full bars" doesn't mean the internet works.

> Status: **v0.8 pre-beta — Windows app** (NekoLunarPopC look, profiles, Tools tab). v1.0 is next, then the Android phone agent (see [ROADMAP](docs/ROADMAP.md) and [CHANGELOG](CHANGELOG.md)).

---

## What it does

| | |
|---|---|
| **Live per-app speed** | Download/upload speed of every app, refreshed every second, with a 2-minute graph |
| **Who used it** | Data per app for today, yesterday, the last 7 days, and the last 30 days |
| **Day by day** | Compare days: data used, number of drops, and average ping |
| **Busy hours** | Ping, lost pings and drops for each hour of the day, so you can see when the tower is busy and the best time for big downloads |
| **Drop detector** | Logs every time the internet *really* stops, how long it lasted, and **where it broke**: the tower/carrier side, or the Wi-Fi link to your hotspot |
| **Profiles** | Stream, Call and Gaming come ready-made, and you can make your own (e.g. "Office"). Switch one on: its apps keep full speed, Windows Update gets slowed down, and any other app that tries to use the internet is blocked until you switch back or restart. |
| **App picker** | Pick apps and games from a list (Start menu, running apps, Steam, Epic) instead of typing exe names. For games, WAMI allows the whole game folder so the launcher *and* the game both work. |
| **"Blocked right now"** | If something stops working while a profile is on, it shows up with an **Allow** button |
| **Pause an app** | Block one app by hand until you unpause it or restart |
| **Owner lock** | The dashboard and every control need your owner PIN |
| **Emergency stop** | One click turns WAMI fully off and removes every block |
| **Tools tab** | One-click network health check (tells you if it's your Wi-Fi, the tower, or DNS), a **signal check** where you save spots like "Hall" and "My room" and compare them, **Flush DNS / Renew IP / Restart Wi-Fi** without typing into CMD, your IP, mask, gateway and DNS (hidden until you click Show), a ping test, a speed test, and a **network report** you can save |

Light: the engine reads Windows' own network counters (no driver), and the dashboard only runs while it's open. Private: nothing about you ever leaves your PC (see [PRIVACY](PRIVACY.md)); the speed test only talks to Cloudflare when you press Start. Looks like Nekorina91's NekoLunarPopC style, with a snowy night and a sakura day look.

---

## Install (for everyone)

1. Go to **[Releases](../../releases)** and download the latest `WAMI-Setup-x.y.z.exe`.
2. Run it. Windows may show **"Windows protected your PC"** because the app isn't code-signed (signing certificates cost money). Click **More info → Run anyway**.
3. Accept the **Terms of use** (short and plain: [TERMS](TERMS.md)), finish, and WAMI opens. **Create your owner PIN** (6+ characters). Done.

**Check your download (optional):** each release has `SHA256SUMS.txt`. In PowerShell run `Get-FileHash .\WAMI-Setup-x.y.z.exe` and compare the code with the one in that file.

**Uninstall:** Windows **Settings → Apps → Installed apps → WAMI → Uninstall**. It stops and removes the service, removes every firewall rule and Windows Update cap it made, and deletes all its data (history, settings, PIN, log). Nothing of WAMI is left behind.

### 🛑 Emergency stop
If anything acts weird (an app can't connect, the internet seems blocked), use any of these:
- **Start menu → WAMI Emergency Stop** (or the desktop shortcut)
- **tray icon → Emergency stop**
- in the repo: double-click **`pc\scripts\PANIC.cmd`**

Click **Yes** when Windows asks for admin. It closes WAMI, stops and **disables** the engine (so it stays off after restarts), and removes every block and Windows Update cap. It doesn't need the engine or your PIN, so it works even if WAMI is broken. To turn WAMI back on, open WAMI and click **Turn WAMI back on**. More help: [RECOVERY](RECOVERY.md).

---

## Using it

- **Tray icon** (the **Wi** icon): right-click it to switch profiles, lock, **Quit WAMI completely**, emergency stop, or open the dashboard.
- **Quit vs Emergency stop:** *Quit* (needs your PIN) is the normal off switch. It lifts every block and WAMI stops; just open WAMI and type your PIN to start it again. *Emergency stop* is only for when WAMI itself misbehaves.
- **Night / day:** the sun/moon button switches between snowy night and sakura day. Until you pick one, it follows Windows.
- **Profiles → pick a profile → + Add apps or games…**: pick from the list. Can't find a game? Start it first, and it appears under *Running*. You can also browse for an .exe or a folder.
- **A game doesn't connect while Stream is on?** The Live tab shows **Blocked right now: game.exe [Allow]**. Click Allow and it works immediately.
- **🔒 Lock** locks the dashboard. It needs your PIN to open again, like Win+L but just for WAMI. Modes keep running while it's locked.
- **Busy hours** needs a day or two of history before it means anything.
- **Tools → Signal check:** this measures the Wi-Fi between your laptop and the phone. Put the phone where you'd keep it, sit where you use the laptop, wait 5 seconds, then **Save this spot**. Try a few places and WAMI marks the best one. (The phone's own 4G bars can only be read on the phone.)
- **Tools → Quick fixes:** try **Flush DNS** first (safe, instant), then **Renew IP**, then **Restart Wi-Fi** (you're offline about 10 seconds).
- **VPNs are never blocked** by a profile (Cloudflare WARP, WireGuard, NordVPN, Proton VPN...). Blocking a VPN that's connected would cut your whole internet.

### Common reasons the hotspot feels slow
- **Closing the lid doesn't always stop the laptop.** Many Windows 11 laptops use *Modern Standby*: they stay online while "asleep" and keep downloading updates, Steam, or OneDrive syncs. Check *Who used it* the next morning.
- **Windows shares updates with other PCs** (Delivery Optimization). Any profile turns that off while it's on.
- **Set the hotspot as metered:** Settings → Network & internet → Wi-Fi → your hotspot → *Metered connection* ON.
- **Full bars ≠ working internet.** If *Drops* says "Carrier / tower" again and again at the same hours, the tower is busy. It's not your apps.

---

## For developers

**Build:** open `pc\Wami.sln` in Visual Studio 2022/2026 (with the *.NET desktop development* workload) or VS Code + C# Dev Kit. Needs the .NET 10 SDK.

**Install your own build** (admin PowerShell, in the repo folder):
```powershell
powershell -ExecutionPolicy Bypass -File .\pc\scripts\install.ps1
```
Remove it with `pc\scripts\uninstall.ps1`. Forgot the PIN: `pc\scripts\reset-pin.ps1`.

**Making a release (installer):** in GitHub Desktop open **History**, right-click the latest commit, choose **Create Tag…** and name it e.g. `v0.2.0`, then click **Push origin**. GitHub Actions builds `WAMI-Setup-0.2.0.exe` and attaches it to a new Release. To build the installer locally instead, install [Inno Setup](https://jrsoftware.org/isdl.php) (6 or newer) and run `installer\build-installer.ps1`.

```
pc/src/Wami.Shared   messages between app and engine
pc/src/Wami.Engine   Windows service: traffic monitor, pings, history, modes, owner lock
pc/src/Wami.App      tray icon + dashboard (WPF), app picker, themes
pc/scripts/          dev install / uninstall / reset-pin / emergency stop
installer/           Inno Setup script + uninstall cleanup
android/             phone agent (planned)
docs/                architecture, phone pairing security design, roadmap
```

Read more: [Architecture](docs/ARCHITECTURE.md) · [Phone pairing & security](docs/PHONE-PAIRING.md) · [Roadmap](docs/ROADMAP.md) · [Privacy](PRIVACY.md) · [Security](SECURITY.md)

## Known limits
- Blocking uses Windows Defender Firewall. If you use a third-party firewall, blocking won't work.
- "Slower but not blocked" for normal apps is planned (it needs a packet-shaping driver). For now, apps that aren't allowed are **blocked**, and only Windows Update is **slowed**.
- An app already streaming over QUIC/UDP can take a few seconds to stop after it's blocked.
- On newer Windows 11, the Wi-Fi network *name* is only shown to apps when *Settings → Privacy & security → Location → Let desktop apps access your location* is on. Signal strength works either way.
- The speed test measures the whole path to Cloudflare, so it shows what your hotspot + carrier give you right now, not a fixed "line speed".

## Responsible use & disclaimer
- Only install and use WAMI on devices you own or are allowed to manage. It's built to manage **your** PC's internet. It's not a tool for watching other people.
- WAMI counts programs from **every Windows account** on the PC (names and amounts only, never websites or content). If other people use the same PC, tell them WAMI is installed.
- WAMI changes Windows Firewall rules and Windows Update settings while a profile is on. It always undoes them, and the Emergency Stop and uninstaller undo them too. Still, you use it at your own risk.
- WAMI is provided **"as is", without warranty of any kind**, under the [MIT License](LICENSE). The authors aren't liable for any damage, data loss, data charges or downtime from using it.
- WAMI is an independent hobby project. It isn't affiliated with Microsoft, your mobile carrier, or any app it detects, and all product names belong to their owners.

## Docs
[TERMS](TERMS.md) · [PRIVACY](PRIVACY.md) · [PERMISSIONS](PERMISSIONS.md) (what WAMI is allowed to do and why) · [SECURITY](SECURITY.md) · [RECOVERY](RECOVERY.md) (if something goes wrong) · [CHANGELOG](CHANGELOG.md) · [THIRD-PARTY-NOTICES](THIRD-PARTY-NOTICES.md) · [ARCHITECTURE](docs/ARCHITECTURE.md)

## License
MIT. See [LICENSE](LICENSE). Fonts: SIL Open Font License (see [THIRD-PARTY-NOTICES](THIRD-PARTY-NOTICES.md)).
