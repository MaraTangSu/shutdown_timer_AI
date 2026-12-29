@echo off
cd /d "%~dp0"
rem Builds ShutdownTimer.exe using the C# compiler bundled with .NET Framework 4.x
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
if not exist "%CSC%" (
  echo csc.exe not found. .NET Framework 4.x is required.
  pause
  exit /b 1
)
for %%I in ("%CSC%") do set FW=%%~dpI
"%CSC%" /nologo /target:winexe /codepage:65001 /optimize+ /win32icon:timer.ico /out:ShutdownTimer.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Xaml.dll /r:"%FW%WPF\PresentationCore.dll" /r:"%FW%WPF\WindowsBase.dll" "%~dp0Program.cs"
if errorlevel 1 (
  echo Build failed.
) else (
  echo Done: ShutdownTimer.exe
)
pause
