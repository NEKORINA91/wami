; WAMI installer (Inno Setup 6 - free: https://jrsoftware.org/isinfo.php)
;
; Build it with installer\build-installer.ps1, or let GitHub build it for you:
; push a tag like v0.2.0 and the "release" workflow attaches WAMI-Setup-0.2.0.exe to a GitHub Release.

#ifndef AppVersion
  #define AppVersion "0.8.0"
#endif
#ifndef SelfContained
  #define SelfContained "true"
#endif

[Setup]
AppId={{8F6D2C1E-3B7A-4E59-9C0D-5A1B2C3D4E5F}
AppName=WAMI - Who Ate My Internet
AppVersion={#AppVersion}
AppVerName=WAMI {#AppVersion} (pre-beta)
AppPublisher=NEKORINA91
AppPublisherURL=https://github.com/NEKORINA91/wami
AppSupportURL=https://github.com/NEKORINA91/wami/issues
DefaultDirName={autopf}\WAMI
DisableProgramGroupPage=yes
DisableDirPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputDir=..\dist
OutputBaseFilename=WAMI-Setup-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; Terms of use + the MIT License, with "I accept" (TERMS.md ends with the full MIT text)
LicenseFile=..\TERMS.md
InfoBeforeFile=..\PRIVACY.md
UninstallDisplayName=WAMI - Who Ate My Internet
UninstallDisplayIcon={app}\App\WAMI.exe
SetupLogging=no
SetupIconFile=..\pc\src\Wami.App\Assets\wami.ico

[Tasks]
Name: "autostart"; Description: "Show the WAMI tray icon when I sign in"
Name: "panicshortcut"; Description: "Put a 'WAMI Emergency Stop' shortcut on the desktop"

[Dirs]
; Audit H-2: create the data folder during install (owned by Administrators), so it already exists
; before anyone else could make it. The engine then checks the owner and locks it to SYSTEM + Administrators.
Name: "{commonappdata}\WAMI"; Permissions: system-full admins-full

[Files]
Source: "..\publish\Engine\*"; DestDir: "{app}\Engine"; Flags: recursesubdirs ignoreversion
Source: "..\publish\App\*"; DestDir: "{app}\App"; Flags: recursesubdirs ignoreversion
Source: "..\pc\scripts\panic.ps1"; DestDir: "{app}"; Flags: ignoreversion
Source: "cleanup.ps1"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\PRIVACY.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
Source: "..\TERMS.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\PERMISSIONS.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\RECOVERY.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\WAMI"; Filename: "{app}\App\WAMI.exe"
; Emergency stop runs WAMI's own engine program (no PowerShell needed, can't hang).
Name: "{autoprograms}\WAMI Emergency Stop"; Filename: "{app}\Engine\WamiEngine.exe"; \
  Parameters: "--emergency-stop"; IconFilename: "{sys}\shell32.dll"; IconIndex: 131
Name: "{autodesktop}\WAMI Emergency Stop"; Filename: "{app}\Engine\WamiEngine.exe"; \
  Parameters: "--emergency-stop"; IconFilename: "{sys}\shell32.dll"; IconIndex: 131; \
  Tasks: panicshortcut

[Registry]
Root: HKA; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "WAMI"; \
  ValueData: """{app}\App\WAMI.exe"" --tray"; Flags: uninsdeletevalue; Tasks: autostart

[Run]
; Engine service: create (fresh install) or re-point (update), then start.
Filename: "{sys}\sc.exe"; Parameters: "create WAMI binPath= ""{app}\Engine\WamiEngine.exe"" start= auto DisplayName= ""WAMI - Who Ate My Internet"""; Flags: runhidden waituntilterminated
Filename: "{sys}\sc.exe"; Parameters: "config WAMI binPath= ""{app}\Engine\WamiEngine.exe"" start= auto"; Flags: runhidden waituntilterminated
Filename: "{sys}\sc.exe"; Parameters: "description WAMI ""Shows which apps use the internet, logs drops, runs Stream/Call mode. Everything stays on this PC."""; Flags: runhidden waituntilterminated
Filename: "{sys}\sc.exe"; Parameters: "failure WAMI reset= 86400 actions= restart/5000/restart/5000/restart/30000"; Flags: runhidden waituntilterminated
; Let signed-in (interactive) users START the service - only start (RP), not stop or change - so opening
; WAMI after "Quit" starts it without an admin prompt. Everything else is Windows' default service access.
Filename: "{sys}\sc.exe"; Parameters: "sdset WAMI D:(A;;CCLCSWRPWPDTLOCRRC;;;SY)(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;BA)(A;;CCLCSWRPLOCRRC;;;IU)(A;;CCLCSWLOCRRC;;;SU)"; Flags: runhidden waituntilterminated
Filename: "{sys}\sc.exe"; Parameters: "start WAMI"; Flags: runhidden waituntilterminated
Filename: "{app}\App\WAMI.exe"; Description: "Open WAMI now"; Flags: postinstall nowait skipifsilent runasoriginaluser

[UninstallRun]
; Stops the engine (which lifts its blocks), deletes the service and removes every change WAMI made.
; 1) WAMI's own engine program (no PowerShell, time limits on every step)
Filename: "{app}\Engine\WamiEngine.exe"; Parameters: "--cleanup"; \
  Flags: runhidden waituntilterminated skipifdoesntexist; RunOnceId: "WamiEngineCleanup"
; 2) Fallback in case 1) couldn't run (e.g. the engine files were damaged)
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\cleanup.ps1"""; \
  Flags: runhidden waituntilterminated; RunOnceId: "WamiCleanup"

[UninstallDelete]
; Leave nothing behind: history, settings, PIN hash, log file, and the install folder.
Type: filesandordirs; Name: "{commonappdata}\WAMI"
Type: filesandordirs; Name: "{app}"

[Code]
function HasDesktopRuntime10: Boolean;
var
  FindRec: TFindRec;
begin
  Result := False;
  if FindFirst(ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App\10.*'), FindRec) then
  begin
    Result := True;
    FindClose(FindRec);
  end;
end;

function InitializeSetup: Boolean;
begin
  Result := True;
#if SelfContained == "false"
  if not HasDesktopRuntime10 then
  begin
    MsgBox('This build of WAMI needs the .NET 10 Desktop Runtime.' + #13#10 +
           'Get it free from https://dotnet.microsoft.com/download/dotnet/10.0 and run this setup again.',
           mbError, MB_OK);
    Result := False;
  end;
#endif
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
begin
  if CurStep = ssInstall then
  begin
    { Updating: stop the old engine and tray app so their files can be replaced. }
    { No PowerShell and no endless wait: ask the engine to stop, give it a few seconds, then force-close. }
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM WAMI.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
    Exec(ExpandConstant('{sys}\sc.exe'), 'stop WAMI', '', SW_HIDE, ewWaitUntilTerminated, Code);
    Sleep(5000);
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM WamiEngine.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
  end;
end;
