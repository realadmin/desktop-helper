@echo off
rem Build DesktopHelper.exe with the .NET Framework csc that ships with Windows.
set FW=C:\Windows\Microsoft.NET\Framework64\v4.0.30319
"%FW%\csc.exe" /nologo /target:winexe /platform:anycpu /optimize+ ^
  /out:DesktopHelper.exe /win32manifest:src\app.manifest /win32icon:src\app.ico ^
  /reference:"%FW%\WPF\PresentationFramework.dll" ^
  /reference:"%FW%\WPF\PresentationCore.dll" ^
  /reference:"%FW%\WPF\WindowsBase.dll" ^
  /reference:"%FW%\System.Xaml.dll" ^
  /reference:"%FW%\System.Windows.Forms.dll" ^
  /reference:"%FW%\System.Drawing.dll" ^
  /reference:"%FW%\System.Web.Extensions.dll" ^
  /reference:"%FW%\WPF\UIAutomationClient.dll" ^
  /reference:"%FW%\WPF\UIAutomationTypes.dll" ^
  src\Program.cs src\Ui.cs src\Core.cs src\Native.cs src\UiAutomation.cs src\Background.cs
