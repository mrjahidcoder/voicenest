@echo off
setlocal
set "CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" (
    echo ERROR: .NET 4.x 64-bit csc.exe not found!
    pause
    exit /b 1
)
echo Compiling Native 64-bit VoiceNest.exe (Ultra Mode)...
"%CSC%" /nologo /target:winexe /platform:x64 /optimize+ ^
  /win32icon:"%~dp0native-windows\app.ico" ^
  /out:"%~dp0VoiceNest.exe" ^
  /reference:System.dll ^
  /reference:System.Core.dll ^
  /reference:System.Drawing.dll ^
  /reference:System.Windows.Forms.dll ^
  /reference:System.Web.Extensions.dll ^
  "%~dp0native-windows\Config.cs" ^
  "%~dp0native-windows\BridgeServer.cs" ^
  "%~dp0native-windows\Win32Typer.cs" ^
  "%~dp0native-windows\Win32Stealth.cs" ^
  "%~dp0native-windows\HotkeyHook.cs" ^
  "%~dp0native-windows\WakeWordEngine.cs" ^
  "%~dp0native-windows\FloatingHud.cs" ^
  "%~dp0native-windows\DashboardForm.cs" ^
  "%~dp0native-windows\Program.cs"

if errorlevel 1 (
    echo BUILD FAILED!
    pause
    exit /b 1
)
echo.
echo BUILD SUCCESS: %~dp0VoiceNest.exe
for %%A in ("%~dp0VoiceNest.exe") do echo Size: %%~zA bytes
endlocal
