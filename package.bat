@echo off
setlocal

rem Assembles a self-contained portable folder: DriveMonitor.exe plus the bundled
rem smartctl/drivedb and the GPL license texts required for redistribution.
rem Output: dist\DriveMonitor\ and dist\DriveMonitor-portable.zip

set "ROOT=%~dp0"
set "DIST=%ROOT%dist\DriveMonitor"

if not exist "%ROOT%DriveMonitor.exe" (
    echo [INFO] DriveMonitor.exe missing, building first...
    call "%ROOT%build.bat"
    if errorlevel 1 exit /b 1
)

if not exist "%DIST%" mkdir "%DIST%"

copy /Y "%ROOT%DriveMonitor.exe" "%DIST%\" >nul || exit /b 1
copy /Y "%ROOT%bundle\smartctl.exe" "%DIST%\" >nul || exit /b 1
copy /Y "%ROOT%bundle\drivedb.h" "%DIST%\" >nul || exit /b 1
copy /Y "%ROOT%bundle\LICENSE-smartmontools.txt" "%DIST%\" >nul || exit /b 1
copy /Y "%ROOT%bundle\AUTHORS-smartmontools.txt" "%DIST%\" >nul || exit /b 1

set "ZIP=%ROOT%dist\DriveMonitor-portable.zip"
if exist "%ZIP%" del /Q "%ZIP%"
powershell -NoProfile -ExecutionPolicy Bypass -Command "Compress-Archive -LiteralPath '%DIST%' -DestinationPath '%ZIP%'" || exit /b 1

echo OK portable folder: %DIST%
echo OK portable zip    : %ZIP%
endlocal
exit /b 0