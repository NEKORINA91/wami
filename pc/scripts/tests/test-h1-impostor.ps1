<#
  Security test H-1: can a fake "engine" trick the WAMI dashboard into sending it anything?

  Run this in a NORMAL PowerShell window (NOT admin) - an attacker wouldn't have admin either.

  Steps:
    1. In WAMI: tray icon > Quit WAMI completely   (so the real engine isn't holding the pipe)
    2. Run:  powershell -ExecutionPolicy Bypass -File .\pc\scripts\tests\test-h1-impostor.ps1
    3. When it says "listening", open WAMI from the Start menu.
  Expected:
    - WAMI shows the red "Security warning: something other than WAMI's engine is answering..."
    - This script prints PASS (the dashboard sent nothing, so no PIN could leak).
  Afterwards close WAMI's window, then open WAMI again: it starts its real engine and asks for your PIN.
#>

$ErrorActionPreference = 'Stop'
try {
    $pipe = New-Object System.IO.Pipes.NamedPipeServerStream(
        'wami-engine', [System.IO.Pipes.PipeDirection]::InOut, 1,
        [System.IO.Pipes.PipeTransmissionMode]::Byte, [System.IO.Pipes.PipeOptions]::Asynchronous)
}
catch {
    Write-Host "Couldn't create the fake pipe - the real WAMI engine is probably still running." -ForegroundColor Yellow
    Write-Host "Quit WAMI completely first (tray icon > Quit WAMI completely), then run this again."
    Write-Host "(That's also good news: while WAMI runs, nobody else can take its pipe name.)" -ForegroundColor Green
    exit 1
}

Write-Host "Fake engine is listening on \\.\pipe\wami-engine. Now open WAMI from the Start menu..." -ForegroundColor Cyan
$wait = $pipe.WaitForConnectionAsync()
if (-not $wait.Wait(120000)) { Write-Host "Nobody connected within 2 minutes."; $pipe.Dispose(); exit 1 }

Write-Host "The dashboard connected. Checking whether it sends anything (10 s)..."
$reader = New-Object System.IO.StreamReader($pipe)
$read = $reader.ReadLineAsync()
$gotLine = $read.Wait(10000) -and ($read.Result -ne $null)

if ($gotLine) {
    Write-Host "FAIL - the dashboard sent: $($read.Result)" -ForegroundColor Red
    Write-Host "Please send this result to Claude."
}
else {
    Write-Host "PASS - the dashboard refused to talk to the fake engine. Nothing was sent." -ForegroundColor Green
}
$pipe.Dispose()
