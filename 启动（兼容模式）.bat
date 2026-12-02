@echo off
rem ---------------------------------------------------------------------------
rem KGrdzz compatibility launcher.
rem Keep this file pure ASCII: cmd.exe reads .bat with the OEM codepage.
rem
rem Use this when double-clicking KGrdzz.exe does nothing.
rem It turns off CLR features that fail on locked-down Windows / cloud desktops /
rem machines where a security suite hooks the memory manager.
rem ---------------------------------------------------------------------------
setlocal
cd /d "%~dp0"

if not exist "KGrdzz.exe" (
  echo KGrdzz.exe not found in this folder.
  echo Re-extract the whole zip - some files were probably removed by antivirus.
  echo.
  pause
  exit /b 1
)

set DOTNET_EnableWriteXorExecute=0
set DOTNET_TieredCompilation=0
set DOTNET_ReadyToRun=0
set DOTNET_gcConcurrent=0
set DOTNET_EnableAlternateStackCheck=0
set DOTNET_EnableDiagnostics=0

start "" "KGrdzz.exe" %*

rem Give it 4 seconds, then check whether the process is still alive.
timeout /t 4 /nobreak >nul
tasklist /fi "imagename eq KGrdzz.exe" 2>nul | find /i "KGrdzz.exe" >nul
if errorlevel 1 (
  echo.
  echo ---------------------------------------------------------------
  echo KGrdzz still did not start, even in compatibility mode.
  echo Please run the diagnostics file next to this one and send the report.
  echo ---------------------------------------------------------------
  echo.
  pause
  exit /b 2
)

exit /b 0
