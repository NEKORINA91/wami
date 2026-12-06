<#
  Builds dist\WAMI-Setup-<version>.exe

  Needs Inno Setup 6 or newer (free): https://jrsoftware.org/isdl.php
  Easier: let GitHub build it - push a tag like v0.2.0 (see README "Making a release").

  .\installer\build-installer.ps1                    # small setup, needs .NET 10 Desktop Runtime on the PC
  .\installer\build-installer.ps1 -SelfContained     # bigger setup that works on any Windows 10/11 PC
#>
param(
    [string]$Version = "0.3.1",
    [switch]$SelfContained
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$sc = if ($SelfContained) { 'true' } else { 'false' }

Remove-Item "$root\publish" -Recurse -Force -ErrorAction SilentlyContinue

Write-Host "Publishing engine..."
dotnet publish "$root\pc\src\Wami.Engine\Wami.Engine.csproj" -c Release -r win-x64 --self-contained $sc -o "$root\publish\Engine" --nologo
if ($LASTEXITCODE -ne 0) { throw "Engine build failed." }

Write-Host "Publishing app..."
dotnet publish "$root\pc\src\Wami.App\Wami.App.csproj" -c Release -r win-x64 --self-contained $sc -o "$root\publish\App" --nologo
if ($LASTEXITCODE -ne 0) { throw "App build failed." }

# Find ISCC.exe from any installed Inno Setup version (6, 7, ...), newest first.
$iscc = @("$env:ProgramFiles", "${env:ProgramFiles(x86)}", "$env:LOCALAPPDATA\Programs") |
    Where-Object { $_ -and (Test-Path $_) } |
    ForEach-Object { Get-ChildItem -Path $_ -Directory -Filter 'Inno Setup*' -ErrorAction SilentlyContinue } |
    ForEach-Object { Join-Path $_.FullName 'ISCC.exe' } |
    Where-Object { Test-Path $_ } |
    Sort-Object -Descending |
    Select-Object -First 1

if (-not $iscc) {
    throw "Inno Setup not found. Install it (free) from https://jrsoftware.org/isdl.php, or let GitHub build the installer (see README)."
}

Write-Host "Building installer..."
& $iscc "/DAppVersion=$Version" "/DSelfContained=$sc" "$PSScriptRoot\wami.iss"
if ($LASTEXITCODE -ne 0) { throw "Installer build failed." }

Write-Host "`nDone: $root\dist\WAMI-Setup-$Version.exe" -ForegroundColor Green
