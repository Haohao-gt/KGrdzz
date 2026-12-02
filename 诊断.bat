@echo off
rem KGrdzz diagnostics launcher. Keep this file pure ASCII:
rem cmd.exe parses .bat with the OEM codepage, so non-ASCII bytes here break the script.
rem All Chinese text and real logic live in diag.ps1 (UTF-8 with BOM).
cd /d "%~dp0"
if not exist "diag.ps1" (
  echo diag.ps1 is missing. The package is incomplete - please re-extract the whole zip.
  echo.
  pause
  exit /b 1
)
powershell -NoProfile -ExecutionPolicy Bypass -File "diag.ps1"
echo.
pause
