@echo off
REM ==================================================================================
REM  start_server.bat  -  RESEARCHER runs this (via remote desktop) to launch the VLM server.
REM
REM  Handles the remote-deployment landmines in one click:
REM    * opens the Windows firewall for the HTTP + UDP-discovery ports (needs admin -> self-elevates)
REM    * points the server at a real adb.exe (bundled platform-tools -> MQDH -> PATH)
REM    * clears ONLY stale/offline adb entries (leaves a live WiFi headset connected) so
REM      auto-pick doesn't fail with an ambiguity error
REM    * runs from server\ so ChromaDB finds rag_db\ (its path is CWD-relative)
REM    * copies .env.example -> .env on first run (you still must fill the API keys)
REM
REM  Ports default to 8000 (HTTP) / 8001 (UDP discovery). If you change them, change the
REM  matching values in the Unity ServerConfig / CompositionRoot.discoveryPort too.
REM ==================================================================================
setlocal enabledelayedexpansion

set "HTTP_PORT=8000"
set "DISCOVERY_PORT=8001"

REM ---- self-elevate so the firewall rules can be added ----
net session >nul 2>&1
if %errorlevel% neq 0 (
    echo Requesting administrator privileges ^(for the firewall rules^)...
    powershell -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
    exit /b
)

cd /d "%~dp0"

REM ---- sanity: this .bat MUST sit next to the package's server\ folder (server\server.py) ----
REM   Guards the #1 support case: running a stray/duplicated start_server.bat from the WRONG
REM   folder, or a doubled "lego_server_package_windows\lego_server_package_windows" from Windows
REM   "Extract All". Without this the failure is a cryptic uv/python "file not found" cascade.
if not exist "%~dp0server\server.py" (
    echo [ERROR] Wrong location: there is no "server\server.py" next to this script.
    echo         This script is running from:  %~dp0
    echo.
    echo         Run the start_server.bat that sits INSIDE the lego_server_package_windows folder
    echo         - the one that also contains the "server" and "platform-tools" folders.
    echo         If Windows made a doubled ...\lego_server_package_windows\lego_server_package_windows
    echo         folder, go one level deeper and run it there.
    echo.
    pause
    endlocal
    exit /b 1
)

REM ---- kill zombie servers from a previous launch (they hold the ports -> WinError 10048) ----
REM   Closing the console window does not always kill the python underneath; the next launch
REM   then fails with "[WinError 10048] only one usage of each socket address" and exits.
set "PORT_BUSY="
netstat -ano | findstr /c:":%HTTP_PORT% " | findstr /c:"LISTENING" >nul 2>&1 && set "PORT_BUSY=1"
netstat -ano | findstr /c:"UDP" | findstr /c:":%DISCOVERY_PORT% " >nul 2>&1 && set "PORT_BUSY=1"
if defined PORT_BUSY (
    echo [cleanup] ports %HTTP_PORT%/%DISCOVERY_PORT% already in use - killing stale server.py processes ...
    powershell -NoProfile -Command "Get-CimInstance Win32_Process -Filter \"Name like 'python%%'\" | Where-Object { $_.CommandLine -match 'server\.py' } | ForEach-Object { Write-Host ('[cleanup]   killing PID ' + $_.ProcessId); Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }"
    ping -n 3 127.0.0.1 >nul
    netstat -ano | findstr /c:":%HTTP_PORT% " | findstr /c:"LISTENING" >nul 2>&1
    if not errorlevel 1 (
        echo [ERROR] port %HTTP_PORT% is still in use by another program ^(not our server^).
        echo         Find it with:  netstat -ano ^| findstr :%HTTP_PORT%
        echo         then close that program and run this script again.
        pause
        endlocal
        exit /b 1
    )
)

REM ---- locate adb: bundled platform-tools -> MQDH -> PATH ----
set "ADB="
if exist "%~dp0platform-tools\adb.exe" set "ADB=%~dp0platform-tools\adb.exe"
if not defined ADB if exist "C:\Program Files\Meta Quest Developer Hub\resources\bin\adb.exe" set "ADB=C:\Program Files\Meta Quest Developer Hub\resources\bin\adb.exe"
if not defined ADB where adb >nul 2>&1 && set "ADB=adb"
if not defined ADB (
    echo [WARN] adb.exe not found ^(bundled / MQDH / PATH^). Metacam capture will fail until adb is available.
) else (
    echo [adb] using: !ADB!
    set "ADB_PATH=!ADB!"
)

REM ---- firewall: allow inbound HTTP + UDP discovery (idempotent: delete-then-add) ----
echo [firewall] allowing inbound TCP %HTTP_PORT% + UDP %DISCOVERY_PORT% ...
netsh advfirewall firewall delete rule name="Lego VLM HTTP" >nul 2>&1
netsh advfirewall firewall add rule name="Lego VLM HTTP" dir=in action=allow protocol=TCP localport=%HTTP_PORT% >nul
netsh advfirewall firewall delete rule name="Lego VLM Discovery" >nul 2>&1
netsh advfirewall firewall add rule name="Lego VLM Discovery" dir=in action=allow protocol=UDP localport=%DISCOVERY_PORT% >nul

REM ---- clear only OFFLINE/stale adb entries (keep any live WiFi headset) ----
if defined ADB (
    "!ADB!" start-server >nul 2>&1
    for /f "skip=1 tokens=1,2" %%A in ('"!ADB!" devices') do (
        if "%%B"=="offline" (
            echo [adb] dropping stale entry %%A
            "!ADB!" disconnect %%A >nul 2>&1
        )
    )
)

REM ---- .env sanity ----
if not exist "%~dp0server\.env" (
    echo [WARN] server\.env missing - copying .env.example. FILL IN THE API KEYS before real use.
    copy /y "%~dp0server\.env.example" "%~dp0server\.env" >nul
)

REM ---- ensure uv (self-contained Python + dependency manager) ----
set "PATH=%USERPROFILE%\.local\bin;%PATH%"
where uv >nul 2>&1
if errorlevel 1 (
    echo [setup] installing uv ^(one-time, needs internet^)...
    powershell -ExecutionPolicy Bypass -Command "irm https://astral.sh/uv/install.ps1 | iex"
)

REM ---- create the venv + install deps on first run (cached afterwards) ----
if not exist "%~dp0.venv\Scripts\python.exe" (
    echo [setup] creating Python 3.12 environment ^(first run, needs internet, a few minutes^)...
    uv venv "%~dp0.venv" --python 3.12
    uv pip install --python "%~dp0.venv\Scripts\python.exe" -r "%~dp0server\requirements.txt"
)
if not exist "%~dp0.venv\Scripts\python.exe" (
    echo [ERROR] Python environment setup failed ^(see messages above^). Cannot start the server.
    pause
    endlocal
    exit /b 1
)

REM ---- NVIDIA GPU present -> install cuBLAS/cuDNN so voice (Whisper) runs on the GPU ----
REM   One-time ~1.5 GB download into .venv. Machines without an NVIDIA GPU skip this entirely;
REM   server.py then falls back to CPU whisper (works, just slower). Safe to fail: only a WARN.
REM   The _cpu package pins WHISPER_DEVICE=cpu in server\.env - CUDA would never be used there,
REM   so the download is skipped even on an NVIDIA machine.
set "SKIP_CUDA="
findstr /b /c:WHISPER_DEVICE=cpu "%~dp0server\.env" >nul 2>&1 && set "SKIP_CUDA=1"
if defined SKIP_CUDA (
    echo [setup] CPU-only package ^(server\.env pins WHISPER_DEVICE=cpu^) - skipping CUDA setup.
) else (
    where nvidia-smi >nul 2>&1
    if not errorlevel 1 (
        if not exist "%~dp0.venv\Lib\site-packages\nvidia\cublas\bin\cublas64_12.dll" (
            echo [setup] NVIDIA GPU detected - installing CUDA libraries for fast voice transcription ^(one-time, ~1.5 GB^)...
            uv pip install --python "%~dp0.venv\Scripts\python.exe" nvidia-cublas-cu12==12.9.2.10 nvidia-cudnn-cu12==9.23.2.1
            if errorlevel 1 echo [WARN] CUDA library install failed - voice will run on CPU ^(slower^). Retried on next launch.
        )
    )
)

REM ---- bundled HF model cache (avoids re-downloading whisper) ----
if exist "%~dp0hf_cache" set "HF_HOME=%~dp0hf_cache"

REM ---- open the experimenter monitor page once the server answers /health ----
REM   Background poller (up to ~5 min: a first launch may download models before uvicorn binds);
REM   opens http://localhost:%HTTP_PORT%/monitor in the default browser exactly once.
start "" /min powershell -NoProfile -Command "for($i=0;$i -lt 150;$i++){try{Invoke-WebRequest -UseBasicParsing http://localhost:%HTTP_PORT%/health -TimeoutSec 2 | Out-Null; Start-Process 'http://localhost:%HTTP_PORT%/monitor'; break}catch{Start-Sleep 2}}"

REM ---- launch from server\ so rag_db\ resolves ----
echo.
echo [server] http://0.0.0.0:%HTTP_PORT%   (discovery UDP %DISCOVERY_PORT%)
echo [server] monitor page opens at http://localhost:%HTTP_PORT%/monitor when the server is ready
echo [server] launching ...
echo.
cd /d "%~dp0server"
"%~dp0.venv\Scripts\python.exe" server.py

echo.
echo [server] process exited.
pause
endlocal
