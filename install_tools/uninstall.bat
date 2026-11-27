@echo off
REM ==================================================================================
REM  uninstall.bat  -  removes this server package's footprint from THIS COMPUTER.
REM
REM  Removes:
REM    * the private Python environment start_server.bat created  (.venv\ - several GB)
REM    * the firewall rules start_server.bat added  ("Lego VLM HTTP" / "Lego VLM Discovery")
REM  Leaves alone (so nothing is lost / nothing on the headset is touched):
REM    * the Quest headset app - this does NOT uninstall the APK; uninstall it on the
REM      headset itself (Settings > Apps) if you want it gone, otherwise leave it installed
REM    * server\study_logs, server\uploads, collected\  (your experiment data)
REM    * hf_cache\, platform-tools\, server\ code  (part of the package itself, re-usable)
REM
REM  Usage: close the server window first, then double-click this file.
REM ==================================================================================
setlocal enabledelayedexpansion

cd /d "%~dp0"

echo This will remove the local Python environment (.venv, several GB) and the
echo firewall rules this package added. It will NOT touch the Quest headset or its
echo app, and will NOT delete study_logs / uploads / collected data.
echo.
set /p "CONFIRM=Continue? (y/N): "
if /i not "%CONFIRM%"=="y" (
    echo Cancelled - nothing changed.
    goto :end
)

REM ---- self-elevate so the firewall rules can be removed ----
net session >nul 2>&1
if %errorlevel% neq 0 (
    echo Requesting administrator privileges ^(to remove the firewall rules^)...
    powershell -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
    exit /b
)

cd /d "%~dp0"

echo [1/2] Removing firewall rules ...
netsh advfirewall firewall delete rule name="Lego VLM HTTP" >nul 2>&1
netsh advfirewall firewall delete rule name="Lego VLM Discovery" >nul 2>&1

echo [2/2] Removing the Python environment (.venv) ...
if exist "%~dp0.venv" (
    rmdir /s /q "%~dp0.venv"
    echo       done.
) else (
    echo       nothing to remove ^(.venv not found^).
)

echo.
echo Uninstall complete. Your data ^(study_logs, uploads, collected\^) was NOT touched,
echo and the Quest headset app was NOT uninstalled.
echo To reinstall, just double-click start_server.bat again ^(it re-creates .venv^).

:end
echo.
pause
endlocal
