@echo off
setlocal
cd /d "%~dp0"
set "fx=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
"%fx%\csc.exe" /nologo /target:winexe /platform:x64 /codepage:65001 /optimize+ /debug- /out:StillBlend.exe /resource:Studio.xaml,Studio.xaml /r:"%fx%\WPF\PresentationFramework.dll" /r:"%fx%\WPF\PresentationCore.dll" /r:"%fx%\WPF\WindowsBase.dll" /r:"%fx%\System.Xaml.dll" /r:System.Core.dll /r:System.dll Photos.cs Renderer.cs Studio.cs
exit /b %errorlevel%

