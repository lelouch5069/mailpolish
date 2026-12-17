@echo off
setlocal
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
set WPF=%FW%\WPF
set OUTDIR=%~dp0bin
if not exist "%OUTDIR%" mkdir "%OUTDIR%"

echo Compiling MailPolishDesktop.exe (.NET 4.8 WPF + Outlook COM)...
"%FW%\csc.exe" /nologo /target:winexe /optimize+ /platform:anycpu ^
  /out:"%OUTDIR%\MailPolishDesktop.exe" ^
  /reference:"%WPF%\PresentationFramework.dll" ^
  /reference:"%WPF%\PresentationCore.dll" ^
  /reference:"%WPF%\WindowsBase.dll" ^
  /reference:"%WPF%\UIAutomationClient.dll" ^
  /reference:"%WPF%\UIAutomationTypes.dll" ^
  /reference:"%FW%\System.Xaml.dll" ^
  /reference:"%FW%\System.Net.Http.dll" ^
  /reference:"%FW%\System.Web.Extensions.dll" ^
  /reference:"%FW%\System.Windows.Forms.dll" ^
  /reference:"%FW%\System.Drawing.dll" ^
  /reference:"%FW%\Microsoft.CSharp.dll" ^
  "%~dp0SettingsStore.cs" ^
  "%~dp0TextUtil.cs" ^
  "%~dp0AiClient.cs" ^
  "%~dp0OutlookBridge.cs" ^
  "%~dp0ThemePalette.cs" ^
  "%~dp0FloatingOrbWindow.cs" ^
  "%~dp0QuickPreviewWindow.cs" ^
  "%~dp0SelectionToolbarWindow.cs" ^
  "%~dp0SettingsWindow.cs" ^
  "%~dp0PopoverWindow.cs" ^
  "%~dp0Program.cs"

if errorlevel 1 (
  echo Build failed!
  exit /b 1
)
echo Build succeeded: %OUTDIR%\MailPolishDesktop.exe
endlocal
