# Security policy

WAMI runs a Windows service with administrator rights, so security bugs matter. Thank you for helping keep it safe.

## Reporting a vulnerability

**Please don't open a public issue for security problems.** Report them privately instead:

1. Go to the repository's **Security** tab → **Report a vulnerability** (GitHub private vulnerability reporting).
2. Describe what you found, how to reproduce it, and what an attacker could do with it.

You'll get a reply as soon as possible. Once a fix is released, you'll be credited if you want to be.

## Supported versions

Only the latest release gets security fixes. Versions before 1.0 are pre-beta.

## Check your download

Every release has a `SHA256SUMS.txt` next to the installer. In PowerShell:
```powershell
Get-FileHash .\WAMI-Setup-0.8.0.exe -Algorithm SHA256
```
The long code must match the one in `SHA256SUMS.txt` (capital/small letters don't matter).
Only download WAMI from https://github.com/NEKORINA91/wami/releases (or the official itch.io page once it exists).
The installer isn't code-signed yet, so Windows SmartScreen may warn you: **More info → Run anyway**.

## What WAMI protects against (and what it doesn't)

| Protected | How |
|---|---|
| Other people on the same PC changing WAMI or seeing your history | Owner PIN on every view and control; PBKDF2-SHA256 hash (200,000 rounds, random salt); data folder readable only by administrators |
| Someone guessing your PIN | 5 free tries, then a wait of 1, 2, 4, 8... minutes (max 24 h), saved across restarts. New PINs need 6+ characters and easy ones (111111, 123456) are refused |
| Someone locking **you** out by guessing on their own account | Wrong tries are counted per Windows account |
| Changing the PIN while you're away from an unlocked WAMI | Changing it needs the current PIN |
| A copied session token being used from another account | Sessions only work for the Windows account that unlocked them, and expire after 30 idle minutes |
| Other computers on the network talking to WAMI | The engine's pipe refuses network connections; it never opens a network port |
| A fake program pretending to be WAMI's engine to steal your PIN | The engine claims its pipe name exclusively; the dashboard checks that whoever answers is the real WAMI service before sending anything. Test: `pc/scripts/tests/test-h1-impostor.ps1` |
| A program flooding or hogging the engine's pipe | Requests are limited to 64 KB (checked while reading), silent connections close after 10 minutes, at most 8 at once |
| Someone creating or redirecting WAMI's data folder before WAMI does | The engine only uses `C:\ProgramData\WAMI` if it's a real folder owned by SYSTEM/Administrators; otherwise it moves it aside (or removes the link) and makes a fresh locked-down one, or refuses to start. Test: `pc/scripts/tests/test-h2-folder.ps1` |
| An app escaping blocks by running from inside `C:\Windows` | Folders there that normal users can write to (Temp, Tasks, tracing...) don't count as "part of Windows"; Defender is matched by its exact folders only |
| WAMI blocking the wrong app because Windows reused a process ID | Each process is matched by its ID **and** start time |
| WAMI breaking your internet | VPN apps are never blocked; the "Blocked right now" list is checked against the real rules every 15 s; Emergency Stop works without the engine or PIN; every block is removed on restart and uninstall. See RECOVERY.md |
| Leaking details through error messages | Engine errors only say "something went wrong"; details go to wami.log (admins only) |
| A changed build step slipping into a release | GitHub Actions steps are pinned to exact commits; releases include SHA-256 checksums |

| Not protected | Why |
|---|---|
| A Windows **administrator** on your PC | Admins control everything on Windows, WAMI included (they can reset the PIN). Keep your admin account to yourself. |
| Malware already running as admin | Nothing a normal app can do stops that. |
| Other Windows accounts' app names | WAMI counts data for every program on this PC, whichever Windows account runs it, and shows them to the owner (names and amounts only). |
| Apps that are already connected when blocked | New connections are blocked at once; already-open IPv4 TCP connections are cut. Open IPv6 TCP connections and UDP/QUIC streams (video calls, some games and browsers) can keep going for a few seconds until they reconnect. |
| Third-party firewalls | Blocking uses Windows Defender Firewall. If another firewall replaces it, WAMI's blocks may not apply. |

## For contributors
- Never add code that sends data off the PC without a clear opt-in and an update to PRIVACY.md.
- Keep every command that changes something behind the owner token (checked with the caller's Windows account).
- Start Windows tools with argument lists, never through a shell, and never with names or text from the dashboard.
- Firewall rules must stay in the `WAMI` group with the `WAMI block:` prefix so cleanup can find them.
