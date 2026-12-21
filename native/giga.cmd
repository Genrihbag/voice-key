@echo off
setlocal
cd /d "%~dp0"
if not defined ORT_ROOT set "ORT_ROOT=%~dp0sandbox\ort\onnxruntime-win-x64-1.23.2"
if not exist out mkdir out
for /f "usebackq tokens=*" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VS=%%i"
call "%VS%\VC\Auxiliary\Build\vcvars64.bat" >nul
if errorlevel 1 exit /b 1
cl /nologo /O2 /MT /EHsc /std:c++17 /I"%ORT_ROOT%\include" /Fo:out\giga.obj /Fe:out\GigaEngine.exe giga.cpp "%ORT_ROOT%\lib\onnxruntime.lib"
