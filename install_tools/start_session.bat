@echo off
REM ==================================================================================
REM  start_session.bat  -  RESEARCHER runs this at the START of each experiment session,
REM  AFTER the server is already running (start_server.bat).
REM
REM  It tags everything the server records from now on with the participant id and
REM  condition (session id), so the data doesn't land untagged in _unsessioned.
REM
REM  Usage: double-click (it prompts), or:  start_session.bat P07 vr_treatment
REM  At the END of the session run end_session.bat, then collect_logs.bat.
REM ==================================================================================
setlocal enabledelayedexpansion
cd /d "%~dp0"

set "PY=%~dp0.venv\Scripts\python.exe"
if not exist "%PY%" (
    echo [ERROR] %PY% not found - run start_server.bat once first ^(it creates the Python environment^).
    pause
    exit /b 1
)

set "PID=%~1"
if "%PID%"=="" set /p "PID=Participant id (e.g. P07): "
if "%PID%"=="" (
    echo [ERROR] participant id is required.
    pause
    exit /b 1
)

set "COND=%~2"
if "%COND%"=="" set /p "COND=Condition (baseline / treatment): "
if "%COND%"=="" (
    echo [ERROR] condition is required.
    pause
    exit /b 1
)

echo [session] starting: participant=%PID%  condition=%COND%
REM --force ends any session someone forgot to close, so this is always safe to run.
"%PY%" "%~dp0server\study_cli.py" start "%PID%" "%COND%" --force
if errorlevel 1 (
    echo.
    echo [ERROR] could not start the session - is the server running? ^(start_server.bat^)
) else (
    echo.
    echo [session] STARTED. When the participant finishes: end_session.bat, then collect_logs.bat.
)
pause
endlocal
