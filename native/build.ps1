param([switch]$Package)
$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
if(!(Test-Path 'out/VoiceEngine.exe') -or (Get-Item worker.cpp,limits.hpp | Sort-Object LastWriteTime -Descending | Select-Object -First 1).LastWriteTime -gt (Get-Item out/VoiceEngine.exe).LastWriteTime){
    & .\worker.cmd
    if($LASTEXITCODE){throw 'Worker build failed'}
}
$compiler=Get-ChildItem "${env:ProgramFiles(x86)}\Microsoft Visual Studio\*\*\MSBuild\Current\Bin\Roslyn\csc.exe" |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
$wpf="$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\WPF"
$refs='WindowsBase','PresentationCore','PresentationFramework','UIAutomationClient','UIAutomationTypes','WindowsFormsIntegration' | ForEach-Object {"/r:$wpf\$_.dll"}
$assets='/resource:catalog.tsv,catalog.tsv','/resource:Tiles.xaml,tiles','/resource:Fields.xaml,fields','/resource:Panel.xaml,panel','/resource:Tray.xaml,tray','/resource:Brand.png,Brand.png','/resource:VoiceKey.ico,VoiceKey.ico','/resource:Recording.ico,Recording.ico','/resource:Processing.ico,Processing.ico'
$assets+='/resource:Files.xaml,files','/resource:History.xaml,history','/resource:Dashboard.xaml,dashboard'
$assets+='/resource:benchmark.wav,benchmark.wav'
& $compiler.FullName /nologo /target:winexe /platform:x64 /langversion:latest /optimize+ /utf8output /codepage:65001 /define:NATIVE /out:out\VoiceKey.exe /win32icon:VoiceKey.ico @assets /resource:..\bubble.wav,bubble.wav /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.Net.Http.dll /r:System.Security.dll /r:System.Xaml.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll @refs ..\Program.cs ..\Speech.cs ..\Settings.cs ..\Desktop.cs ..\Microphone.cs *.cs
if($LASTEXITCODE){throw 'Client build failed'}
$ort=if($env:ORT_ROOT){$env:ORT_ROOT}else{"$PSScriptRoot\sandbox\ort\onnxruntime-win-x64-1.23.2"}
if(!(Test-Path (Join-Path $ort 'include\onnxruntime_cxx_api.h'))){throw "Set ORT_ROOT to the ONNX Runtime 1.23.2 SDK"}
if(!(Test-Path 'out/GigaEngine.exe') -or (Get-Item giga.cpp,limits.hpp | Sort-Object LastWriteTime -Descending | Select-Object -First 1).LastWriteTime -gt (Get-Item out/GigaEngine.exe).LastWriteTime){
    & .\giga.cmd
    if($LASTEXITCODE){throw 'Giga engine build failed'}
}
if(!(Test-Path 'out/TinyEngine.exe') -or !(Test-Path 'out/LICENSE.tinyasr.txt') -or (Get-Item tiny.rs,tiny.cpp,tiny.cmd,tiny.ps1,limits.hpp | Sort-Object LastWriteTime -Descending | Select-Object -First 1).LastWriteTime -gt (Get-Item out/TinyEngine.exe).LastWriteTime){
    & .\tiny.ps1
}
if($Package){
    Copy-Item (Join-Path $ort 'LICENSE') out\LICENSE.onnxruntime.txt -Force
    $nsis=if($env:NSIS_ROOT){$env:NSIS_ROOT}else{"$PSScriptRoot\tools\nsis-3.11"}
    & "$nsis\makensis.exe" /V2 /INPUTCHARSET UTF8 VoiceKey.nsi
    if($LASTEXITCODE){throw 'Setup build failed'}
    Get-Item out\VoiceKey-Setup.exe | Select-Object FullName,Length
}
