@echo off
setlocal

set CSC="%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist %CSC% set CSC="%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist %CSC% (
    echo Could not find csc.exe under %WINDIR%\Microsoft.NET. Requires .NET Framework 4.x.
    exit /b 1
)

echo Building switch.exe ...
%CSC% /nologo /platform:x64 /out:switch.exe src\Program.cs
if errorlevel 1 exit /b 1

echo Building LgTrayApp.exe ...
%CSC% /nologo /platform:x64 /target:winexe /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /out:LgTrayApp.exe src\TrayApp.cs
if errorlevel 1 exit /b 1

echo Building tools\Diagnose.exe ...
%CSC% /nologo /platform:x64 /out:tools\Diagnose.exe tools\Diagnose.cs
if errorlevel 1 exit /b 1

echo Done.
