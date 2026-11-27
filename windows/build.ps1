param([string]$Dotnet='dotnet',[string]$FFmpegBin,[switch]$Zip)
$ErrorActionPreference='Stop'
if(!$FFmpegBin){$FFmpegBin=Split-Path (Get-Command ffmpeg.exe -ErrorAction Stop).Source}
$win=$PSScriptRoot
$vendor=Join-Path $win 'vendor'
$out=Join-Path $win 'dist\FoxRec-win-x64'
$null=New-Item -ItemType Directory -Force $vendor
foreach($name in 'ffmpeg.exe','ffprobe.exe'){
 Copy-Item -LiteralPath (Join-Path $FFmpegBin $name) -Destination $vendor -Force
}
$ffRoot=Split-Path $FFmpegBin
Copy-Item -LiteralPath (Join-Path $ffRoot 'LICENSE') -Destination "$vendor\FFmpeg-LICENSE.txt" -Force
Copy-Item -LiteralPath (Join-Path $ffRoot 'README.txt') -Destination "$vendor\FFmpeg-build.txt" -Force
& "$win\native\build.cmd"
if($LASTEXITCODE){throw 'Native capture build failed'}
& $Dotnet publish "$win\app\FoxRec.csproj" -r win-x64 -c Release --self-contained true -o $out -p:NuGetAudit=false
if($LASTEXITCODE){throw 'Windows publish failed'}
$handoffName = "$([char]0x4EA4)$([char]0x63A5).md"
$qaName = "$([char]0x9A8C)$([char]0x6536)$([char]0x8BB0)$([char]0x5F55).md"
Copy-Item -LiteralPath "$win\..\LICENSE","$win\README.md",(Join-Path $win $handoffName) -Destination $out -Force
$assets=Get-Content -Raw -Encoding UTF8 "$win\app\obj\project.assets.json" | ConvertFrom-Json
$packages=@($assets.packageFolders.PSObject.Properties.Name)[0]
foreach($key in $assets.libraries.PSObject.Properties.Name){
 if($key -notmatch '^(SkiaSharp(?:\.NativeAssets\.Win32)?|Microsoft\.WindowsDesktop\.App\.Runtime\.win-x64|Microsoft\.NETCore\.App\.Runtime\.win-x64)/'){continue}
 $packagePath=Join-Path $packages $key.ToLowerInvariant()
 foreach($file in Get-ChildItem -File -Path $packagePath | Where-Object Name -match 'LICENSE|THIRD.PARTY'){
  Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $out (($key -replace '/','-')+'-'+$file.Name)) -Force
 }
}
foreach($runtime in "Microsoft.NETCore.App","Microsoft.WindowsDesktop.App"){
 $settings=Get-Content -Raw -Encoding UTF8 "$out\FoxRec.runtimeconfig.json" | ConvertFrom-Json
 $version=($settings.runtimeOptions.includedFrameworks | Where-Object name -eq $runtime).version
 if(!$version){continue}
 $runtimePackage=Join-Path $packages (($runtime+".Runtime.win-x64").ToLowerInvariant()+"\"+$version)
 foreach($notice in (Get-ChildItem -File $runtimePackage | Where-Object Name -match "LICENSE|THIRD.PARTY|THIRDPARTY")){Copy-Item -Force -LiteralPath $notice.FullName -Destination (Join-Path $out ($runtime+"-"+$notice.Name))}
}
if(Test-Path -LiteralPath (Join-Path $win $qaName)){Copy-Item -LiteralPath (Join-Path $win $qaName) -Destination (Join-Path $win "dist\$qaName") -Force}
if($Zip){
 $demoPath=Join-Path $win "dist\Demo"
 $null=New-Item -ItemType Directory -Force $demoPath
 Get-ChildItem -File -LiteralPath (Join-Path $win "example") | ForEach-Object {Copy-Item -LiteralPath $_.FullName -Destination $demoPath -Force}
 $zipFile=Join-Path $win 'dist\FoxRec-Windows-x64.zip'
 $items=@('FoxRec-win-x64')
 foreach($extra in 'Demo',$qaName){if(Test-Path -LiteralPath (Join-Path "$win\dist" $extra)){$items+=$extra}}
 Add-Type -AssemblyName System.IO.Compression
 Add-Type -AssemblyName System.IO.Compression.FileSystem
 $temp=$zipFile+'.partial'
 $dest=[IO.File]::Create($temp)
 try{
  $archive=[IO.Compression.ZipArchive]::new($dest,[IO.Compression.ZipArchiveMode]::Create,$true,[Text.Encoding]::UTF8)
  try{
   foreach($item in $items){
    $path=Join-Path "$win\dist" $item
    $files=if(Test-Path -LiteralPath $path -PathType Container){Get-ChildItem -LiteralPath $path -File -Recurse}else{Get-Item -LiteralPath $path}
    foreach($file in $files){
     $relative=$file.FullName.Substring(("$win\dist\").Length).Replace('\','/')
     $null=[IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,$file.FullName,$relative,[IO.Compression.CompressionLevel]::Optimal)
    }
   }
  }finally{$archive.Dispose()}
 }finally{$dest.Dispose()}
 Move-Item -Force -LiteralPath $temp -Destination $zipFile
 Get-Item -LiteralPath $zipFile
}else{Get-Item -LiteralPath "$out\FoxRec.exe"}