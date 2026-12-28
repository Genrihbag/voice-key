@echo off
setlocal
cd /d "%~dp0"
for /f "usebackq tokens=*" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VS=%%i"
call "%VS%\VC\Auxiliary\Build\vcvars64.bat" >nul || exit /b 1
cl /nologo /O2 /MD /c /Fo:out\tiny.obj tiny.cpp || exit /b 1
if not defined RUSTC set "RUSTC=rustc"
"%RUSTC%" --edition=2024 -O --crate-name tinyasr --crate-type rlib --cfg "feature=\"std\"" "%~1\src\lib.rs" -o out\libtinyasr.rlib || exit /b 1
"%RUSTC%" --edition=2024 -O tiny.rs --extern tinyasr=out\libtinyasr.rlib -C link-arg=out\tiny.obj -o out\TinyEngine.exe
