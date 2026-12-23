param([Parameter(Mandatory)][string]$Output,[string]$Recorder="$PSScriptRoot\..\native\out\FoxRec.Capture.exe")
$ErrorActionPreference='Stop'
$Output=[IO.Path]::GetFullPath($Output)
if(Test-Path $Output){throw "Use a new output directory"}
$null=New-Item -ItemType Directory $Output
$results=@()
foreach($kind in 'closed','interrupted'){
 $folder=Join-Path $Output $kind
 $null=New-Item -ItemType Directory $folder
 $fixture=Start-Process pwsh.exe -WindowStyle Hidden -PassThru -ArgumentList @('-NoProfile','-ExecutionPolicy','RemoteSigned','-Sta','-File',('"{0}"' -f "$PSScriptRoot\SignalWindow.ps1"),'-Folder',('"{0}"' -f $folder),'-Seconds',50)
 $capture=$null
 try{
  for($i=0;$i -lt 120 -and !(Test-Path "$folder\handle");$i++){Start-Sleep -Milliseconds 100}
  $hwnd=Get-Content -Raw "$folder\handle"
  $capture=Start-Process $Recorder -WindowStyle Hidden -PassThru -ArgumentList @(('"{0}"' -f $folder),'window',$hwnd,0,0,0,0,30,0)
  for($i=0;$i -lt 200 -and !(Test-Path "$folder\.ready") -and !$capture.HasExited;$i++){Start-Sleep -Milliseconds 100}
  if(!(Test-Path "$folder\.ready")){throw 'No captured frames'}
  Start-Sleep -Seconds 9
  if($kind -eq 'closed'){[IO.File]::WriteAllText("$folder\end-signal",'')}else{$capture.Kill()}
  if(!$capture.WaitForExit(10000)){throw "Capture did not exit after $kind"}
  $probe=ffprobe -v error -select_streams v:0 -show_entries stream=duration -of csv=p=0 "$folder\screen.mp4"
  if($LASTEXITCODE -ne 0 -or [double]$probe -lt 1){throw "No recoverable video for $kind"}
  $null=ffmpeg -nostdin -v error -i "$folder\screen.mp4" -frames:v 1 -f null -
  if($LASTEXITCODE -ne 0){throw 'Decode failed'}
  $results+="$kind $probe seconds decodable"
 }finally{[IO.File]::WriteAllText("$folder\end-signal",'');[IO.File]::WriteAllText("$folder\.stop",'')}
}
$results | Set-Content -Encoding utf8 "$Output\results.txt"
$results