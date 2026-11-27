@echo off
REM ==================================================================================
REM  collect_logs.bat  -  RESEARCHER runs this AFTER each experiment session.
REM
REM  Gathers ALL of that session's data into one timestamped, participant-tagged folder
REM  and archives it to send back:
REM    * Quest study logs  - pulled over the already-connected WiFi adb (no need to touch
REM                          the headset): StudyLogs (the objective-data truth source) + PipelineLogs
REM    * server logs       - server\study_logs (server-side events) + server\uploads (verify frames)
REM
REM  Usage: double-click (it prompts for the participant id), or:  collect_logs.bat P07
REM  Does NOT delete anything from the headset or server - safe to run repeatedly.
REM ==================================================================================
setlocal enabledelayedexpansion

set "PKG=com.ziangchen.legoassembly"
set "QUEST_FILES=/storage/emulated/0/Android/data/%PKG%/files"

cd /d "%~dp0"

REM ---- participant id (arg or prompt) ----
set "PID=%~1"
if "%PID%"=="" set /p "PID=Enter participant id (e.g. P07): "
if "%PID%"=="" set "PID=unknown"
set "PID=%PID: =_%"

REM ---- locale-independent timestamp ----
for /f "delims=" %%i in ('powershell -NoProfile -Command "Get-Date -Format yyyyMMdd_HHmmss"') do set "STAMP=%%i"

set "SESSION=%PID%_%STAMP%"
set "OUT=%~dp0collected\%SESSION%"
mkdir "%OUT%\quest"  2>nul
mkdir "%OUT%\server" 2>nul
echo [collect] output folder: %OUT%

REM ---- locate adb (bundled -> MQDH -> PATH) ----
set "ADB="
if exist "%~dp0platform-tools\adb.exe" set "ADB=%~dp0platform-tools\adb.exe"
if not defined ADB if exist "C:\Program Files\Meta Quest Developer Hub\resources\bin\adb.exe" set "ADB=C:\Program Files\Meta Quest Developer Hub\resources\bin\adb.exe"
if not defined ADB where adb >nul 2>&1 && set "ADB=adb"

REM ---- pull Quest logs over adb (best-effort; needs the headset reachable) ----
if defined ADB (
    echo [collect] pulling Quest StudyLogs over adb ...
    "!ADB!" pull "%QUEST_FILES%/StudyLogs"    "%OUT%\quest"
    "!ADB!" pull "%QUEST_FILES%/PipelineLogs" "%OUT%\quest" 2>nul
    if not exist "%OUT%\quest\StudyLogs" echo [WARN] no StudyLogs pulled - is the headset connected over adb ^(run deploy_headset first^)?
) else (
    echo [WARN] adb not found - skipping the Quest pull. Copy StudyLogs off the headset manually.
)

REM ---- copy server logs + captures ----
echo [collect] copying server study_logs + uploads ...
if exist "%~dp0server\study_logs" xcopy /e /i /y /q "%~dp0server\study_logs" "%OUT%\server\study_logs" >nul
if exist "%~dp0server\uploads"    xcopy /e /i /y /q "%~dp0server\uploads"    "%OUT%\server\uploads"    >nul

REM ---- archive it. tar ships with Windows 10+; run from inside collected\ with RELATIVE names so the
REM      drive-colon in an absolute path (D:\...) isn't mistaken for a remote host by GNU tar, and so the
REM      command is identical for GNU tar and bsdtar (no --force-local, which bsdtar rejects).
echo [collect] archiving ...
pushd "%~dp0collected"
tar -czf "%SESSION%.tar.gz" "%SESSION%"
popd

echo.
echo [collect] DONE. Send this file to the researcher:
echo     %OUT%.tar.gz
echo.
pause
endlocal
