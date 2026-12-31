# If something goes wrong

Start at the top. Each step is safe to try.

## My internet stopped working after using WAMI
1. **Open WAMI → Live → click Normal.** Every block is lifted.
2. Still broken? **Start menu → "WAMI Emergency Stop".** It turns WAMI off, removes every `WAMI`
   firewall rule and puts Windows Update back to normal. It works even if the dashboard won't open
   and doesn't need your PIN. (Same thing: `C:\Program Files\WAMI\Engine\WamiEngine.exe --emergency-stop`.)
3. **Restart the PC.** WAMI removes all its blocks every time it starts.
4. Check nothing is left (PowerShell):
   ```powershell
   Get-NetFirewallRule -Group WAMI -ErrorAction SilentlyContinue | Select-Object DisplayName
   ```
   Nothing printed = no WAMI blocks.
5. Still no internet? It's probably not WAMI. Open **Tools → Check now**: it tells you whether it's
   the hotspot link, the tower, or DNS.

## After Emergency Stop, WAMI won't come back
That's on purpose: Emergency Stop keeps WAMI off, even after a restart, until you say so.
Open WAMI and click **Turn WAMI back on**, then type your PIN.

## I forgot my PIN
An administrator can reset it. Open PowerShell **as administrator**:
```powershell
sc.exe stop WAMI
& "C:\Program Files\WAMI\Engine\WamiEngine.exe" --reset-pin
sc.exe start WAMI
```
Open WAMI and set a new PIN. Your history stays.

## "Too many wrong tries"
Wait the time shown (1, 2, 4, 8... minutes). Wrong tries count per Windows account, so someone
else guessing on their account never locks yours.

## WAMI says its database was damaged
WAMI moved the broken file aside (`C:\ProgramData\WAMI\wami.db.damaged-<date>`) and started a fresh
one, so you'll be asked to set your PIN again and older history starts over. Nothing else is lost.

## Restart Wi-Fi left me offline
WAMI always switches the adapter back on (it tries twice). If it's still off:
**Settings → Network & internet → Advanced network settings** → your Wi-Fi adapter → **Enable**.

## A VPN or app isn't working while a profile is on
- VPN apps are never blocked by WAMI.
- Anything else: look at **Live → Blocked right now** and click **Allow**.

## The Wi-Fi name shows "hidden by Windows"
Newer Windows 11 only shows the Wi-Fi name to apps when **Settings → Privacy & security → Location →
Let desktop apps access your location** is on. WAMI doesn't need it - signal strength works anyway.

## Uninstall and check nothing is left
**Settings → Apps → WAMI → Uninstall.** Then, in PowerShell:
```powershell
Get-Service WAMI -ErrorAction SilentlyContinue                       # nothing = service gone
Get-NetFirewallRule -Group WAMI -ErrorAction SilentlyContinue        # nothing = no rules
Test-Path C:\ProgramData\WAMI, "C:\Program Files\WAMI", HKCU:\Software\WAMI   # all False
```

## Still stuck?
Open an issue: https://github.com/NEKORINA91/wami/issues - say what you clicked and what happened.
The engine log (`C:\ProgramData\WAMI\wami.log`, needs admin to open) helps a lot; check it for
anything private before you share it.
