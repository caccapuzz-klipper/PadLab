@echo off
REM Copyright (C) 2026 Murphy605 - original PadLab portions
REM SPDX-License-Identifier: GPL-3.0-only
setlocal EnableExtensions DisableDelayedExpansion
cd /d "%~dp0.."

if "%~1"=="" (
  echo Usage:
  echo   release\Run_Release_Pipeline.bat "C:\Program Files\Inno Setup 7\ISCC.exe" [OUTPUT_DIRECTORY]
  echo.
  echo Run the full current product test chain first. This Release pipeline consumes the exact tested .\publish tree and never rebuilds product binaries.
  exit /b 2
)

set "ISCC=%~1"
set "OUT=%~2"

if "%OUT%"=="" (
  powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Invoke_Release_Pipeline.ps1" -InnoCompilerPath "%ISCC%"
) else (
  powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Invoke_Release_Pipeline.ps1" -InnoCompilerPath "%ISCC%" -OutputRoot "%OUT%"
)
set "RC=%ERRORLEVEL%"

echo.
echo PadLab Release pipeline exit code: %RC%
exit /b %RC%
