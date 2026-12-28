#Requires -RunAsAdministrator
<#
  Removes WAMI completely.
      powershell -ExecutionPolicy Bypass -File .\pc\scripts\uninstall.ps1
  Add -KeepHistory to keep your data in C:\ProgramData\WAMI.
#>
param(
    [string]$InstallDir = "$env:ProgramFiles\WAMI",
    [switch]$KeepHistory
)

$ErrorActionPreference = 'Continue'
function Stop-WamiService([int]$Seconds = 15) {
    # Never hangs (audit M-4): ask the engine to stop, wait up to $Seconds, then force it closed.
    sc.exe stop WAMI 2>$null | Out-Null
    $deadline = (Get-Date).AddSeconds($Seconds)
    while ((Get-Process -Name WamiEngine -ErrorAction SilentlyContinue) -and ((Get-Date) -lt $deadline)) {
        Start-Sleep -Milliseconds 500
    }
    Get-Process -Name WamiEngine -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
}

Get-Process -Name WAMI -ErrorAction SilentlyContinue | Stop-Process -Force

# Stopping the service makes the engine remove its firewall rules and restore Windows Update limits.
if (Get-Service -Name WAMI -ErrorAction SilentlyContinue) {
    Stop-WamiService
    sc.exe delete WAMI | Out-Null
}

# Belt and braces: remove any WAMI firewall rules left behind.
Get-NetFirewallRule -Group 'WAMI' -ErrorAction SilentlyContinue | Remove-NetFirewallRule

Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'WAMI' -ErrorAction SilentlyContinue
Remove-Item -Path 'HKCU:\Software\WAMI' -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item "$env:ProgramData\Microsoft\Windows\Start Menu\Programs\WAMI.lnk" -ErrorAction SilentlyContinue
Remove-Item "$([Environment]::GetFolderPath('Desktop'))\WAMI Emergency Stop.lnk" -ErrorAction SilentlyContinue
Remove-Item $InstallDir -Recurse -Force -ErrorAction SilentlyContinue

if (-not $KeepHistory) {
    Remove-Item "$env:ProgramData\WAMI" -Recurse -Force -ErrorAction SilentlyContinue
}

# Folders WAMI moved aside because they weren't safe (audit H-2). rmdir /s does not follow
# junctions inside them, so nothing outside these folders can be deleted by accident.
Get-ChildItem -Path $env:ProgramData -Directory -Filter 'WAMI.untrusted-*' -ErrorAction SilentlyContinue |
    ForEach-Object { cmd.exe /c rmdir /s /q "`"$($_.FullName)`"" }

Write-Host "WAMI removed." -ForegroundColor Green
