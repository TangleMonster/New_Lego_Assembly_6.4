@echo off
REM ============================================================
REM  reconnect_adb.bat
REM  After the headset reboots, wireless adb drops. Double-click
REM  this script to reconnect.
REM  Requirements: headset plugged in over USB and on the same
REM  subnet as the PC. You can unplug USB once wireless is up.
REM ============================================================

setlocal enabledelayedexpansion

REM Locate adb: bundled platform-tools -> MQDH -> PATH (matches start_server.bat / deploy_headset.bat).
set "ADB="
if exist "%~dp0platform-tools\adb.exe" set "ADB=%~dp0platform-tools\adb.exe"
if not defined ADB if exist "C:\Program Files\Meta Quest Developer Hub\resources\bin\adb.exe" set "ADB=C:\Program Files\Meta Quest Developer Hub\resources\bin\adb.exe"
if not defined ADB where adb >nul 2>&1 && set "ADB=adb"
REM WIRELESS is auto-detected from the USB-connected headset below (see step 2.5).
REM If auto-detect fails, set it manually here as a fallback, e.g. set "WIRELESS=192.168.5.34:5555"
set "WIRELESS="

if not defined ADB (
    echo [ERROR] adb.exe not found ^(bundled platform-tools / MQDH / PATH^).
    echo Install Meta Quest Developer Hub, or drop a platform-tools\ folder next to this script.
    goto :end
)

echo [1/4] Detecting USB-connected headset...
set "USB_SERIAL="
for /f "skip=1 tokens=1,2" %%A in ('"%ADB%" devices') do (
    if "%%B"=="device" (
        REM Wireless serials look like 192.168.x.x:5555 (contain a colon); USB serials do not
        set "DEV=%%A"
        if "!DEV::=!"=="!DEV!" set "USB_SERIAL=%%A"
    )
)

if "%USB_SERIAL%"=="" (
    echo [ERROR] No headset detected over USB.
    echo Plug the headset into the PC via USB, allow USB debugging on the headset, then retry.
    goto :end
)
echo       Found USB device: %USB_SERIAL%

echo [2/4] Enabling TCP/IP mode on the headset (port 5555)...
"%ADB%" -s %USB_SERIAL% tcpip 5555

REM Auto-detect the headset's current WiFi IP over USB (survives device swaps / DHCP changes).
REM `tcpip` restarts adbd on the headset, so the USB connection drops for a few
REM seconds - retry the IP read until the device is back (up to ~20s).
REM Redirect to a temp file first, then FOR /F reads the FILE (not a command string) - avoids a FOR /F
REM parsing trap where '"quoted adb path with spaces" ^| findstr' inside the command-string form gets
REM mis-tokenized (adb.exe lives under "Program Files", so this bites every install).
set "IPTRIES=0"
:read_ip
set /a IPTRIES+=1
ping -n 3 127.0.0.1 >nul
if "!WIRELESS!"=="" (
    set "ROUTETMP=%TEMP%\lego_ip_route_%RANDOM%.txt"
    "%ADB%" -s %USB_SERIAL% shell ip route > "!ROUTETMP!" 2>nul
    for /f "tokens=9" %%i in ('findstr "src" "!ROUTETMP!" 2^>nul') do set "WIRELESS=%%i:5555"
    del /q "!ROUTETMP!" 2>nul
)
REM Fallback: "no internet" WiFi (captive-portal check blocked, common in China) can
REM leave the main route table empty even though wlan0 still has an IP.
if "!WIRELESS!"=="" (
    set "ADDRTMP=%TEMP%\lego_wlan_addr_%RANDOM%.txt"
    "%ADB%" -s %USB_SERIAL% shell ip -4 addr show wlan0 > "!ADDRTMP!" 2>nul
    for /f "tokens=2" %%i in ('findstr /c:"inet " "!ADDRTMP!" 2^>nul') do for /f "delims=/ tokens=1" %%j in ("%%i") do set "WIRELESS=%%j:5555"
    del /q "!ADDRTMP!" 2>nul
)
if "!WIRELESS!"=="" if !IPTRIES! lss 10 goto :read_ip
if "!WIRELESS!"=="" (
    echo [ERROR] Could not read the headset's WiFi IP. Is the headset connected to WiFi?
    echo You can set WIRELESS manually at the top of this script as a fallback.
    goto :end
)
echo       Detected wireless address: !WIRELESS!

echo [3/4] Connecting wireless adb: !WIRELESS! ...
"%ADB%" connect !WIRELESS!

REM The WiFi connection needs its own debugging authorization when the USB prompt
REM was approved without "Always allow from this computer" - poll for up to 60s.
set "WSTATE="
set "AUTHHINT="
set "AUTHTRIES=0"
:wait_auth
set "WSTATE="
for /f "skip=1 tokens=1,2" %%A in ('"%ADB%" devices') do if "%%A"=="!WIRELESS!" set "WSTATE=%%B"
if "!WSTATE!"=="device" goto :auth_done
if "!WSTATE!"=="unauthorized" if not defined AUTHHINT (
    echo       Headset shows UNAUTHORIZED: put the headset on and tap
    echo       "Always allow from this computer" then Allow. Waiting up to 60s...
    set "AUTHHINT=1"
)
set /a AUTHTRIES+=1
if !AUTHTRIES! geq 30 goto :auth_done
ping -n 3 127.0.0.1 >nul
"%ADB%" connect !WIRELESS! >nul 2>&1
goto :wait_auth
:auth_done
if not "!WSTATE!"=="device" (
    if "!WSTATE!"=="" set "WSTATE=not connected"
    echo [WARN] !WIRELESS! is still "!WSTATE!" - approve the debugging prompt in the
    echo        headset, then run this script again.
)

echo [4/4] Current device list:
"%ADB%" devices -l

echo.
echo Once !WIRELESS! shows as 'device' you are connected; you can now unplug the USB cable.

:end
echo.
pause
endlocal
