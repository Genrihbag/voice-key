@echo off
setlocal
cd /d "%~dp0"
if not exist out mkdir out
for /f "usebackq tokens=*" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VS=%%i"
call "%VS%\VC\Auxiliary\Build\vcvars64.bat" >nul
if errorlevel 1 exit /b 1
for %%i in (ggml whisper) do (
  lib /nologo /machine:x64 /def:%%i.def /out:out\%%i.lib
  if errorlevel 1 exit /b 1
)
cl /nologo /O2 /MT /EHsc /std:c++17 /Fo:out\worker.obj /Fe:out\VoiceEngine.exe worker.cpp out\whisper.lib out\ggml.lib
