#Requires -RunAsAdministrator
<#
  Forgot your owner PIN? Run this in an *administrator* PowerShell.
  A normal (non-admin) Windows account can't do this - that's the point:
  nobody else on the PC can take over WAMI or lock you out.
#>
param([string]$InstallDir = "$env:ProgramFiles\WAMI")

sc.exe stop WAMI | Out-Null
$deadline = (Get-Date).AddSeconds(15)
while ((Get-Process -Name WamiEngine -ErrorAction SilentlyContinue) -and ((Get-Date) -lt $deadline)) { Start-Sleep -Milliseconds 500 }
Get-Process -Name WamiEngine -ErrorAction SilentlyContinue | Stop-Process -Force
& "$InstallDir\Engine\WamiEngine.exe" --reset-pin
Start-Service -Name WAMI
Write-Host "Open WAMI and set a new PIN." -ForegroundColor Green
