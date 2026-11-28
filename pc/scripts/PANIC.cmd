@echo off
rem WAMI emergency stop - double-click me. Click "Yes" when Windows asks for admin.
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0panic.ps1"
