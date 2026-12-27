@echo off
setlocal
set "DOTNET_X64=%ProgramFiles%\dotnet\dotnet.exe"
if defined ProgramW6432 set "DOTNET_X64=%ProgramW6432%\dotnet\dotnet.exe"
if exist "%DOTNET_X64%" (
  "%DOTNET_X64%" --list-runtimes | findstr /B /C:"Microsoft.WindowsDesktop.App 10." >nul
  if not errorlevel 1 (
    echo .NET 10 Desktop Runtime x64 is already installed.
    pause
    exit /b 0
  )
)
where winget.exe >nul 2>&1
if errorlevel 1 goto manual
echo Installing Microsoft .NET 10 Desktop Runtime x64...
winget install --id Microsoft.DotNet.DesktopRuntime.10 --exact --architecture x64 --source winget
if errorlevel 1 goto manual
if not exist "%DOTNET_X64%" goto manual
"%DOTNET_X64%" --list-runtimes | findstr /B /C:"Microsoft.WindowsDesktop.App 10." >nul
if errorlevel 1 goto manual
echo Installation complete. You can now open Command Panel.
pause
exit /b 0
:manual
echo Please install .NET 10 Desktop Runtime x64 from the official Microsoft page.
start "" "https://dotnet.microsoft.com/download/dotnet/10.0"
pause
exit /b 1
