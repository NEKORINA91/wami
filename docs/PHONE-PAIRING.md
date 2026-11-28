# Phone ↔ PC pairing & security (design — not built yet)

Goal: **control everything from the PC**, with the phone (Samsung A03s, Android 13) as a light agent. **Only the owner** can control anything, nobody can lock the owner out, and other people on the hotspot show up only as *device + speed*, never as *what they're doing*.

## Roles
- **Owner PC** — holds the owner identity key. All dashboards and controls live here.
- **Phone agent** — measures and enforces: signal, cell, drops, per-app usage, local-VPN blocking. It has no fancy UI.

## Pairing (once)
1. In WAMI on the PC (unlocked with the owner PIN): **Pair phone**. The PC shows a QR code containing:
   - the PC's Ed25519 **public key**
   - the PC's address on the hotspot + port
   - a one-time **pairing secret** (128-bit, valid 2 minutes, single use)
2. You scan it with the phone agent. The phone generates its own Ed25519 key pair.
3. The phone connects and proves it knows the secret: `HMAC(secret, phonePubKey || pcPubKey)`. The PC proves the same back, so both sides know nobody is in the middle.
4. Each side saves the other's public key. The secret is thrown away.

## Every connection after that
- TLS 1.3 with both certificates **pinned** to the saved keys (no certificate authorities involved).
- Every **control command** (block app, set mode, unpair) is also **signed** by the PC key and carries a counter + timestamp. The phone rejects old, replayed or unsigned commands.
- The phone only sends data to the paired PC. It never listens to anyone else.

## "Nobody can lock me out"
- Pairing a new controller needs **the owner PIN on the PC** *and* **a confirm tap on the phone**.
- Unpairing from the phone side also needs a confirm on the phone itself, so the phone owner always keeps the last word.
- There's no remote "admin" account and no cloud, so there's nothing to steal or hijack.

## Hotspot clients (others connected to your phone)
- Android 13 doesn't let normal apps list or limit individual hotspot clients (Google locked this down in Android 10+). So WAMI shows **total hotspot usage**, and when it was used, from the phone's own counters.
- For limits, WAMI opens Samsung's built-in hotspot settings: **Allowed devices only**, **data limit**, **timeout**.
- Privacy rule (by design *and* by necessity): WAMI never shows what someone else is browsing. Encrypted traffic doesn't reveal it anyway.

## Phone permissions (Android 13)
| permission | why |
|---|---|
| Usage access (`PACKAGE_USAGE_STATS`) | per-app data usage (`NetworkStatsManager`) |
| `READ_PHONE_STATE` | network type (4G/3G), signal quality |
| Fine location | Android requires it for cell / tower info; used for "where reception is better", stored only on your devices |
| `POST_NOTIFICATIONS` + foreground service | keep running reliably on Samsung |
| VPN (`BIND_VPN_SERVICE`) | local-only VPN to see live per-app speed and block apps; traffic never leaves the phone through it |
