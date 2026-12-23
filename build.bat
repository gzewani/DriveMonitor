@echo off
setlocal

rem Builds DriveMonitor.exe with Roslyn from the newest installed .NET SDK.
rem The in-box csc.exe (v4.0.30319) only supports C# 5, while the sources use C# 8.

set "ROOT=%~dp0"
set "FW=C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
set "CSC="

for /f "delims=" %%D in ('dir /b /ad /o-n "C:\Program Files\dotnet\sdk\*" 2^>nul') do (
    if exist "C:\Program Files\dotnet\sdk\%%D\Roslyn\bincore\csc.dll" (
        set "CSC=C:\Program Files\dotnet\sdk\%%D\Roslyn\bincore\csc.dll"
        goto :compile
    )
)

echo [ERROR] Roslyn csc.dll not found under "C:\Program Files\dotnet\sdk".
echo         Install any .NET SDK, or edit this script to point at csc.dll directly.
exit /b 2

:compile
echo Compiler: %CSC%

dotnet "%CSC%" -nologo -utf8output -nostdlib+ -noconfig -target:winexe -platform:x64 ^
  -win32manifest:"%ROOT%src\app.manifest" ^
  -out:"%ROOT%DriveMonitor.exe" ^
  -r:"%FW%\mscorlib.dll" ^
  -r:"%FW%\System.dll" ^
  -r:"%FW%\System.Core.dll" ^
  -r:"%FW%\System.Drawing.dll" ^
  -r:"%FW%\System.Windows.Forms.dll" ^
  -r:"%FW%\System.Management.dll" ^
  -r:"%FW%\System.Web.Extensions.dll" ^
  "%ROOT%src\*.cs"

if errorlevel 1 (
    echo [ERROR] Build failed.
    exit /b 1
)

echo OK: %ROOT%DriveMonitor.exe
endlocal
exit /b 0