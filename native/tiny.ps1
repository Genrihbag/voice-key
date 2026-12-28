$ErrorActionPreference='Stop'
$rev='39021c5372df3d311c9968583c60331e03ab097b'
$dir="$PSScriptRoot\out\tiny-$rev"
# Fetch only the source tree, not the multilingual weights in models/.
if(!(Test-Path "$dir\.git")){
    git init -q $dir
    if($LASTEXITCODE){throw 'Git required'}
}
if(!(Test-Path "$dir\files.txt")){
    git -C $dir fetch --depth=1 --filter=blob:none https://github.com/dkaraush/tinyasr.git $rev
    if($LASTEXITCODE){throw 'TinyASR source fetch failed'}
    $files=git -C $dir ls-tree -r $rev src LICENSE
    if($LASTEXITCODE){throw 'TinyASR source tree unavailable'}
    $files | Set-Content "$dir\files.txt"
}
foreach($line in Get-Content "$dir\files.txt"){
    $mode,$kind,$hash,$file=$line -split '\s+'
    $path="$dir\$file"
    if(!(Test-Path $path) -or (git hash-object --no-filters $path) -ne $hash){
        curl.exe -fsSL --retry 2 --create-dirs "https://raw.githubusercontent.com/dkaraush/tinyasr/$rev/$file" -o $path
        if($LASTEXITCODE -or (git hash-object --no-filters $path) -ne $hash){throw "Invalid TinyASR source: $file"}
    }
}
& .\tiny.cmd $dir
if($LASTEXITCODE){throw 'TinyEngine build failed (requires Rust stable x64 MSVC)'}
Copy-Item "$dir\LICENSE" out\LICENSE.tinyasr.txt
