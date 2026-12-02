@echo off
chcp 65001 >nul
cd /d "%~dp0"

rem Dev launcher for dist\KGrdzz\KGrdzz.exe
rem   KGRDZZ_DEV=1   skip integrity check + anti-debug (no re-sign needed)
rem   KGRDZZ_NOWM=1  no tamper watermark on the UI
rem
rem app\*.cs changed        -> build.bat
rem webapp\src\*.vue changed -> build.bat   (vite build then sync to web\)

set "DIR=%~dp0dist\KGrdzz"
if not exist "%DIR%\KGrdzz.exe" (
  echo dist\KGrdzz\KGrdzz.exe not found. Build first:
  echo     build.bat
  pause
  exit /b 1
)

set KGRDZZ_DEV=1
set KGRDZZ_NOWM=1
echo Starting %DIR%\KGrdzz.exe  [KGRDZZ_DEV=1 KGRDZZ_NOWM=1]
start "KGrdzz" /D "%DIR%" "%DIR%\KGrdzz.exe"
exit /b 0
