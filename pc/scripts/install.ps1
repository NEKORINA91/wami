#Requires -RunAsAdministrator
<#
  WAMI installer / updater.
  Builds the engine + app, installs the engine as a Windows service that starts with
  the PC, and makes the tray app start when you sign in.

  Run from the repo folder in an *administrator* PowerShell:
      powershell -ExecutionPolicy Bypass -File .\pc\scripts\install.ps1

  Needs the .NET 10 SDK only to BUILD (https://dotnet.microsoft.com/download/dotnet/10.0).
  Uses the .NET 10 already on your PC (no ~100 MB runtime download).
  Running it again = update to your latest code.
#>
param(
    [string]$InstallDir = "$env:ProgramFiles\WAMI"
)

$ErrorActionPreference = 'Stop'
$pc = Split-Path $PSScriptRoot -Parent
function Stop-WamiService([int]$Seconds = 15) {
    # Never hangs (audit M-4): ask the engine to stop, wait up to $Seconds, then force it closed.
    sc.exe stop WAMI 2>$null | Out-Null
    $deadline = (Get-Date).AddSeconds($Seconds)
    while ((Get-Process -Name WamiEngine -ErrorAction SilentlyContinue) -and ((Get-Date) -lt $deadline)) {
        Start-Sleep -Milliseconds 500
    }
    Get-Process -Name WamiEngine -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
}


Write-Host "`n== WAMI install ==" -ForegroundColor Magenta

# 1. Stop what's running so the files can be replaced
$svc = Get-Service -Name WAMI -ErrorAction SilentlyContinue
if ($svc -and $svc.Status -ne 'Stopped') {
    Write-Host "Stopping the WAMI service..."
    Stop-WamiService
}
Get-Process -Name WAMI -ErrorAction SilentlyContinue | Stop-Process -Force

# 2. Build
Write-Host "Building the engine..."
dotnet publish "$pc\src\Wami.Engine\Wami.Engine.csproj" -c Release -r win-x64 --self-contained false -o "$InstallDir\Engine" --nologo
if ($LASTEXITCODE -ne 0) { throw "Engine build failed." }

Write-Host "Building the app..."
dotnet publish "$pc\src\Wami.App\Wami.App.csproj" -c Release -r win-x64 --self-contained false -o "$InstallDir\App" --nologo
if ($LASTEXITCODE -ne 0) { throw "App build failed." }

# 3. Engine service (runs as SYSTEM, starts with Windows, restarts itself if it crashes)
$exe = "$InstallDir\Engine\WamiEngine.exe"
if (-not $svc) {
    Write-Host "Creating the WAMI service..."
    New-Service -Name WAMI -BinaryPathName "`"$exe`"" -DisplayName "WAMI - Who Ate My Internet" `
        -Description "Watches which apps use the internet, logs drops, runs Stream/Call mode. Local only." `
        -StartupType Automatic | Out-Null
}
sc.exe failure WAMI reset= 86400 actions= restart/5000/restart/5000/restart/30000 | Out-Null
# Signed-in users may START (only start) WAMI, so opening WAMI after "Quit" needs no admin prompt.
sc.exe sdset WAMI "D:(A;;CCLCSWRPWPDTLOCRRC;;;SY)(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;BA)(A;;CCLCSWRPLOCRRC;;;IU)(A;;CCLCSWLOCRRC;;;SU)" | Out-Null
Set-Service -Name WAMI -StartupType Automatic   # in case the emergency stop disabled it
Start-Service -Name WAMI
Write-Host "Service running." -ForegroundColor Green

# 4. Tray app: start at sign-in (tray only) + Start menu shortcut
$app = "$InstallDir\App\WAMI.exe"
Set-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'WAMI' -Value "`"$app`" --tray"
$shell = New-Object -ComObject WScript.Shell
$lnk = $shell.CreateShortcut("$env:ProgramData\Microsoft\Windows\Start Menu\Programs\WAMI.lnk")
$lnk.TargetPath = $app
$lnk.Description = "WAMI - Who Ate My Internet"
$lnk.Save()

# 5. Emergency stop: copy of panic.ps1 next to the app + a desktop shortcut
Copy-Item "$PSScriptRoot\panic.ps1" "$InstallDir\panic.ps1" -Force
$desktop = [Environment]::GetFolderPath('Desktop')
$panic = $shell.CreateShortcut("$desktop\WAMI Emergency Stop.lnk")
$panic.TargetPath = "$InstallDir\Engine\WamiEngine.exe"
$panic.Arguments = "--emergency-stop"
$panic.IconLocation = "shell32.dll,131"
$panic.Description = "Turn WAMI fully off and unblock everything"
$panic.Save()

Write-Host "`nDone! Opening WAMI - set your owner PIN on first launch." -ForegroundColor Green
Write-Host "Tip: in Windows Settings > Network > Wi-Fi > (your hotspot) turn ON 'Metered connection'."
Write-Host "     Windows then holds back big updates on the hotspot by itself.`n"
Start-Process $app
