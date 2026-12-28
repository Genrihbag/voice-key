param([switch]$Speech, [switch]$Package, [switch]$Media)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$assets=$env:VOICEKEY_CI_ROOT
if(!$assets){throw 'Set VOICEKEY_CI_ROOT to the local CI assets directory'}
$env:ORT_ROOT=Join-Path $assets 'onnxruntime-win-x64-1.23.2'
$env:NSIS_ROOT=Join-Path $assets 'nsis-3.11'
$sandbox=Join-Path $assets 'sandbox'
Set-Location "$root/native"

function Check($exe, [string[]]$params) {
    & $exe --check @params | Out-Host
    if($LASTEXITCODE){throw "Check failed: $exe ($LASTEXITCODE)"}
}

if($Speech -or $Media){
    $audio=Join-Path $PWD 'benchmark.wav'
    if((Get-FileHash $audio).Hash -ne '7C72D5D3DF50F079052F3C9635D993FC3231150664512AC505384CD868E18FF4'){
        throw 'Unexpected synthetic fixture'
    }
    if($Media){
        $zip=Join-Path $assets 'ffmpeg-9.1-essentials_build.zip'
        Check .\out\VoiceKey.exe @($sandbox,'media',$zip)
        $ffmpeg=Join-Path $sandbox 'ffmpeg-9.1/ffmpeg.exe'
        $base="$PWD\out\synthetic clip"
        & $ffmpeg -nostdin -loglevel error -y -i $audio -f lavfi -i color=size=160x90:rate=5:duration=10 -map 0:a -c:a libopus "$base.ogg" -map 0:a "$base.mp3" -map 1:v -map 0:a -shortest "$base.mp4"
        if($LASTEXITCODE){throw 'Media generation failed'}
        Check .\out\VoiceKey.exe @($sandbox,'media',$zip,"$base.ogg","$base.mp3","$base.mp4")
        Check .\out\VoiceKey.exe @($sandbox,'file-models',$audio)
        return
    }
    Check .\out\VoiceKey.exe @($sandbox,'cpu',$audio,'synthetic','final','model.int8.onnx')
    Check .\out\VoiceKey.exe @($sandbox,'cpu',$audio,'synthetic','final','large-v3-turbo')
    Check .\out\VoiceKey.exe @($sandbox,'cuda',$audio,'synthetic','live','large-v3-turbo','idle')
    Check .\out\VoiceKey.exe @($sandbox,'cuda',$audio,'synthetic','final','parakeet-tdt-0.6b-v3-q8_0')
    Check .\out\VoiceKey.exe @($sandbox,'benchmark','large-v3-turbo','cuda')
    return
}

& .\build.ps1 -Package:$Package
Set-Location "$root/native"
if(!$Package){
    & "$root/build.ps1" -Out "$root/native/out/compat.exe"
    Set-Location "$root/native"
    Check .\out\compat.exe
    Check .\out\VoiceKey.exe
    foreach($test in 'ui','words','resources','validation'){
        Check .\out\VoiceKey.exe @($sandbox,$test)
    }
    return
}

$setup=Get-Item out/VoiceKey-Setup.exe
$version=[Reflection.AssemblyName]::GetAssemblyName("$PWD\out\VoiceKey.exe").Version.ToString(3)
if($setup.VersionInfo.FileVersion -ne $version){throw 'Installer version mismatch'}
$dest=Join-Path $PWD ('out\extract-'+[guid]::NewGuid().ToString('N'))
$install=Start-Process $setup.FullName -ArgumentList "/S /EXTRACT /D=$dest" -Wait -PassThru
if($install.ExitCode){throw 'Extraction failed'}
foreach($name in 'VoiceKey.exe','VoiceEngine.exe','GigaEngine.exe','TinyEngine.exe','LICENSE.tinyasr.txt'){
    if((Get-FileHash "$dest\$name").Hash -ne (Get-FileHash "out\$name").Hash){throw "Payload mismatch: $name"}
}
if(Get-ChildItem $dest -Recurse -Include *.dll,*.bin,*.onnx,Uninstall.exe){throw 'Unexpected payload'}
Check "$dest\VoiceKey.exe" @($sandbox,'ui')
$since=Get-Date
Start-MpScan -ScanType CustomScan -ScanPath "$PWD\out"
if(Get-MpThreatDetection | Where-Object {$_.InitialDetectionTime -ge $since}){throw 'Defender reported a detection'}
if(!(Test-Path $setup.FullName)){throw 'Installer missing after scan'}
$notes=Get-Content "$root/releases/$version.md" -Raw -Encoding UTF8
$sha=(Get-FileHash $setup.FullName).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$PWD\out\notes.md",$notes+"`n`nSHA-256: $sha")
Write-Host "Verified VoiceKey $version ($sha)"
