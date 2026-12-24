param([Parameter(Mandatory)][string]$Folder,[int]$Seconds=1810,[switch]$RegionTest,[switch]$ConfirmClosure)
$ErrorActionPreference='Stop'
if ($ConfirmClosure) { Write-Output 'Starting WPF test fixture' }
Add-Type -AssemblyName PresentationFramework
Add-Type -AssemblyName System.Windows.Forms
if ($ConfirmClosure) {
 # This simple target does not need a GPU. Keep first presentation
 # independent of WPF hardware initialization on disposable VMs.
 Add-Type -AssemblyName PresentationCore
 [System.Windows.Media.RenderOptions]::ProcessRenderMode = [System.Windows.Interop.RenderMode]::SoftwareOnly
 Write-Output 'WPF loaded'
}
$null=New-Item -ItemType Directory -Force $Folder
[xml]$x='<Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" ShowActivated="False" ShowInTaskbar="False" Title="DogSC Signal Studio" Width="680" Height="410" ResizeMode="NoResize" WindowStartupLocation="CenterScreen" Background="#142238"><Grid Margin="26"><Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition/><RowDefinition Height="Auto"/></Grid.RowDefinitions><TextBlock Foreground="#75D6CF" FontSize="19" Text="DogSC    /    Capture studio"/><StackPanel Grid.Row="1" VerticalAlignment="Center"><TextBlock Name="clockLabel" Foreground="White" FontSize="54" FontFamily="Consolas"/><TextBlock Name="statusLabel" Foreground="#ABBBD3" FontSize="18" Text="Windows Graphics Capture  +  WASAPI"/></StackPanel><ProgressBar Grid.Row="2" Height="12" Maximum="5" Name="bar" Foreground="#4AC2B6"/></Grid></Window>'
$win=[Windows.Markup.XamlReader]::Load([Xml.XmlNodeReader]::new($x))
if($RegionTest){$win.Topmost=$true}
$label=$win.FindName('clockLabel'); $bar=$win.FindName('bar')
$timer=[Windows.Threading.DispatcherTimer]::new()
$timer.Interval=[TimeSpan]::FromMilliseconds(24)
$watch=[Diagnostics.Stopwatch]::StartNew()
$win.Add_ContentRendered({
 $handlePath = Join-Path $Folder 'handle'
 if (![IO.File]::Exists($handlePath)) {
  [IO.File]::WriteAllText("$handlePath.tmp", ([Windows.Interop.WindowInteropHelper]::new($win).Handle.ToInt64().ToString()))
  [IO.File]::Move("$handlePath.tmp", $handlePath)
 }
 $timer.Start()
})
$timer.Add_Tick({
 $sec=$watch.Elapsed.TotalSeconds
 $phase=$sec%5
 $win.Background=if($phase -lt 0.2){[Windows.Media.Brushes]::White}else{[Windows.Media.BrushConverter]::new().ConvertFromString('#142238')}
 $label.Text=$watch.Elapsed.ToString('mm\:ss\.ff')
 $bar.Value=$phase
 if($sec -gt $Seconds -or (Test-Path (Join-Path $Folder 'end-signal'))){$win.Close()}
})
if ($ConfirmClosure) {
 Write-Output 'Test window created'
 $win.Add_Closed({[IO.File]::WriteAllText((Join-Path $Folder 'window-closed'),[Diagnostics.Stopwatch]::GetTimestamp().ToString())})
}
$null=$win.ShowDialog()
$timer.Stop()
