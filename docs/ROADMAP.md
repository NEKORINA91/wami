# WAMI roadmap

## v0.1 — PC engine + dashboard ✅
- Per-app live speed + history (ETW)
- Drop detector with "where it broke" (carrier vs hotspot link)
- Day-by-day and busy-hours views
- Stream mode, Call mode, per-app Pause (firewall + cut connections)
- Windows Update cap during modes
- Owner PIN lock, admin-only reset
- Install / uninstall scripts, GitHub Actions build

## v0.2 — usable by anyone ✅
- Installer + clean uninstaller (Inno Setup), GitHub release workflow
- App picker (Start menu, running apps, Steam, Epic) instead of typing exe names; game folders allowed as a whole
- "Blocked right now" with one-click Allow
- Theme follows Windows light/dark
- Lower RAM: smaller kernel buffers, dashboard freed when closed
- Emergency stop, privacy policy, security policy

## v0.3 — new look + profiles ✅
- Snowy night / sakura day themes, new layout, WAMI icon
- Custom profiles (Stream, Call, Gaming built in + your own), switching spinner
- About page, tray profiles, Quit completely + Start WAMI

## v0.4 — security fixes (see audit) then polish
- [ ] "Slower, not blocked" for normal apps (WinDivert packet shaping, per-app KB/s limits)
- [ ] Per-app daily data limits ("Steam max 2 GB/day")
- [ ] Plan tracker: enter 75 GB / 100 GB + renewal date, then see your daily burn rate and "you'll run out on the 22nd"
- [ ] Windows Hello (fingerprint/face) as well as the PIN
- [ ] Toast notifications instead of tray balloons
- [ ] Export history to CSV

## v0.4 — Android agent (Kotlin, Android 13)
- [ ] Foreground service: signal strength + quality (RSRP/RSRQ/SINR), 4G/3G, cell ID
- [ ] Phone-side drop detector + location of good/bad reception
- [ ] Per-app usage (NetworkStatsManager) + hotspot totals
- [ ] Local VPN: live per-app speed + block/pause

## v0.5 — pairing: the PC controls everything
- [ ] QR pairing, pinned TLS, signed commands (see PHONE-PAIRING.md)
- [ ] Phone data in the PC dashboard (signal map, phone apps, hotspot)
- [ ] Stream/Call mode applied to both devices with one tap

## v0.6 — hotspot panel
- [ ] Hotspot usage by time
- [ ] One-tap shortcuts to Samsung's allowed-devices / data-limit settings
