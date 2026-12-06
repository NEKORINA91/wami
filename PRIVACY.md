WAMI PRIVACY POLICY
===================

Effective: 28 November 2026 - applies to WAMI (Who Ate My Internet) v0.2 and later.

SHORT VERSION
-------------
WAMI runs only on your PC. It has no account, no cloud, no ads, no analytics and no
telemetry. Nothing it records is ever sent anywhere. Uninstalling it deletes everything.


1. WHAT WAMI RECORDS (ON YOUR PC ONLY)
--------------------------------------
- App network usage: the program's file name (e.g. chrome.exe) and how many bytes it
  downloaded/uploaded, per minute. WAMI does NOT record websites, addresses you visit,
  URLs, search terms, messages, or any content of your traffic. It cannot see them.
- Connection quality: ping times to the internet and to your hotspot/router, lost
  pings, and when the internet dropped and for how long.
- Settings: your allowed-apps lists for Stream/Call mode and other options.
- Owner PIN: stored only as a salted, one-way hash (PBKDF2-SHA256). The PIN itself is
  never stored and can't be read back.
- Your night/day look choice, for your Windows account only
  (registry: HKCU\Software\WAMI). Removed on uninstall.
- A small log file (wami.log, max ~1 MB) with technical events such as "Stream mode
  blocked game.exe" or errors.

WAMI does NOT record: your name, email, location, contacts, files, screen, keystrokes,
browsing history, or anything that identifies you.


2. WHERE IT'S STORED
--------------------
Everything is in C:\ProgramData\WAMI on your own PC. That folder is locked so only
Windows administrators (and Windows itself) can open it. History older than the
"Keep history" setting (default 180 days) is deleted automatically.


3. WHAT LEAVES YOUR PC
----------------------
Only one thing: to check whether the internet really works, WAMI sends a tiny "ping"
(about 150 bytes) every few seconds to 1.1.1.1 (Cloudflare) and, if that fails, to
8.8.8.8 (Google). Like any ping, it reveals your public IP address to that service.
It carries no data about you or your apps. You can make pings less frequent in
Settings.

WAMI never uploads your history, never checks for updates on its own, and never
contacts the developer.


4. PERMISSIONS AND WHY
----------------------
WAMI's engine runs as a Windows service with administrator rights because it needs to:
- read Windows' own per-app network counters (the same data Resource Monitor shows),
- add and remove Windows Firewall rules (Stream mode, Call mode, Pause),
- temporarily cap Windows Update download speed during Stream/Call mode.
Every firewall rule and cap it adds is removed when the mode ends, when the PC
restarts, by the Emergency Stop, and on uninstall.


5. OTHER PEOPLE
---------------
WAMI only shows apps on the PC it is installed on. It doesn't show what other people
on your network or hotspot are doing. Only use WAMI on devices you own or are allowed
to manage.


6. DELETING YOUR DATA
---------------------
- Uninstall WAMI (Settings > Apps > WAMI > Uninstall): it removes the service, every
  firewall rule and setting it made, and deletes C:\ProgramData\WAMI completely.
- Or delete the C:\ProgramData\WAMI folder yourself (as administrator) while WAMI is
  stopped.

Note: Windows itself may keep its own generic records that any installed program
leaves (for example a "service was installed" entry in the Windows System event log).
WAMI does not write to the Windows event log itself.


7. CHILDREN
-----------
WAMI collects no personal information from anyone, including children.


8. CHANGES
----------
Any change to this policy will be published in this file in the project's GitHub
repository, with a new effective date.


9. CONTACT
----------
Questions: open an issue at https://github.com/NEKORINA91/wami/issues
Security problems: see SECURITY.md (please report those privately).
