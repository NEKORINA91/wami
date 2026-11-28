#Requires -RunAsAdministrator
<#
  Forgot your owner PIN? Run this in an *administrator* PowerShell.
  A normal (non-admin) Windows account can't do this - that's the point:
  nobody else on the PC can take over WAMI or lock you out.
#>
param([string]$InstallDir = "$env:ProgramFiles\WAMI")

Stop-Service -Name WAMI -Force
& "$InstallDir\Engine\WamiEngine.exe" --reset-pin
Start-Service -Name WAMI
Write-Host "Open WAMI and set a new PIN." -ForegroundColor Green
