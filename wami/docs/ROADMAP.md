# WAMI roadmap

## v0.1 — PC engine + dashboard ✅ (this)
- Per-app live speed + history (ETW)
- Drop detector with "where it broke" (carrier vs hotspot link)
- Day-by-day and busy-hours views
- Stream mode, Call mode, per-app Pause (firewall + cut connections)
- Windows Update cap during modes
- Owner PIN lock, admin-only reset
- Install / uninstall scripts, GitHub Actions build

## v0.2 — polish the PC side
- [ ] "Slower, not blocked" for normal apps (WinDivert packet shaping, per-app KB/s limits)
- [ ] Per-app daily data limits ("Steam max 2 GB/day")
- [ ] Plan tracker: enter 75 GB / 100 GB + renewal date, then see your daily burn rate and "you'll run out on the 22nd"
- [ ] Windows Hello (fingerprint/face) as well as the PIN
- [ ] Toast notifications instead of tray balloons
- [ ] Export history to CSV

## v0.3 — Android agent (Kotlin, Android 13)
- [ ] Foreground service: signal strength + quality (RSRP/RSRQ/SINR), 4G/3G, cell ID
- [ ] Phone-side drop detector + location of good/bad reception
- [ ] Per-app usage (NetworkStatsManager) + hotspot totals
- [ ] Local VPN: live per-app speed + block/pause

## v0.4 — pairing: the PC controls everything
- [ ] QR pairing, pinned TLS, signed commands (see PHONE-PAIRING.md)
- [ ] Phone data in the PC dashboard (signal map, phone apps, hotspot)
- [ ] Stream/Call mode applied to both devices with one tap

## v0.5 — hotspot panel
- [ ] Hotspot usage by time
- [ ] One-tap shortcuts to Samsung's allowed-devices / data-limit settings
