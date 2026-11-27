param([Parameter(Mandatory)][string]$Exe,[Parameter(Mandatory)][string]$Project,[string]$Output)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$exePath=(Resolve-Path $Exe).Path
$p=Start-Process $exePath -ArgumentList ('"{0}"' -f (Resolve-Path $Project).Path) -WindowStyle Hidden -PassThru
function Find-Control($root,[string]$text) {
 $cond=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,$text)
 return $root.FindFirst([Windows.Automation.TreeScope]::Descendants,$cond)
}
try{
 for($i=0;$i -lt 80;$i++){$p.Refresh();if($p.HasExited){throw "Editor exited $($p.ExitCode)"};if($p.MainWindowHandle -ne 0){break};Start-Sleep -Milliseconds 150}
 $root=[Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
 for($i=0;$i -lt 40 -and !(Find-Control $root '画面') -and !(Find-Control $root 'Canvas');$i++){Start-Sleep -Milliseconds 150}
 $root.Current.Name
 $observed=@()
 foreach($pair in @('导出|Export','分割|Split','撤销|Undo','光标|Cursor','运镜|Motion','开场|Opening','摄像头|Camera','声音|Audio','背景|Background','布局|Layout','样机|Mockup')){
  $control=$null
  foreach($label in $pair.Split('|')){$control=Find-Control $root $label;if($control){break}}
  if(!$control){throw "Missing $pair"}
  $observed+=$control.Current.Name
 }
 $result="PASS visible editor commands: "+($observed -join ', ')
 $result
 if($Output){[IO.File]::WriteAllText($Output,$result)}
}finally{if(!$p.HasExited){$null=$p.CloseMainWindow();$null=$p.WaitForExit(5000)}}