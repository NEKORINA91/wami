@echo off
rem WAMI emergency stop - double-click me. Click "Yes" when Windows asks for admin.
rem Uses WAMI's own engine program (no PowerShell needed). If WAMI's files are missing,
rem it falls back to the PowerShell version next to this file.
set "ENGINE=%ProgramFiles%\WAMI\Engine\WamiEngine.exe"
if exist "%ENGINE%" (
    start "" "%ENGINE%" --emergency-stop
    exit /b
)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0panic.ps1"
