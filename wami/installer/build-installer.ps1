<#
  Builds dist\WAMI-Setup-<version>.exe

  Needs Inno Setup 6 (free): https://jrsoftware.org/isdl.php
  Easier: let GitHub build it - push a tag like v0.2.0 (see README "Making a release").

  .\installer\build-installer.ps1                    # small setup, needs .NET 10 Desktop Runtime on the PC
  .\installer\build-installer.ps1 -SelfContained     # bigger setup that works on any Windows 10/11 PC
#>
param(
    [string]$Version = "0.2.0",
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

$iscc = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1

if (-not $iscc) {
    throw "Inno Setup 6 not found. Install it (free) from https://jrsoftware.org/isdl.php, or let GitHub build the installer (see README)."
}

Write-Host "Building installer..."
& $iscc "/DAppVersion=$Version" "/DSelfContained=$sc" "$PSScriptRoot\wami.iss"
if ($LASTEXITCODE -ne 0) { throw "Installer build failed." }

Write-Host "`nDone: $root\dist\WAMI-Setup-$Version.exe" -ForegroundColor Green
