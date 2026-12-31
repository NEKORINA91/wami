# Changelog

Everything before 1.0 is **pre-beta**: still being built, things can change or break.

## 0.8.0 - 31 Dec 2026 (Sprint 4: last security fixes + docs)
- The pipe between the dashboard and the engine reads at most 64 KB per request, checked while
  reading, and closes connections that stay silent for 10 minutes (audit L-1, L-2).
- A dashboard session only works for the Windows account that typed the PIN (L-3).
- Windows Update cap: the old settings are saved exactly as they were (any type), and if WAMI
  created the policy key it deletes it again when it's empty (L-4, L-5).
- Process names: a recycled process ID can't make WAMI name or block the wrong app (L-6).
- Releases: GitHub build steps are locked to exact versions, and every release comes with
  SHA256SUMS.txt so you can check your download (L-7).
- Engine errors no longer show technical details to the dashboard; they go to wami.log (L-9).
- New docs: TERMS, PERMISSIONS, RECOVERY, THIRD-PARTY-NOTICES, this CHANGELOG. SECURITY,
  PRIVACY, README and ARCHITECTURE updated. The installer now shows the Terms of use.

## 0.7.0 - 31 Dec 2026
- New **Tools** tab: network health check in plain words, Wi-Fi signal check with saved spots
  ("Hall", "My room") and a best-spot sticker, Flush DNS / Renew IP / Restart Wi-Fi in one click,
  your IP / mask / gateway / DNS / MAC (hidden until you click Show), ping test, speed test
  (Cloudflare, only when you press Start), and a saveable network report.
- VPN apps (Cloudflare WARP, WireGuard, NordVPN, Proton VPN...) are never blocked or paused.
- The "Blocked right now" list is checked against the real firewall rules every 15 seconds.
- Apps built on Electron etc. show their real name (GitHub Desktop, not "Electron").
- Fewer places count as "part of Windows": folders normal users can write to inside C:\Windows,
  and look-alike "Windows Defender" folders, are no longer exempt from blocking.

## 0.6.1 - 28 Dec 2026
- "pre-beta" stickers (header and lock screen), About and the installer title say pre-beta.

## 0.6.0 - 28 Dec 2026
- New look: **NekoLunarPopC** (soft neo-brutalism) - thick outlines, hard shadows, press-down
  buttons, tilted stickers, pastel cards. Moon/sun slider and a little planet that turns from
  snowy pines to sakura. The headline answers "Who ate my internet?" by itself.
- Fonts Mochiy Pop One + Zen Kaku Gothic New built in.

## 0.5.0 - 28 Dec 2026 (audit fixes M-1 to M-7)
- Wrong PIN tries count per Windows account (nobody else can lock you out); waits grow 1, 2, 4...
  minutes up to 24 h. New PINs need 6+ characters; changing the PIN needs the current one.
- A damaged history database is set aside and WAMI starts fresh instead of failing.
- Emergency Stop and uninstall work without PowerShell (`WamiEngine.exe --emergency-stop / --cleanup`).
- Unique firewall rule names per app path; profiles refuse to start if per-app tracking is off.

## 0.4.0 - 12 Dec 2026 (audit fixes H-1, H-2)
- The engine owns its pipe name and the dashboard checks it's talking to the real WAMI service.
- The data folder must be a real, admin-owned folder; links and planted folders are refused.

## 0.3.0 / 0.3.1 - 6-8 Dec 2026
- Snowy night / sakura day themes, new layout, profiles (Stream, Call, Gaming + your own),
  About page, tray profiles, Quit completely, app icon. Opening WAMI after Quit restarts it.

## 0.2.0 - 28 Nov 2026
- Installer and clean uninstaller, app picker, "Blocked right now" with Allow, Emergency Stop,
  privacy and security policies.

## 0.1.0 - Nov 2026
- First version: per-app live speed and history, drop detector (tower vs hotspot link),
  day-by-day and busy hours, Stream/Call mode, Pause, Windows Update cap, owner PIN.
