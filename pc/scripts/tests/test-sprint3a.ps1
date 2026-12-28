#Requires -RunAsAdministrator
<#
  Sprint 3a tests (audit M-3, M-4, M-5, M-6). Run in an ADMIN PowerShell from the repo folder:
      powershell -ExecutionPolicy Bypass -File .\pc\scripts\tests\test-sprint3a.ps1

  Your WAMI data is backed up first and put back at the end, even if a test fails.
  Don't use the WAMI dashboard while this runs (about 1-2 minutes).

  Test 1 (M-3): wami.db is damaged -> WAMI still starts, moves the bad file aside, lifts blocks.
  Test 2 (M-4/M-5): "WamiEngine.exe --emergency-stop" without PowerShell: service disabled and
                    stopped, no WAMI firewall rules left, finishes in under 30 s.
  Test 3 (M-6): rule names are unique per app (file name + fingerprint + direction).
#>

$ErrorActionPreference = 'Stop'
$data    = Join-Path $env:ProgramData 'WAMI'
$backup  = Join-Path $env:ProgramData 'WAMI.s3a-test-backup'
$engine  = Join-Path $env:ProgramFiles 'WAMI\Engine\WamiEngine.exe'
$results = @()

function Stop-Wami {
    sc.exe stop WAMI | Out-Null
    $deadline = (Get-Date).AddSeconds(15)
    while ((Get-Process WamiEngine -ErrorAction SilentlyContinue) -and ((Get-Date) -lt $deadline)) { Start-Sleep -Milliseconds 500 }
    Get-Process WamiEngine -ErrorAction SilentlyContinue | Stop-Process -Force
}
function Start-Wami { sc.exe config WAMI start= auto | Out-Null; sc.exe start WAMI | Out-Null; Start-Sleep 6 }
function Remove-Dir($p) { if (Test-Path -LiteralPath $p) { cmd.exe /c rmdir /s /q "`"$p`"" | Out-Null } }
function Add-Result($name, $pass) { $script:results += [pscustomobject]@{ Test = $name; Pass = [bool]$pass } }

if (-not (Test-Path $engine)) { throw "WAMI isn't installed at $engine" }
if (Test-Path $backup) { throw "$backup already exists - a previous test didn't finish. Restore it by hand first." }

Write-Host "Backing up your WAMI data..." -ForegroundColor Cyan
Stop-Wami
Copy-Item -LiteralPath $data -Destination $backup -Recurse

try {
    # ---------- Test 1: damaged database ----------
    Write-Host "`nTest 1 (M-3): damaged database" -ForegroundColor Cyan
    Remove-Item (Join-Path $data 'wami.db-wal'), (Join-Path $data 'wami.db-shm') -ErrorAction SilentlyContinue
    [IO.File]::WriteAllBytes((Join-Path $data 'wami.db'), [byte[]](1..4096 | ForEach-Object { 0x42 }))
    Start-Wami
    $running = (Get-Service WAMI).Status -eq 'Running'
    $moved   = @(Get-ChildItem $data -Filter 'wami.db.damaged-*').Count -ge 1
    $rules   = @(Get-NetFirewallRule -Group 'WAMI' -ErrorAction SilentlyContinue).Count
    Write-Host "  engine running = $running; damaged file moved aside = $moved; WAMI rules left = $rules"
    Add-Result '1 (M-3): starts despite damaged database' ($running -and $moved -and $rules -eq 0)

    # ---------- Test 2: emergency stop without PowerShell ----------
    Write-Host "`nTest 2 (M-4/M-5): WamiEngine.exe --emergency-stop" -ForegroundColor Cyan
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $p = Start-Process -FilePath $engine -ArgumentList '--emergency-stop', '--no-pause' -PassThru -WindowStyle Hidden
    $finished = $p.WaitForExit(30000)
    $sw.Stop()
    $svc = Get-CimInstance Win32_Service -Filter "Name='WAMI'"
    $disabled = $svc.StartMode -eq 'Disabled'
    $stopped  = $svc.State -eq 'Stopped'
    $rules    = @(Get-NetFirewallRule -Group 'WAMI' -ErrorAction SilentlyContinue).Count
    Write-Host ("  finished in {0:N1} s = $finished; disabled = $disabled; stopped = $stopped; WAMI rules left = $rules" -f $sw.Elapsed.TotalSeconds)
    Add-Result '2 (M-4/M-5): emergency stop, no PowerShell' ($finished -and $disabled -and $stopped -and $rules -eq 0)
}
finally {
    Write-Host "`nRestoring your WAMI data..." -ForegroundColor Cyan
    Stop-Wami
    Remove-Dir $data
    Rename-Item -LiteralPath $backup -NewName 'WAMI'
    Start-Wami
    Write-Host "Restored. WAMI is running with your normal data again (and turned back on)."
}

# ---------- Test 3: unique rule names (checks the naming only, no blocking needed) ----------
Write-Host "`nTest 3 (M-6): unique rule names" -ForegroundColor Cyan
Write-Host "  Turn on a profile in WAMI and let an app get blocked, then run:"
Write-Host "    Get-NetFirewallRule -Group WAMI | Select-Object DisplayName"
Write-Host "  Each name should look like:  WAMI block: launcher.exe [3f9a1c2e] out"

Write-Host ""
$results | ForEach-Object {
    $c = if ($_.Pass) { 'Green' } else { 'Red' }
    Write-Host ("{0,-46} {1}" -f $_.Test, $(if ($_.Pass) { 'PASS' } else { 'FAIL' })) -ForegroundColor $c
}
