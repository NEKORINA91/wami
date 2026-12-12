# Security policy

WAMI runs a Windows service with administrator rights, so security bugs matter. Thank you for helping keep it safe.

## Reporting a vulnerability

**Please don't open a public issue for security problems.** Report them privately instead:

1. Go to the repository's **Security** tab → **Report a vulnerability** (GitHub private vulnerability reporting).
2. Describe what you found, how to reproduce it, and what an attacker could do with it.

You'll get a reply as soon as possible. Once a fix is released, you'll be credited if you want to be.

## Supported versions

Only the latest release gets security fixes.

## What WAMI protects against (and what it doesn't)

| Protected | How |
|---|---|
| Other people on the same PC changing WAMI or seeing your history | Owner PIN on every view and control; PBKDF2 hash; 5-try lockout; data folder readable only by administrators |
| Other computers on the network talking to WAMI | The engine's pipe refuses network connections; it never opens a network port |
| A fake program pretending to be WAMI's engine to steal your PIN | The engine claims its pipe name exclusively and never shares it; the dashboard checks that whoever answers is the real WAMI service (Windows' own process ID for it) before sending anything. Test: `pc/scripts/tests/test-h1-impostor.ps1` |
| Someone creating or redirecting WAMI's data folder before WAMI does | The engine only uses `C:\ProgramData\WAMI` if it's a real folder owned by SYSTEM/Administrators; otherwise it moves it aside (or removes the link) and makes a fresh locked-down one, or refuses to start. Test: `pc/scripts/tests/test-h2-folder.ps1` |
| Someone resetting your PIN | Only possible with Windows administrator rights |
| WAMI breaking your internet | Emergency Stop works without the engine or PIN; every block is removed on restart and uninstall |

| Not protected | Why |
|---|---|
| A Windows **administrator** on your PC | Admins control everything on Windows, WAMI included. Keep your admin account to yourself. |
| Malware already running as admin | Nothing a normal app can do stops that. |

## For contributors
- Never add code that sends data off the PC without a clear opt-in and an update to PRIVACY.md.
- Keep every command that changes something behind the owner token.
- Firewall rules must stay in the `WAMI` group so cleanup can find them.
