param([Parameter(Mandatory)][string]$Exe,[Parameter(Mandatory)][string]$Output)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type @"
using System;
using System.Runtime.InteropServices;
public class CaptureAffinity { [DllImport("user32")]public static extern bool GetWindowDisplayAffinity(IntPtr h,out uint a); }
"@
$Output=[IO.Path]::GetFullPath($Output)
if(Test-Path $Output){throw 'Use a new output directory'}
$null=New-Item -ItemType Directory $Output
function Controls($root,$type){
 $c=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,$type)
 return $root.FindAll([Windows.Automation.TreeScope]::Descendants,$c)
}
function One($root,[string]$name) {
 $cond=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,$name)
 return $root.FindFirst([Windows.Automation.TreeScope]::Descendants,$cond)
}
function Click($btn){
 if(!$btn){throw 'Missing button'}
 $btn.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
}
function Window([string]$name){
 for($i=0;$i -lt 80;$i++){
  $cond=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty,$script:app.Id)
  foreach($w in [Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children,$cond)){
   if($w.Current.Name -like $name){return $w}
   $sub=One $w $name;if($sub -and $sub.Current.ControlType -eq [Windows.Automation.ControlType]::Window){return $sub}
  };Start-Sleep -Milliseconds 150
 }
 throw "Window missing $name"
}
$modePath=Join-Path $env:LOCALAPPDATA 'FoxRec/recorder.mode'
$previousMode=if(Test-Path -LiteralPath $modePath){[IO.File]::ReadAllBytes($modePath)}
$fixture=Start-Process powershell.exe -WindowStyle Hidden -PassThru -ArgumentList @('-NoProfile','-ExecutionPolicy','Bypass','-Sta','-File',('"{0}"' -f "$PSScriptRoot\SignalWindow.ps1"),'-Folder',('"{0}"' -f $Output),'-Seconds',100)
try{
 $script:app=Start-Process (Resolve-Path $Exe).Path -WindowStyle Hidden -PassThru
 $main=Window 'FoxRec'
 $idCondition=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,'recorder.source')
 for($i=0;$i -lt 50;$i++){if($main.FindFirst([Windows.Automation.TreeScope]::Descendants,$idCondition)){break};Start-Sleep -Milliseconds 140;$main=Window 'FoxRec'}
 for($i=0;$i -lt 4;$i++){
  $wheel=$main.FindFirst([Windows.Automation.TreeScope]::Descendants,$idCondition)
  if($wheel.Current.Name -eq '窗口'){break}
  Click $wheel;Start-Sleep -Milliseconds 150
 }
 if($wheel.Current.Name -ne '窗口'){throw 'Source wheel did not select window mode'}
 Click (One $main '系统声音')
 $pidCondition=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty,$script:app.Id)
 $toggle=$null
 for($i=0;$i -lt 25 -and !$toggle;$i++){
  foreach($w in [Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children,$pidCondition)){
   $toggle=One $w '录制时启用'; if($toggle){break}
  }
  if(!$toggle){Start-Sleep -Milliseconds 120}
 }
 if(!$toggle){throw 'Missing system sound popover'}
 $toggleState=$toggle.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
 if($toggleState.Current.ToggleState -ne [Windows.Automation.ToggleState]::On){throw 'Unexpected system sound default'}
 $toggleState.Toggle()
 Click (One $main '开始录制')
 $dialog=Window '录制来源'
 $test=@(Controls $dialog ([Windows.Automation.ControlType]::ListItem)) | Where-Object {$_.Current.Name -like '*DogSC Signal Studio*'} | Select-Object -First 1
 if(!$test){throw 'Fixture source unavailable'}
 $test.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
 Click (One $dialog '开始录制')
 Start-Sleep -Seconds 4
 $bar=Window 'FoxRec'
 Click (One $bar '标记');Click (One $bar '提词器')
 $notes=Window '悬浮提词器'
 foreach($w in $bar,$notes){
  [uint32]$affinity=0
  if(![CaptureAffinity]::GetWindowDisplayAffinity([intptr]$w.Current.NativeWindowHandle,[ref]$affinity) -or $affinity -ne 17){throw 'Overlay exclusion missing'}
 }
 Start-Sleep -Seconds 3
 Click (One $bar '结束录制')
 $editor=Window '* · FoxRec'
 $filename=$editor.Current.Name.Replace(' · FoxRec','')
 $doc=Join-Path ([Environment]::GetFolderPath('MyVideos')) ("FoxRec\"+$filename+"\project.foxrec")
 $seek=$editor.FindFirst([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,'editor.playhead'))
 $range=$seek.GetCurrentPattern([Windows.Automation.RangeValuePattern]::Pattern);$range.SetValue(1)
 Click (One $editor '分割');Click (One $editor '保存')
 if((Get-Content -Raw $doc | ConvertFrom-Json).Clips.Count -ne 2){throw 'Split not persisted'}
 Click (One $editor '运镜')
 Click (One $editor '+ 运镜效果片段')
 for($i=0;$i -lt 35;$i++){
  $after=Get-Content -Raw $doc | ConvertFrom-Json
  if($after.Effects.Count -eq 1){break}
  Start-Sleep -Milliseconds 100
 }
 if(!$after.Effects -or $after.Effects.Count -ne 1){throw 'Effect not saved'}
 Click (One $editor '播放')
 Start-Sleep -Seconds 2
 $played=$range.Current.Value
 if($played -le 1.2){throw "Preview playhead $played"}
 Click (One $editor '暂停')
 "PASS normal UI capture, marker, excluded overlays, stop, split, save, preview ($played s). Project $doc" | Tee-Object -FilePath "$Output\result.txt"
}finally{
 if($null -ne $previousMode){[IO.File]::WriteAllBytes($modePath,[byte[]]$previousMode)}
 elseif(Test-Path -LiteralPath $modePath){Remove-Item -LiteralPath $modePath}
 [IO.File]::WriteAllText("$Output\end-signal",'')
 if($script:app -and !$script:app.HasExited){$null=$script:app.CloseMainWindow()}
}