param([Parameter(Mandatory)][string]$Folder,[int]$Seconds=1800)
$ErrorActionPreference='Stop'
$Folder=[IO.Path]::GetFullPath($Folder)
if(Test-Path $Folder){throw "Use a fresh output directory"}
$null=New-Item -ItemType Directory -Force $Folder
$fixture=Start-Process powershell.exe -WindowStyle Hidden -ArgumentList @('-NoProfile','-ExecutionPolicy','Bypass','-Sta','-File',('"{0}"' -f "$PSScriptRoot\SignalWindow.ps1"),'-Folder',('"{0}"' -f $Folder),'-Seconds',($Seconds+30)) -PassThru
try{
 $handle=Join-Path $Folder 'handle'
 for($i=0;$i -lt 200 -and !(Test-Path $handle);$i++){Start-Sleep -Milliseconds 100}
 $hwnd=Get-Content -Raw $handle
 $capture=Start-Process "$PSScriptRoot\..\native\out\FoxRec.Capture.exe" -WindowStyle Hidden -ArgumentList @(('"{0}"' -f $Folder),'window',$hwnd,0,0,0,0,30,1) -PassThru
 for($i=0;$i -lt 300 -and !$capture.HasExited -and !(Test-Path (Join-Path $Folder '.ready'));$i++){Start-Sleep -Milliseconds 100}
 $deadline=[datetime]::UtcNow.AddSeconds($Seconds)
 while(!$capture.HasExited -and [datetime]::UtcNow -lt $deadline){Start-Sleep -Milliseconds 300}
 [IO.File]::WriteAllText((Join-Path $Folder '.stop'),'')
 $capture.WaitForExit()
 Get-ChildItem $Folder | Select-Object Name,Length
 if($capture.ExitCode -ne 0){throw (Get-Content -Raw (Join-Path $Folder 'capture.log'))}
}finally{[IO.File]::WriteAllText((Join-Path $Folder 'end-signal'),'')}