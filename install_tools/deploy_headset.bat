@echo off
REM ==================================================================================
REM  deploy_headset.bat  -  PARTICIPANT runs this with the headset plugged into USB.
REM
REM  First run: installs the app AND switches adb to WiFi so the server can capture
REM  after you unplug. After every headset REBOOT: just plug USB and run it again
REM  (WiFi adb drops on reboot; this re-establishes it - it skips the install if the
REM  app is already there).
REM
REM  Steps:  1) plug the headset into this PC with the USB cable
REM          2) put the headset on and tap "Allow" / "Always allow USB debugging"
REM          3) double-click this file
REM          4) when it says so, unplug the cable
REM ==================================================================================
setlocal enabledelayedexpansion

set "PKG=com.ziangchen.legoassembly"
cd /d "%~dp0"

REM ---- locate adb: bundled platform-tools -> MQDH -> PATH ----
set "ADB="
if exist "%~dp0platform-tools\adb.exe" set "ADB=%~dp0platform-tools\adb.exe"
if not defined ADB if exist "C:\Program Files\Meta Quest Developer Hub\resources\bin\adb.exe" set "ADB=C:\Program Files\Meta Quest Developer Hub\resources\bin\adb.exe"
if not defined ADB where adb >nul 2>&1 && set "ADB=adb"
if not defined ADB (
    echo [ERROR] adb.exe not found ^(bundled / MQDH / PATH^).
    goto :end
)

REM ---- wait for a USB-connected headset (up to ~60s) ----
echo [1/5] Waiting for the headset over USB ^(plug in + approve "Allow USB debugging"^)...
set "USB="
for /L %%N in (1,1,30) do (
    set "USB="
    for /f "skip=1 tokens=1,2" %%A in ('"!ADB!" devices') do (
        if "%%B"=="device" (
            set "DEV=%%A"
            REM WiFi serials contain a colon (ip:port); USB serials do not
            if "!DEV::=!"=="!DEV!" set "USB=%%A"
        )
    )
    if defined USB goto :haveusb
    ping -n 3 127.0.0.1 >nul
)
echo [ERROR] No headset detected over USB. Plug it in, approve USB debugging on the
echo         headset, then run this again.
goto :end

:haveusb
echo       USB device: !USB!

REM ---- install the app only if it isn't already installed ----
"!ADB!" -s !USB! shell pm list packages 2>nul | findstr /c:"%PKG%" >nul
if !errorlevel!==0 (
    echo [2/5] App already installed - skipping install.
) else (
    set "APK="
    for /f "delims=" %%F in ('dir /b /a-d /o-d "%~dp0*.apk" 2^>nul') do if not defined APK set "APK=%~dp0%%F"
    if not defined APK (
        echo [ERROR] No .apk found next to this script. Put the built APK here and run again.
        goto :end
    )
    echo [2/5] Installing !APK! ...
    "!ADB!" -s !USB! install -r "!APK!"
    if errorlevel 1 (
        echo [ERROR] APK install failed.
        goto :end
    )
)

REM ---- switch to WiFi adb ----
echo [3/5] Enabling WiFi adb ^(tcpip 5555^)...
"!ADB!" -s !USB! tcpip 5555

echo [4/5] Reading the headset's WiFi IP...
REM `tcpip` restarts adbd on the headset, so the USB connection drops for a few
REM seconds - retry the IP read until the device is back (up to ~20s).
REM Redirect to a temp file first, then FOR /F reads the FILE (not a command string) - avoids a FOR /F
REM parsing trap where '"quoted adb path with spaces" ^| findstr' inside the command-string form gets
REM mis-tokenized (adb.exe lives under "Program Files", so this bites every install).
set "WIFI="
set "IPTRIES=0"
:read_ip
set /a IPTRIES+=1
ping -n 3 127.0.0.1 >nul
set "ROUTETMP=%TEMP%\lego_ip_route_%RANDOM%.txt"
"!ADB!" -s !USB! shell ip route > "!ROUTETMP!" 2>nul
for /f "tokens=9" %%i in ('findstr "src" "!ROUTETMP!" 2^>nul') do set "WIFI=%%i"
del /q "!ROUTETMP!" 2>nul
REM Fallback: when the headset thinks WiFi has "no internet" (captive-portal check
REM blocked, common in China), the main route table can be empty even though wlan0
REM still has an IP - read it straight off the interface instead.
if "!WIFI!"=="" (
    set "ADDRTMP=%TEMP%\lego_wlan_addr_%RANDOM%.txt"
    "!ADB!" -s !USB! shell ip -4 addr show wlan0 > "!ADDRTMP!" 2>nul
    for /f "tokens=2" %%i in ('findstr /c:"inet " "!ADDRTMP!" 2^>nul') do for /f "delims=/ tokens=1" %%j in ("%%i") do set "WIFI=%%j"
    del /q "!ADDRTMP!" 2>nul
)
if "!WIFI!"=="" if !IPTRIES! lss 10 goto :read_ip
if "!WIFI!"=="" (
    echo [ERROR] Could not read the headset's WiFi IP. Is the headset connected to WiFi?
    goto :end
)
echo       WiFi address: !WIFI!:5555
"!ADB!" connect !WIFI!:5555

REM The WiFi connection needs its own debugging authorization when the USB prompt
REM was approved without "Always allow from this computer" - poll for up to 60s.
set "WSTATE="
set "AUTHHINT="
set "AUTHTRIES=0"
:wait_auth
set "WSTATE="
for /f "skip=1 tokens=1,2" %%A in ('"!ADB!" devices') do if "%%A"=="!WIFI!:5555" set "WSTATE=%%B"
if "!WSTATE!"=="device" goto :auth_done
if "!WSTATE!"=="unauthorized" if not defined AUTHHINT (
    echo       Headset shows UNAUTHORIZED: put the headset on and tap
    echo       "Always allow from this computer" then Allow. Waiting up to 60s...
    set "AUTHHINT=1"
)
set /a AUTHTRIES+=1
if !AUTHTRIES! geq 30 goto :auth_done
ping -n 3 127.0.0.1 >nul
"!ADB!" connect !WIFI!:5555 >nul 2>&1
goto :wait_auth
:auth_done
if not "!WSTATE!"=="device" (
    if "!WSTATE!"=="" set "WSTATE=not connected"
    echo [WARN] !WIFI!:5555 is still "!WSTATE!" - approve the debugging prompt in the
    echo        headset, then run this script again.
)

echo [5/5] Device list:
"!ADB!" devices -l
echo.
echo Done. Once !WIFI!:5555 shows as 'device' above, you can UNPLUG the USB cable.

:end
echo.
pause
endlocal
