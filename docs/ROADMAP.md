# WAMI roadmap

Everything before 1.0 is pre-beta. Full history: [CHANGELOG](../CHANGELOG.md).

## Done ✅
- **v0.1** engine + dashboard: per-app speed and history (ETW), drop detector (tower vs hotspot link), day-by-day, busy hours, Stream/Call mode, Pause, Windows Update cap, owner PIN
- **v0.2** installer + clean uninstaller, app picker, "Blocked right now" with Allow, Emergency Stop, privacy and security policies
- **v0.3** night/day themes, profiles (Stream, Call, Gaming + your own), About, tray profiles, Quit completely
- **v0.4 / v0.5** security audit fixes H-1, H-2, M-1 to M-7
- **v0.6** NekoLunarPopC redesign (moon/sun slider, turning planet, self-typing headline), bundled fonts, pre-beta labels
- **v0.7** Tools tab (health check, signal spots, Flush DNS / Renew IP / Restart Wi-Fi, IP details with hide, ping, speed test, report); VPNs never blocked; honest "Blocked right now"
- **v0.8** last audit fixes L-1 to L-9, Terms / Permissions / Recovery / Third-party notices / Changelog, Terms page in the installer, pinned release builds with SHA-256 checksums

## Next: v1.0 (first public release, GitHub + itch.io)
- [ ] Network capture check: automatic traffic is only pings to 1.1.1.1 / 8.8.8.8 and the phone
- [ ] Full uninstall check on a clean PC (nothing left behind)
- [ ] GitHub Issues + private vulnerability reporting on
- [ ] itch.io page, website in NekoLunarPopC

## After 1.0
- [ ] "Only my Windows account" option (show/count only your own apps)
- [ ] "Slower, not blocked" per-app speed limits (WinDivert packet shaping)
- [ ] Per-app daily data limits ("Steam max 2 GB/day")
- [ ] Plan tracker: 75 GB / 100 GB + renewal date → daily burn rate and "you'll run out on the 22nd"
- [ ] Windows Hello (fingerprint/face) as well as the PIN
- [ ] Toast notifications instead of tray balloons
- [ ] Export history to CSV; report in the NekoLunarPopC look
- [ ] Code signing for the installer (no more SmartScreen warning)

## Dream: the phone side
- [ ] Android agent (Kotlin, Android 13): the phone's own 4G signal (RSRP/RSRQ/SINR) per place, cell ID, phone-side drops, per-app usage, hotspot totals
- [ ] QR pairing with the PC (see PHONE-PAIRING.md), phone data in the PC dashboard, one tap applies a profile to both
- [ ] Play Store (needs 12 testers for 14 days)
