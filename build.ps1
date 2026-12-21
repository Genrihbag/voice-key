param([string]$Out = "VoiceKey.exe")
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$compiler = Get-ChildItem "${env:ProgramFiles(x86)}\Microsoft Visual Studio\*\*\MSBuild\Current\Bin\Roslyn\csc.exe" |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (!$compiler) { throw 'Install Visual Studio Build Tools (Roslyn).' }
$wpf="$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\WPF"
& $compiler.FullName /nologo /target:winexe /platform:x64 /langversion:latest /optimize+ /utf8output /codepage:65001 /out:$Out /resource:settings.html,settings.html /resource:bubble.wav,bubble.wav /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.Net.Http.dll /r:System.Security.dll /r:$wpf\WindowsBase.dll /r:$wpf\UIAutomationClient.dll /r:$wpf\UIAutomationTypes.dll *.cs
if ($LASTEXITCODE) {throw 'Build failed'}
