@echo off
rem Builds src\DummyGame into artifacts\dummygame\DummyGame.exe with the newest installed MSVC.
setlocal
set "VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
if not exist "%VSWHERE%" goto :no_msvc
set "VSROOT="
for /f "usebackq delims=" %%i in (`"%VSWHERE%" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VSROOT=%%i"
if not defined VSROOT goto :no_msvc

rem vcvars64 looks for vswhere.exe on PATH.
set "PATH=%PATH%;%ProgramFiles(x86)%\Microsoft Visual Studio\Installer"
call "%VSROOT%\VC\Auxiliary\Build\vcvars64.bat" >nul
if errorlevel 1 exit /b 1

set "ROOT=%~dp0.."
set "OUT=%ROOT%\artifacts\dummygame"
if not exist "%OUT%" mkdir "%OUT%"
ml64 /nologo /c /W3 /WX /Fo"%OUT%\stub.obj" "%ROOT%\src\DummyGame\stub.asm"
if errorlevel 1 exit /b 1
cl /nologo /std:c++17 /EHsc /O2 /MT /W4 /WX "%ROOT%\src\DummyGame\main.cpp" "%ROOT%\src\DummyGame\window.cpp" "%OUT%\stub.obj" /Fo"%OUT%\\" /Fe"%OUT%\DummyGame.exe" /link /INCREMENTAL:NO /OPT:NOICF user32.lib gdi32.lib d3d11.lib
exit /b %errorlevel%

:no_msvc
echo MSVC was not found. Install Visual Studio Build Tools with the VCTools workload. 1>&2
exit /b 1