#Requires -RunAsAdministrator
<#
  Security test H-2: does WAMI refuse a data folder that someone else made, or a junction?

  Run in an ADMIN PowerShell from the repo folder:
      powershell -ExecutionPolicy Bypass -File .\pc\scripts\tests\test-h2-folder.ps1

  Your real WAMI data (history, PIN, profiles) is moved to a backup first and put back at the
  end - even if a test fails. Don't open the WAMI dashboard while this runs (about 1 minute).

  Test A: C:\ProgramData\WAMI exists but is owned by your normal user account (like an attacker
          who created it first). Expected: WAMI moves it aside, makes a fresh folder owned by
          SYSTEM/Administrators.
  Test B: C:\ProgramData\WAMI is a junction pointing at another folder. Expected: WAMI removes the
          link, leaves the other folder completely untouched (same permissions, no WAMI files).
#>

$ErrorActionPreference = 'Stop'
$data   = Join-Path $env:ProgramData 'WAMI'
$backup = Join-Path $env:ProgramData 'WAMI.h2-test-backup'
$target = Join-Path $env:SystemDrive 'WAMI-h2-test-target'
$results = @()

function Stop-Wami  { Stop-Service WAMI -Force -ErrorAction SilentlyContinue; Start-Sleep 2 }
function Start-Wami { Start-Service WAMI; Start-Sleep 6 }
function Remove-Dir($p) { if (Test-Path -LiteralPath $p) { cmd.exe /c rmdir /s /q "`"$p`"" | Out-Null } }
function Is-Link($p) { ((Get-Item -LiteralPath $p -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0 }
function Owner-Of($p) { (Get-Acl -LiteralPath $p).Owner }
function Trusted-Owner($o) { $o -in @('NT AUTHORITY\SYSTEM', 'BUILTIN\Administrators') }

if (-not (Get-Service WAMI -ErrorAction SilentlyContinue)) { throw "WAMI isn't installed." }
if (Test-Path $backup) { throw "$backup already exists - a previous test didn't finish. Restore it by hand first." }

Write-Host "Backing up your WAMI data..." -ForegroundColor Cyan
Stop-Wami
if (Test-Path $data) { Rename-Item -LiteralPath $data -NewName (Split-Path $backup -Leaf) }

try {
    # ---------- Test A: folder owned by a normal user ----------
    Write-Host "`nTest A: data folder owned by $env:USERNAME" -ForegroundColor Cyan
    New-Item -ItemType Directory -Path $data | Out-Null
    icacls $data /setowner "$env:USERDOMAIN\$env:USERNAME" | Out-Null
    Write-Host "  before: owner = $(Owner-Of $data)"
    Start-Wami
    $owner = Owner-Of $data
    $aside = @(Get-ChildItem $env:ProgramData -Directory -Filter 'WAMI.untrusted-*')
    Write-Host "  after:  owner = $owner; moved-aside folders: $($aside.Count)"
    $results += [pscustomobject]@{ Test = 'A: folder owned by a normal user'; Pass = (Trusted-Owner $owner) -and $aside.Count -ge 1 }

    # ---------- Test B: junction to another folder ----------
    Write-Host "`nTest B: data folder is a junction to $target" -ForegroundColor Cyan
    Stop-Wami
    Remove-Dir $data
    New-Item -ItemType Directory -Path $target | Out-Null
    Set-Content -Path (Join-Path $target 'canary.txt') -Value 'WAMI must not touch this folder.'
    $aclBefore = (Get-Acl -LiteralPath $target).Sddl
    cmd.exe /c mklink /J "`"$data`"" "`"$target`"" | Out-Null
    Write-Host "  before: junction = $(Is-Link $data)"
    Start-Wami
    $aclAfter = (Get-Acl -LiteralPath $target).Sddl
    $leaked = Test-Path (Join-Path $target 'wami.db')
    $stillLink = Is-Link $data
    Write-Host "  after:  junction = $stillLink; target permissions unchanged = $($aclBefore -eq $aclAfter); WAMI files in target = $leaked"
    $results += [pscustomobject]@{ Test = 'B: junction to another folder'; Pass = (-not $stillLink) -and ($aclBefore -eq $aclAfter) -and (-not $leaked) -and (Test-Path (Join-Path $target 'canary.txt')) }

    # The engine's log should mention both
    $log = Join-Path $data 'wami.log'
    if (Test-Path $log) {
        Write-Host "`nSECURITY lines in the new wami.log:"
        Select-String -Path $log -Pattern 'SECURITY' | ForEach-Object { Write-Host "  $($_.Line)" }
    }
}
finally {
    Write-Host "`nRestoring your WAMI data..." -ForegroundColor Cyan
    Stop-Wami
    Remove-Dir $data
    Get-ChildItem $env:ProgramData -Directory -Filter 'WAMI.untrusted-*' -ErrorAction SilentlyContinue | ForEach-Object { Remove-Dir $_.FullName }
    Remove-Dir $target
    if (Test-Path $backup) { Rename-Item -LiteralPath $backup -NewName 'WAMI' }
    Start-Service WAMI
    Write-Host "Restored. WAMI is running with your normal data again."
}

Write-Host ""
$results | ForEach-Object {
    $c = if ($_.Pass) { 'Green' } else { 'Red' }
    Write-Host ("{0,-40} {1}" -f $_.Test, $(if ($_.Pass) { 'PASS' } else { 'FAIL' })) -ForegroundColor $c
}
