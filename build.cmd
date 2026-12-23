@echo off
rem Builds ExplorerSwipe.exe with the C# compiler that ships with Windows.
setlocal
cd /d "%~dp0"
set "FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
"%FW%\csc.exe" /nologo /codepage:65001 /optimize+ /platform:x64 /target:winexe /win32icon:ExplorerSwipe.ico /out:ExplorerSwipe.exe /lib:"%FW%\WPF" /r:UIAutomationClient.dll /r:UIAutomationTypes.dll /r:WindowsBase.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll ExplorerSwipe.cs
exit /b %ERRORLEVEL%
