<#
  FALLBACK only: the uninstaller first runs "WamiEngine.exe --cleanup" (no PowerShell needed).
  This script then repeats the same steps in case that couldn't run. Runs as admin, hidden. Removes every change WAMI made to this PC,
  including leftovers from the developer install script (pc\scripts\install.ps1).
  The uninstaller then deletes C:\Program Files\WAMI and C:\ProgramData\WAMI.
#>
$ErrorActionPreference = 'SilentlyContinue'
function Stop-WamiService([int]$Seconds = 15) {
    # Never hangs (audit M-4): ask the engine to stop, wait up to $Seconds, then force it closed.
    sc.exe stop WAMI 2>$null | Out-Null
    $deadline = (Get-Date).AddSeconds($Seconds)
    while ((Get-Process -Name WamiEngine -ErrorAction SilentlyContinue) -and ((Get-Date) -lt $deadline)) {
        Start-Sleep -Milliseconds 500
    }
    Get-Process -Name WamiEngine -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
}

# Tray app
Get-Process -Name WAMI | Stop-Process -Force

# Engine service. A clean stop makes the engine lift its own blocks and Windows Update caps.
Stop-WamiService
sc.exe delete WAMI | Out-Null
logman stop "WAMI-Net" -ets 2>$null | Out-Null

# Firewall rules (in case the engine couldn't remove them)
Get-NetFirewallRule -Group 'WAMI' | Remove-NetFirewallRule

# Windows Update caps - only if WAMI's marker says they're still WAMI's
$flag = "$env:ProgramData\WAMI\wu-capped.flag"
if (Test-Path $flag) {
    $key = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization'
    foreach ($v in 'DOMaxBackgroundDownloadBandwidth', 'DOMaxForegroundDownloadBandwidth', 'DODownloadMode') {
        Remove-ItemProperty -Path $key -Name $v
    }
    Restart-Service -Name DoSvc -Force
}

# Start-at-sign-in entries and shortcuts (installer + developer script versions)
Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'WAMI'
Remove-ItemProperty -Path 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'WAMI'
Remove-Item "$([Environment]::GetFolderPath('Desktop'))\WAMI Emergency Stop.lnk" -Force
Remove-Item "$env:PUBLIC\Desktop\WAMI Emergency Stop.lnk" -Force
Remove-Item "$env:ProgramData\Microsoft\Windows\Start Menu\Programs\WAMI.lnk" -Force

# Per-user theme choice (night/day)
Remove-Item -Path 'HKCU:\Software\WAMI' -Recurse -Force

# All WAMI data: history, settings, PIN hash, log
Remove-Item "$env:ProgramData\WAMI" -Recurse -Force

# Folders WAMI moved aside because they weren't safe (audit H-2). rmdir /s does not follow
# junctions inside them, so nothing outside these folders can be deleted by accident.
Get-ChildItem -Path $env:ProgramData -Directory -Filter 'WAMI.untrusted-*' -ErrorAction SilentlyContinue |
    ForEach-Object { cmd.exe /c rmdir /s /q "`"$($_.FullName)`"" }
