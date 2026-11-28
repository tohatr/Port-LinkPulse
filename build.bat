@echo off
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
"%CSC%" /nologo /codepage:65001 /target:winexe /out:PortLinkPulse.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll PortLinkPulse.cs
if exist PortLinkPulse.exe (echo.& echo Gotovo: PortLinkPulse.exe) else (echo.& echo Oshibka sborki)
pause
