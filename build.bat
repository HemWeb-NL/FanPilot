@echo off
setlocal
cd /d "%~dp0"
set VERSION=1.1.0

echo ============================================
echo   FanPilot %VERSION% - build app + MSI installer
echo ============================================
echo.

rem ---- 1. Make sure a .NET SDK (8 or newer) is installed - the runtime alone can't build ----
call :find_sdk
if "%SDK_OK%"=="1" goto :build

echo [!] No .NET SDK found. (You may have the .NET *runtime*, but building needs the SDK.)
echo.
where winget >nul 2>nul
if not "%errorlevel%"=="0" goto :manual_sdk

choice /c YN /m "Install the .NET 8 SDK now with winget"
if not "%errorlevel%"=="1" goto :manual_sdk

winget install --id Microsoft.DotNet.SDK.8 -e --accept-source-agreements --accept-package-agreements
set "PATH=%ProgramFiles%\dotnet;%PATH%"
call :find_sdk
if "%SDK_OK%"=="1" goto :build
echo.
echo [!] The SDK was installed but isn't visible in this window yet.
echo     Close this window and double-click build.bat again.
pause
exit /b 1

:manual_sdk
echo Install the .NET 8 SDK from https://dotnet.microsoft.com/download/dotnet/8.0
echo (choose "SDK", not "Runtime"), then run build.bat again.
pause
exit /b 1

rem ---- 2. Build ----
:build
echo Using .NET SDK %SDK_VERSION%
echo.
echo [1/2] Building FanPilot.exe ...
dotnet publish FanPilot.csproj -c Release -o publish -p:Version=%VERSION%
if not "%errorlevel%"=="0" goto :failed
if not exist "publish\FanPilot.exe" goto :failed

echo.
echo [2/2] Building the MSI installer (WiX Toolset is downloaded automatically the first time) ...
dotnet build installer\FanPilot.wixproj -c Release -p:ProductVersion=%VERSION%
if not "%errorlevel%"=="0" goto :failed

rem WiX may place the MSI in a culture subfolder - bring it to dist\
if not exist "dist\FanPilot-%VERSION%.msi" (
  for /r dist %%F in (*.msi) do copy /y "%%F" "dist\" >nul 2>nul
  for /r installer\bin %%F in (*.msi) do copy /y "%%F" "dist\" >nul 2>nul
)
if not exist "dist\FanPilot-%VERSION%.msi" goto :failed

echo.
echo ============================================
echo   Done!
echo   Installer:  %~dp0dist\FanPilot-%VERSION%.msi
echo   Portable:   %~dp0publish\FanPilot.exe
echo ============================================
explorer "%~dp0dist"
pause
exit /b 0

:failed
echo.
echo [!] Build failed - see the messages above.
echo     Tip: copy the text of this window and send it over so the problem can be fixed.
pause
exit /b 1

rem ---- helper: sets SDK_OK=1 and SDK_VERSION if an SDK 8.x or newer is installed ----
:find_sdk
set "SDK_OK=0"
set "SDK_VERSION="
where dotnet >nul 2>nul
if not "%errorlevel%"=="0" exit /b 0
for /f "tokens=1" %%V in ('dotnet --list-sdks 2^>nul') do (
  for /f "tokens=1 delims=." %%M in ("%%V") do (
    if %%M GEQ 8 (
      set "SDK_OK=1"
      set "SDK_VERSION=%%V"
    )
  )
)
exit /b 0
