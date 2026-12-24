@echo off
setlocal EnableExtensions DisableDelayedExpansion
if exist "%~dp0Drive Space.exe" (
  "%~dp0Drive Space.exe" --install
  exit /b
)
set "PS=%ProgramFiles%\PowerShell\7\pwsh.exe"
if exist "%PS%" goto run
set "PS=%LOCALAPPDATA%\Microsoft\WindowsApps\pwsh.exe"
if exist "%PS%" goto run
set "PS=%~dp0build\tools\powershell\pwsh.exe"
if exist "%PS%" goto run
where pwsh.exe >nul 2>nul
if not errorlevel 1 (
  set "PS=pwsh.exe"
  goto run
)
echo Download the standalone Windows app from https://github.com/alexsalehi11/DriveSpace/releases/latest
pause
exit /b 1
:run
"%PS%" -NoProfile -File "%~dp0Setup.ps1"
if errorlevel 1 pause
