<#
  WAMI EMERGENCY STOP
  Turns WAMI fully off and undoes everything it changed - without needing WAMI to work.
    - closes the tray app
    - stops the engine service and DISABLES it (so it won't come back after a restart)
    - removes every WAMI firewall rule (all blocked apps get internet back)
    - removes WAMI's Windows Update speed caps

  Double-click PANIC.cmd, use the "WAMI Emergency Stop" desktop shortcut,
  or tray icon > Emergency stop. It asks for admin (Yes) and does the rest.

  To turn WAMI back on later: run install.ps1 again.
#>

# Ask for admin if we don't have it
$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) {
    Start-Process powershell.exe -Verb RunAs -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`""
    exit
}

$ErrorActionPreference = 'Continue'
Write-Host "`n=== WAMI EMERGENCY STOP ===`n" -ForegroundColor Red

Write-Host "1/4 Closing the WAMI app..."
Get-Process -Name WAMI -ErrorAction SilentlyContinue | Stop-Process -Force

Write-Host "2/4 Stopping and disabling the WAMI engine..."
if (Get-Service -Name WAMI -ErrorAction SilentlyContinue) {
    Set-Service -Name WAMI -StartupType Disabled
    Stop-Service -Name WAMI -Force -ErrorAction SilentlyContinue
}
Get-Process -Name WamiEngine -ErrorAction SilentlyContinue | Stop-Process -Force

Write-Host "3/4 Removing WAMI firewall blocks..."
Get-NetFirewallRule -Group 'WAMI' -ErrorAction SilentlyContinue | Remove-NetFirewallRule

Write-Host "4/4 Removing Windows Update speed caps..."
# These policy values don't exist on a normal Windows 11 Home PC, so removing them = Windows default.
$key = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization'
foreach ($v in 'DOMaxBackgroundDownloadBandwidth', 'DOMaxForegroundDownloadBandwidth', 'DODownloadMode') {
    Remove-ItemProperty -Path $key -Name $v -ErrorAction SilentlyContinue
}
Restart-Service -Name DoSvc -Force -ErrorAction SilentlyContinue

Write-Host "`nWAMI is fully OFF. Nothing is blocked. It will stay off after restarts." -ForegroundColor Green
Write-Host "(Your history in C:\ProgramData\WAMI is kept. Turn WAMI back on with install.ps1.)`n"
Read-Host "Press Enter to close"
