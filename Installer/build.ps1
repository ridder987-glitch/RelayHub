#Requires -Version 7.2
param([switch]$Fixture)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Set-Location -LiteralPath $PSScriptRoot
$dest=if($Fixture){'fixture'}else{'out'}
$apk='../Android/out/RelayHub.apk'
$exe='../dist/server/RelayHub.exe'
if (!$Fixture -and !(Test-Path -LiteralPath $exe -PathType Leaf)){ throw 'Publish dist/server/RelayHub.exe first.' }
New-Item -Type Directory -Force obj,$dest | Out-Null
$inputs=[ordered]@{}
if($Fixture){
    'Inert extraction test' | Set-Content obj/mock.txt
    $inputs['RelayHub.exe']='obj/mock.txt'
    $inputs['RelayHub.apk']='obj/mock.txt'
    $inputs['SDK/include/fixture.txt']='obj/mock.txt'
}else{
    $inputs['RelayHub.exe']=$exe
    $inputs['START-HERE.txt']='../START-HERE.txt'
    $root=(Resolve-Path ../SDK).Path
    foreach($file in Get-ChildItem -LiteralPath $root -Recurse -File){
        if($file.Attributes -band [IO.FileAttributes]::ReparsePoint){throw "Unexpected link in SDK"}
        $rel=[IO.Path]::GetRelativePath($root,$file.FullName).Replace('\','/')
        if($rel -match '(?i)(^|/)(.git|bin|obj|build)/|\.(key|pfx|p12|jks)$'){throw "Unexpected SDK file $rel"}
        $inputs["SDK/$rel"]=$file.FullName
    }
    if($inputs.Count -lt 3 -or !$inputs.Contains("SDK/START-HERE.md")){throw 'No SDK files.'}
    if(!(Test-Path -LiteralPath $apk -PathType Leaf)){throw "Missing APK"}; $inputs['RelayHub.apk']=$apk
}
$stream=[IO.File]::Create((Join-Path $PSScriptRoot 'obj/payload.zip'))
$zip=[IO.Compression.ZipArchive]::new($stream,[IO.Compression.ZipArchiveMode]::Create)
try{
    foreach($name in $inputs.Keys){
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,(Resolve-Path -LiteralPath $inputs[$name]).Path,$name,[IO.Compression.CompressionLevel]::Optimal)|Out-Null
    }
}finally{$zip.Dispose();$stream.Dispose()}
dotnet publish Installer.csproj -c Release -o $dest -p:NuGetAudit=false --nologo
if($LASTEXITCODE){throw 'Publish failed'}
$check=Join-Path $PSScriptRoot ('obj/check-'+[guid]::NewGuid().ToString('N'))
$program=(Resolve-Path "$dest/RelayHubSetup.exe").Path
$p=Start-Process -FilePath $program -ArgumentList "--verify-extract `"$check`"" -PassThru -Wait -WindowStyle Hidden
if($p.ExitCode){throw "Extraction test failed ($($p.ExitCode))"}
foreach($name in $inputs.Keys){
    if((Get-FileHash -LiteralPath $inputs[$name]).Hash -ne (Get-FileHash -LiteralPath (Join-Path $check $name)).Hash){throw "Extraction checksum mismatch: $name"}
}
if([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($check)) -eq (Join-Path $PSScriptRoot 'obj') -and (Split-Path $check -Leaf) -match '^check-[0-9a-f]{32}$'){Remove-Item -LiteralPath $check -Recurse -Force}
Write-Output "PASS $($inputs.Count) files extracted and SHA256 checked. No installation performed."
Get-FileHash -LiteralPath $program|Format-List
