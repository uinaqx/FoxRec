param([Parameter(Mandatory)][string]$Output)
$ErrorActionPreference='Stop'
Add-Type @"
using System;
using System.Runtime.InteropServices;
public class RegionGeometry {
 [StructLayout(LayoutKind.Sequential)]public struct Rect{public int L,T,R,B;}
 [StructLayout(LayoutKind.Sequential)]public struct Info{public int Size;public Rect Monitor,Work;public uint Flags;}
 [DllImport("user32")]public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr ctx);
 [DllImport("user32")]public static extern bool GetWindowRect(IntPtr hwnd,out Rect rect);
 [DllImport("user32")]public static extern IntPtr MonitorFromWindow(IntPtr hwnd,uint flags);
 [DllImport("user32")]public static extern bool GetMonitorInfo(IntPtr monitor,ref Info info);
}
"@
$Output=[IO.Path]::GetFullPath($Output)
if(Test-Path $Output){throw 'Use a new output directory'}
$null=New-Item -ItemType Directory $Output
$fixture=Start-Process powershell.exe -WindowStyle Hidden -PassThru -ArgumentList @('-NoProfile','-ExecutionPolicy','Bypass','-Sta','-File',('"{0}"' -f "$PSScriptRoot\SignalWindow.ps1"),'-Folder',('"{0}"' -f $Output),'-Seconds',30,'-RegionTest')
try{
 for($i=0;$i -lt 150 -and !(Test-Path "$Output\handle");$i++){Start-Sleep -Milliseconds 100}
 $hwnd=[intptr]([int](Get-Content "$Output\handle"))
 $previous=[RegionGeometry]::SetThreadDpiAwarenessContext([IntPtr](-4))
 $monitor=[RegionGeometry]::MonitorFromWindow($hwnd,2)
 $info=[RegionGeometry+Info]::new();$info.Size=[Runtime.InteropServices.Marshal]::SizeOf($info)
 $null=[RegionGeometry]::GetMonitorInfo($monitor,[ref]$info)
 $r=[RegionGeometry+Rect]::new()
 if(![RegionGeometry]::GetWindowRect($hwnd,[ref]$r) -or ($r.R-$r.L) -lt 400 -or ($r.B-$r.T) -lt 260){throw 'Fixture too small'}
 $x=[int](($r.L+$r.R-320)/2)-$info.Monitor.L
 $y=[int](($r.T+$r.B-180)/2)-$info.Monitor.T
 $null=[RegionGeometry]::SetThreadDpiAwarenessContext($previous)
 $capture=Start-Process "$PSScriptRoot\..\native\out\FoxRec.Capture.exe" -WindowStyle Hidden -PassThru -ArgumentList @(('"{0}"' -f $Output),'monitor',$monitor.ToInt64(),$x,$y,320,180,60,0)
 for($i=0;$i -lt 150 -and !(Test-Path "$Output\.ready") -and !$capture.HasExited;$i++){Start-Sleep -Milliseconds 100}
 Start-Sleep -Seconds 2
 [IO.File]::WriteAllText("$Output\.stop",'');$capture.WaitForExit()
 if($capture.ExitCode){throw (Get-Content "$Output\capture.log" -Raw)}
 $p=ffprobe -v error -select_streams v:0 -show_entries stream=width,height,avg_frame_rate,duration -of json "$Output\screen.mp4" | ConvertFrom-Json
 $s=$p.streams[0];if($s.width -ne 320 -or $s.height -ne 180 -or [double]$s.duration -lt 1){throw 'Wrong crop'}
 "PASS WGC monitor crop 320x180, rate $($s.avg_frame_rate), duration $($s.duration)" | Tee-Object -FilePath "$Output\result.txt"
}finally{[IO.File]::WriteAllText("$Output\end-signal",'');[IO.File]::WriteAllText("$Output\.stop",'')}