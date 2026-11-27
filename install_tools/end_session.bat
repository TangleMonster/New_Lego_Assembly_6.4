@echo off
REM ==================================================================================
REM  end_session.bat  -  RESEARCHER runs this when the participant FINISHES a session
REM  (started with start_session.bat). After this, run collect_logs.bat.
REM ==================================================================================
setlocal
cd /d "%~dp0"

set "PY=%~dp0.venv\Scripts\python.exe"
if not exist "%PY%" (
    echo [ERROR] %PY% not found - run start_server.bat once first.
    pause
    exit /b 1
)

echo [session] ending the active session ...
"%PY%" "%~dp0server\study_cli.py" end --reason operator
if errorlevel 1 (
    echo.
    echo [WARN] no active session to end, or the server is not running.
) else (
    echo.
    echo [session] ENDED. Now run collect_logs.bat to gather the data.
)
pause
endlocal
