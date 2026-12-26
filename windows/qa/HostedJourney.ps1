# Exercise the normal executable, using UI Automation from a separate process.
# Only a synthetic window is selected. Never use the desktop or any audio input.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Exe,[Parameter(Mandatory)][string]$Output,[switch]$ChartDesktop)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
    (Test-Path -LiteralPath $Output)) { throw 'Use a clean hosted test profile and a new scratch directory.' }
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
Add-Type @"
using System;
using System.Runtime.InteropServices;
public class AffinityQA {
    delegate bool WindowCallback(IntPtr hwnd, IntPtr arg);
    [DllImport("user32.dll")] static extern bool EnumWindows(WindowCallback visitor, IntPtr arg);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, System.Text.StringBuilder label, int length);
    // A full UIA desktop tree walk can hang on an unrelated provider while
    // the recorder bar is being replaced. Query only this process's HWNDs.
    public static System.Collections.Generic.Dictionary<IntPtr,string> Titles(uint app) {
        var windows = new System.Collections.Generic.Dictionary<IntPtr,string>();
        EnumWindows(delegate(IntPtr hwnd, IntPtr unused) {
            uint owner;
            GetWindowThreadProcessId(hwnd, out owner);
            if (owner == app && IsWindowVisible(hwnd)) {
                var title = new System.Text.StringBuilder(512);
                if (GetWindowText(hwnd, title, title.Capacity) > 0) windows[hwnd] = title.ToString();
            }
            return true;
        }, IntPtr.Zero);
        return windows;
    }
    public static void HoldRead(string path) {
        var reader = System.IO.File.OpenRead(path);
        System.Threading.ThreadPool.QueueUserWorkItem(delegate(object unused) {
            System.Threading.Thread.Sleep(100);
            reader.Dispose();
        });
    }
    [DllImport("user32.dll")] public static extern bool GetWindowDisplayAffinity(IntPtr window, out uint flags);
    [StructLayout(LayoutKind.Sequential)]
    struct Point { public int X, Y; }
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Point p);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, uint x, uint y, int data, UIntPtr extra);
    [DllImport("user32.dll")] static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
    static bool Aim(IntPtr window, int x, int y) {
        Point current;
        if (!SetCursorPos(x,y)) return false;
        System.Threading.Thread.Sleep(35);
        return GetCursorPos(out current) && current.X == x && current.Y == y &&
            GetAncestor(WindowFromPoint(current), 2) == window;
    }
    public static string Gesture(uint process, IntPtr window, int x, int y, int dx, int wheel, bool middle) {
        return Drive(process, window, x, y, dx, wheel, middle, false);
    }
    public static string Stretch(uint process, IntPtr window, int x, int y, int dx) {
        return Drive(process, window, x, y, dx, 0, false, true);
    }
    public static string SideScroll(uint process, IntPtr window, int x, int y, int wheel) {
        return Drive(process, window, x, y, 0, wheel, false, false, true);
    }
    static string Drive(uint process, IntPtr window, int x, int y, int dx, int wheel, bool middle, bool control, bool horizontal = false) {
        uint id;
        GetWindowThreadProcessId(window, out id);
        if (id != process || !IsWindowVisible(window)) throw new Exception("Not the chart editor");
        SetForegroundWindow(window);
        System.Threading.Thread.Sleep(100);
        if (!Aim(window, x, y)) throw new Exception("Mouse did not reach the synthetic chart editor");
        if (wheel != 0) mouse_event(horizontal ? 0x1000u : 0x800u, 0, 0, wheel, UIntPtr.Zero);
        else {
            try {
                if (control) { keybd_event(0x11, 0x1d, 0, UIntPtr.Zero); System.Threading.Thread.Sleep(60); }
                mouse_event(middle ? 32u : 2u, 0, 0, 0, UIntPtr.Zero);
                for (int i = 1; i <= 6; i++) {
                    System.Threading.Thread.Sleep(60);
                    if (!Aim(window, x + dx * i / 6, y)) throw new Exception("Gesture left the chart editor");
                }
                System.Threading.Thread.Sleep(80);
            } finally {
                mouse_event(middle ? 64u : 4u, 0, 0, 0, UIntPtr.Zero);
                if (control) keybd_event(0x11, 0x1d, 2, UIntPtr.Zero);
            }
        }
        return "desktop mouse";
    }
}
"@
$bin = Split-Path -Parent (Resolve-Path -LiteralPath $Exe).ProviderPath
$Output = (New-Item -ItemType Directory -Path $Output).FullName
$profileDir = Join-Path $env:LOCALAPPDATA 'FoxRec'
$null = New-Item -ItemType Directory -Force -Path $profileDir
$prior = @{}
foreach ($file in 'settings.json','language','recorder.mode','recent.json') {
    $path = Join-Path $profileDir $file
    if (Test-Path -LiteralPath $path) { $prior[$file] = [IO.File]::ReadAllBytes($path) }
}
function Wait-For([string]$Label, [scriptblock]$Find) {
    $problem = ''
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while ($watch.Elapsed.TotalSeconds -lt 27) {
        if ($app -and $app.HasExited) { throw "Application exited ($($app.ExitCode)) waiting for $Label" }
        try {
            $found = & $Find
            if ($null -ne $found -and $found -ne $false -and $watch.Elapsed.TotalSeconds -lt 27) { return $found }
        }
        catch [System.Windows.Automation.ElementNotAvailableException] { $problem = $_.Exception.Message }
        catch {
            $cause = $_.Exception.GetBaseException()
            if ($cause.HResult -ne 0x80131505) { throw }
            $problem = $cause.Message
            Write-Host "UIA provider timeout reading $Label at $($watch.ElapsedMilliseconds) ms"
        }
        Start-Sleep -Milliseconds 150
    }
    throw "Timeout after $($watch.ElapsedMilliseconds) ms waiting for $Label $problem"
}
function Find-Window([string]$Title) {
    Wait-For $Title {
        foreach ($item in [AffinityQA]::Titles($app.Id).GetEnumerator()) {
            if ($item.Value -notlike $Title) { continue }
            $w = [Windows.Automation.AutomationElement]::FromHandle($item.Key)
            if ($w -and $w.Current.ProcessId -eq $app.Id -and $w.Current.Name -like $Title) { return $w }
        }
    }
}
function Find-Control($Root,[string]$Key,[switch]$ByName) {
    $property = if ($ByName) { [Windows.Automation.AutomationElement]::NameProperty } else { [Windows.Automation.AutomationElement]::AutomationIdProperty }
    $condition = [Windows.Automation.PropertyCondition]::new($property,$Key)
    Wait-For $Key {
        $item = $Root.FindFirst([Windows.Automation.TreeScope]::Descendants,$condition)
        if ($item -and $item.Current.IsEnabled) { return $item }
    }
}
function Press-Control($Root,[string]$Key,[switch]$ByName) {
    $button = Find-Control $Root $Key -ByName:$ByName
    $button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Write-Host "Invoked $Key"
}
try {
    if ($ChartDesktop) {
        # Use only a fresh copy of this job's just-recorded synthetic window.
        # WGC capture itself and the normal launch continue on the shell desktop.
        $take = Join-Path (Split-Path -Parent $Output) 'pointer-input'
        $doc = Join-Path $take 'project.foxrec'
        if (!(Test-Path -LiteralPath $doc -PathType Leaf)) { throw 'Missing chart recording for pointer test' }
        $app = Start-Process $Exe -PassThru -ArgumentList ('"{0}"' -f $doc)
        $editor = Find-Window '* · FoxRec'
    } else {
        $projects = Join-Path $Output '录屏 project'
        $settings = @{ ProjectsFolder=$projects; DefaultSystemAudio=$false; DefaultCamera=$false; DefaultMicrophone=$false; PreviewHeight=360; EditorTourSeen=$true; TimelineSnap=$false }
        [IO.File]::WriteAllText("$profileDir/settings.json", ($settings | ConvertTo-Json))
        [IO.File]::WriteAllText("$profileDir/language",'zh')
        [IO.File]::WriteAllText("$profileDir/recorder.mode",'display')
        $signalHost = (Get-Command pwsh.exe).Source
        $fixture = Start-Process $signalHost -WindowStyle Hidden -PassThru -RedirectStandardError "$Output/signal-error.txt" -RedirectStandardOutput "$Output/signal-output.txt" -ArgumentList @('-NoProfile','-NonInteractive','-Sta','-ExecutionPolicy','RemoteSigned','-File',('"{0}"' -f "$PSScriptRoot\SignalWindow.ps1"),'-Folder',('"{0}"' -f $Output),'-Seconds',180)
        $null = Wait-For 'synthetic window' {
            if ($fixture.HasExited) { throw "Chart process exited with $($fixture.ExitCode)" }
            Test-Path -LiteralPath "$Output/handle"
        }
        $app = Start-Process $Exe -PassThru
        $island = Find-Window 'FoxRec'
        $startHandle = [IntPtr]$island.Current.NativeWindowHandle
        foreach ($section in 'recording','editor') {
            Press-Control $island 'recorder.settings'
            $preferences = Find-Window '设置 · FoxRec'
            $handle = [IntPtr]$preferences.Current.NativeWindowHandle
            if ([AffinityQA]::GetWindow($handle,4) -ne $startHandle -or $preferences.Current.IsOffscreen) {
                throw 'Settings must be visible and owned by the original recorder'
            }
            Press-Control $preferences "settings.section.$section"
            $null = Find-Control $preferences $(if ($section -eq 'editor') { 'settings.workspace.reset' } else { '60 FPS' })
            $preferences.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
            $null = Wait-For 'return to recorder' { ![AffinityQA]::Titles($app.Id).ContainsKey($handle) -and $island.Current.IsEnabled }
            if ($island.Current.IsOffscreen -or $app.HasExited) { throw 'Recorder disappeared when closing Settings' }
        }
        Write-Host 'PASS launch to settings twice, visible ownership, recording and editing pages and same recorder after close'
        for ($i=0; $i -lt 5; $i++) {
            $source = Find-Control $island 'recorder.source'
            if ($source.Current.Name -eq '窗口') { break }
            Press-Control $island 'recorder.source'
            Start-Sleep -Milliseconds 200
        }
        if ($source.Current.Name -ne '窗口') { throw 'Window mode required' }
        Press-Control $island 'recorder.start'
        $picker = Find-Window '录制来源'
        $list = Find-Control $picker 'recorder.targets'
        $items = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::ListItem)
        $fixtureItem = Wait-For 'test chart' {
            $list.FindAll([Windows.Automation.TreeScope]::Descendants,$items) | Where-Object { $_.Current.Name -like '*DogSC Signal Studio*' } | Select-Object -First 1
        }
        $pattern = $fixtureItem.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)
        $pattern.Select()
        if (!$pattern.Current.IsSelected) { throw 'Test chart not selected' }
        Press-Control $picker 'recorder.confirm'
        $null = Wait-For 'recorder ready' { Get-ChildItem -Path "$projects/*/.ready" -Force -ErrorAction SilentlyContinue }
        $bar = Find-Window 'FoxRec'
        Start-Sleep -Seconds 2
        Press-Control $bar 'recorder.recording.marker'
        Press-Control $bar 'recorder.recording.notes'
        $notes = Find-Window '悬浮提词器'
        foreach ($window in $bar,$notes) {
            [uint32]$affinity=0
            if (![AffinityQA]::GetWindowDisplayAffinity([intptr]$window.Current.NativeWindowHandle,[ref]$affinity) -or $affinity -ne 17) { throw 'Missing capture exclusion' }
        }
        Press-Control $bar 'recorder.recording.pause-resume'
        Start-Sleep -Milliseconds 1000
        Press-Control $bar 'recorder.recording.pause-resume'
        Start-Sleep -Seconds 4
        $endTake = [Diagnostics.Stopwatch]::StartNew()
        Press-Control $bar 'recorder.stop'
        $completion = Find-Window '录制完成'
        $null = Find-Control $completion 'recording.completion.save'
        Write-Host "Stop to usable completion card $($endTake.ElapsedMilliseconds) ms"
        Press-Control $completion 'recording.completion.edit'
        $editor = Find-Window '* · FoxRec'
        $doc = (Wait-For 'new project' { Get-ChildItem -Path "$projects/*/project.foxrec" -File }).FullName
        $take = Split-Path -Parent $doc
        if ((Test-Path "$take/system.wav") -or (Test-Path "$take/mic.wav") -or (Test-Path "$take/camera.mp4")) { throw 'Unexpected device tracks' }
    }
    function Read-Project {
        # Observe the manifest as a single snapshot. The Windows PowerShell
        # file provider can otherwise block an atomic rename during polling.
        $share = [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete
        $stream = [IO.File]::Open($doc, [IO.FileMode]::Open, [IO.FileAccess]::Read, $share)
        try {
            $reader = [IO.StreamReader]::new($stream, [Text.Encoding]::UTF8)
            try { $json = $reader.ReadToEnd() } finally { $reader.Dispose() }
        } finally { $stream.Dispose() }
        $json | ConvertFrom-Json
    }
    if ((Read-Project).Markers.Count -ne 1) { throw 'Marker was lost' }
    $seek = Find-Control $editor 'editor.playhead'
    $range = $seek.GetCurrentPattern([Windows.Automation.RangeValuePattern]::Pattern)
    # Title changes and UIA InvokePattern calls can return before the WPF
    # dispatcher has finished initializing or rebuilding the timeline.
    $duration = (Read-Project).Clips[0].End
    if ($duration -lt 2) { throw "Short recording: $duration seconds" }
    $null = Wait-For 'timeline loaded' {
        $seek.Current.ItemStatus -eq '主轨 1 段' -and [Math]::Abs($range.Current.Maximum - $duration) -lt 0.001
    }
    $range.SetValue(1)
    $null = Wait-For 'playhead at split' { [Math]::Abs($range.Current.Value - 1) -lt 0.001 }
    if (!$ChartDesktop -and $env:RUNNER_ARCH -eq 'arm64') {
        # Some hosted Windows 11 images put onboarding above the shell.
        # Exercise the same editor with real pointer input on a clean desktop.
        $copy = (New-Item -ItemType Directory -Path "$Output/pointer-input").FullName
        foreach ($file in 'project.foxrec','screen.mp4','pointer.csv','capture-stats.json') {
            Copy-Item -LiteralPath "$take/$file" -Destination $copy
        }
        & "$env:RUNNER_TEMP/ChartDesktop.exe" $Exe "$Output/pointer" $PSCommandPath
        if ($LASTEXITCODE) { throw "Isolated pointer checks failed ($LASTEXITCODE)" }
        Get-Content -Encoding UTF8 -LiteralPath "$Output/pointer/test.txt"
    } else {
        $editorHandle = [IntPtr]$editor.Current.NativeWindowHandle
        function Surface([string]$Key) {
            $control = Find-Control $editor $Key
            Wait-For "$Key layout" {
                $r = $control.Current.BoundingRectangle
                if (!$r.IsEmpty -and $r.Width -gt 30 -and $r.Height -gt 15) { return $r }
            }
        }
        $canvas = Surface 'editor.preview'
        $x = [int]($canvas.Left + $canvas.Width * .62)
        $y = [int]($canvas.Top + $canvas.Height * .44)
        $inputMode = [AffinityQA]::Gesture($app.Id,$editorHandle,$x,$y,0,120,$false)
        Write-Host "Zooming from overview using $inputMode at $x $y"
        $null = Wait-For 'wheel zoom without selecting or splitting' {
            $p = Read-Project
            $lens = @($p.Effects | Where-Object { $_.DirectZoom -and $_.Start -le 1 -and $_.End -gt 1 })
            $p.Clips.Count -eq 1 -and $lens.Count -eq 1 -and $lens[0].Scene.Zoom -gt 1.1 -and
                !$lens[0].Scene.AutoZoom -and $lens[0].Scene.FocusX -gt .53 -and $lens[0].Scene.FocusX -lt .95
        }
        $startFocus = @((Read-Project).Effects | Where-Object DirectZoom)[0].Scene.FocusX
        Press-Control $editor 'inspector.back'
        $null = Find-Control $editor 'editor.workspace.tool.运镜'
        $dx = [int]([Math]::Min(36, $canvas.Width * .06))
        $null = [AffinityQA]::Gesture($app.Id,$editorHandle,$x,$y,$dx,0,$false)
        $null = Wait-For 'wheel zoom reframe by dragging' {
            $zoom = @((Read-Project).Effects | Where-Object DirectZoom)
            $zoom.Count -eq 1 -and $zoom[0].Scene.FocusX -lt ($startFocus - .025)
        }
        Press-Control $editor 'timeline.undo'
        $null = Wait-For 'undo reframe and keep zoom' {
            $zoom = @((Read-Project).Effects | Where-Object DirectZoom)
            $zoom.Count -eq 1 -and [Math]::Abs($zoom[0].Scene.FocusX - $startFocus) -lt .0001
        }
        Write-Host 'PASS actual picture drag from overview reframes a wheel zoom and undo restores only its focus'
        Press-Control $editor 'timeline.undo'
        $null = Wait-For 'undo direct zoom' { @((Read-Project).Effects | Where-Object DirectZoom).Count -eq 0 }
        Press-Control $editor 'inspector.back'
        Write-Host "PASS direct canvas wheel at 1 second, pointer focus, one clip, no split, saved zoom and undo with $inputMode"
        $origin = Surface 'timeline.clip.0'
        Write-Host "Initial fit, left $($origin.Left) width $($origin.Width)"
        foreach ($magnet in $false,$true) {
            if ($magnet) { Press-Control $editor 'timeline.snap' }
            $clip = Surface 'timeline.clip.0'
            $x = [int]($clip.Left + $clip.Width * .24)
            $y = [int]($clip.Top + $clip.Height / 2)
            $dx = [int]($clip.Width * .23)
            $distance = $duration * $dx / ($clip.Width + 2)
            $inputMode = [AffinityQA]::Gesture($app.Id,$editorHandle,$x,$y,$dx,0,$false)
            Write-Host "Dragging the only clip $dx px by $inputMode, expecting $distance seconds, snap $magnet"
            $null = Wait-For 'single clip moved with a gap' {
                $c = (Read-Project).Clips
                $c.Count -eq 2 -and $c[0].IsGap -and [Math]::Abs($c[0].End - $distance) -lt .06 -and
                    !$c[1].IsGap -and $c[1].Start -eq 0 -and [Math]::Abs($c[1].End - $duration) -lt .001
            }
            $after = Surface 'timeline.clip.1'
            if ([Math]::Abs($after.Left - $clip.Left - $dx) -gt 6) { throw "Card moved $($after.Left - $clip.Left) px instead of $dx" }
            Press-Control $editor 'timeline.undo'
            $null = Wait-For 'single clip restored' {
                (Read-Project).Clips.Count -eq 1 -and [Math]::Abs($range.Current.Maximum - $duration) -lt .001
            }
            Write-Host "PASS moving the only clip $dx px, exact source bounds, stable scale, snap $magnet and undo with $inputMode"
        }
        Press-Control $editor 'timeline.snap'
        $clip = Surface 'timeline.clip.0'
        $x = [int]($clip.Right - 5)
        $dx = [int]($clip.Width * -.24)
        $expectedSpeed = 1 / (1 + $dx / ($clip.Width + 2))
        $null = [AffinityQA]::Stretch($app.Id,$editorHandle,$x,$y,$dx)
        $null = Wait-For 'Ctrl-drag kept the source range and adjusted speed' {
            $c = (Read-Project).Clips
            $c.Count -eq 1 -and [Math]::Abs($c[0].Speed - $expectedSpeed) -lt .02 -and
                $c[0].Start -eq 0 -and [Math]::Abs($c[0].End - $duration) -lt .001
        }
        $stretched = Surface 'timeline.clip.0'
        if ([Math]::Abs($stretched.Width - $clip.Width - $dx) -gt 6) { throw 'Retimed clip jumped back to fit' }
        Press-Control $editor 'timeline.undo'
        $null = Wait-For 'stretch undo' { [Math]::Abs($range.Current.Maximum - $duration) -lt .001 }
        Write-Host "PASS Ctrl and right edge drag by $dx px, custom speed and stable scale, source range and undo"
        $clip = Surface 'timeline.clip.0'
        $x = [int]($clip.Right - 5)
        $dx = [int]($clip.Width * -.16)
        $expectedEnd = $duration * (1 + $dx / ($clip.Width + 2))
        $null = [AffinityQA]::Gesture($app.Id,$editorHandle,$x,$y,$dx,0,$false)
        $null = Wait-For 'plain right edge trim kept scale and speed' {
            $c = (Read-Project).Clips
            $c.Count -eq 1 -and $c[0].Speed -eq 1 -and $c[0].Start -eq 0 -and [Math]::Abs($c[0].End - $expectedEnd) -lt .04
        }
        $trimmed = Surface 'timeline.clip.0'
        if ([Math]::Abs($trimmed.Width - $clip.Width - $dx) -gt 6) { throw 'Trimmed clip jumped back to fit' }
        Press-Control $editor 'timeline.undo'
        $null = Wait-For 'undo trim' {
            [Math]::Abs($range.Current.Maximum - $duration) -lt .001 -and
                [Math]::Abs((Surface 'timeline.clip.0').Width - $clip.Width) -lt 3
        }
        Write-Host "PASS plain trim by $dx px changed only the source end, stable pixels and undo"
        $clip = Surface 'timeline.clip.0'
        Write-Host "After undo trim, left $($clip.Left) width $($clip.Width)"
        if ([Math]::Abs($clip.Left - $origin.Left) -gt 2) { throw 'Pulling the right edge inward scrolled the timeline' }
        $x = [int]($clip.Left + $clip.Width * .64)
        $null = [AffinityQA]::SideScroll($app.Id,$editorHandle,$x,$y,120)
        $null = Wait-For 'horizontal wheel pan' { (Surface 'timeline.clip.0').Left -lt ($clip.Left - 30) }
        $null = [AffinityQA]::SideScroll($app.Id,$editorHandle,$x,$y,-120)
        $null = Wait-For 'horizontal wheel reversed' { [Math]::Abs((Surface 'timeline.clip.0').Left - $clip.Left) -lt 3 }
        Write-Host 'PASS native horizontal wheel in both directions'
        $dx = [int]($clip.Width * -.21)
        $inputMode = [AffinityQA]::Gesture($app.Id,$editorHandle,$x,$y,$dx,0,$true)
        $null = Wait-For 'pan beyond end at fit' { (Surface 'timeline.clip.0').Left -lt ($clip.Left - 30) }
        $after = Surface 'timeline.clip.0'
        $tailX = [int](($clip.Right + $after.Right) * .5)
        $null = [AffinityQA]::Gesture($app.Id,$editorHandle,$tailX,$y,0,0,$false)
        $null = Find-Control $editor 'timeline.extend'
        if ((Read-Project).Clips.Count -ne 1 -or [Math]::Abs($range.Current.Maximum - $duration) -gt .001) {
            throw 'Browsing after the last frame changed the original take'
        }
        Press-Control $editor 'timeline.extend'
        $null = Wait-For 'explicit tail extension' {
            $c = (Read-Project).Clips
            $c.Count -eq 2 -and $c[1].IsGap -and $range.Current.Maximum -gt ($duration + .12)
        }
        Press-Control $editor 'timeline.undo'
        $null = Wait-For 'undo tail extension' { (Read-Project).Clips.Count -eq 1 -and [Math]::Abs($range.Current.Maximum - $duration) -lt .001 }
        Write-Host 'PASS click in open time, preserve duration, explicit extension and undo'
        Press-Control $editor 'timeline.fit'
        $null = Wait-For 'back to fit' {
            $fit = Surface 'timeline.clip.0'
            Write-Host "Fitted clip, left $($fit.Left) width $($fit.Width)"
            [Math]::Abs($fit.Left - $origin.Left) -lt 3 -and [Math]::Abs($fit.Width - $origin.Width) -lt 3
        }
        if ((Read-Project).Clips.Count -ne 1 -or [Math]::Abs($range.Current.Maximum - $duration) -gt .001) { throw 'Pan changed duration' }
        Write-Host "PASS pan beyond final clip without changing export duration and fit with $inputMode"
        $range.SetValue(1)
        $null = Wait-For 'playhead restored before split' { [Math]::Abs($range.Current.Value - 1) -lt 0.001 }
        Press-Control $editor '分割'
        $null = Wait-For 'make a clean cut for zoom movement' { $seek.Current.ItemStatus -eq '主轨 2 段' }
        $range.SetValue(1.6)
        $null = Wait-For 'playhead on second piece' { [Math]::Abs($range.Current.Value - 1.6) -lt .001 }
        $canvas = Surface 'editor.preview'
        $x = [int]($canvas.Left + $canvas.Width * .52)
        $y = [int]($canvas.Top + $canvas.Height * .47)
        $null = [AffinityQA]::Gesture($app.Id,$editorHandle,$x,$y,0,120,$false)
        $null = Wait-For 'zoom starts on second piece' {
            $edits = (Read-Project).Effects
            $edits.Count -eq 1 -and $edits[0].DirectZoom -and $edits[0].Start -gt 1.1
        }
        $lens = (Read-Project).Effects[0]
        $bar = Surface 'effect.zoom.1'
        $x = [int]($bar.Left + $bar.Width * .5)
        $y = [int]($bar.Top + $bar.Height * .5)
        $dx = [int](($bar.Width / ($lens.End - $lens.Start)) * (.65 - $lens.Start))
        $null = [AffinityQA]::Gesture($app.Id,$editorHandle,$x,$y,$dx,0,$false)
        $null = Wait-For 'zoom crosses cut and keeps duration' {
            $p = Read-Project
            $z = $p.Effects[0]
            $p.Clips.Count -eq 2 -and $p.Effects.Count -eq 1 -and $z.Id -eq $lens.Id -and
                [Math]::Abs($z.Start - .65) -lt .05 -and $z.End -gt 1.6 -and
                [Math]::Abs(($z.End - $z.Start) - ($lens.End - $lens.Start)) -lt .001
        }
        $joined = Surface 'effect.zoom.0'
        if ([Math]::Abs($joined.Width - $bar.Width) -gt 4) { throw 'Zoom handles fragmented at the cut' }
        Press-Control $editor 'timeline.undo'
        $null = Wait-For 'undo zoom drag' { [Math]::Abs((Read-Project).Effects[0].Start - $lens.Start) -lt .001 }
        Press-Control $editor 'timeline.undo'
        $null = Wait-For 'undo second zoom' { (Read-Project).Effects.Count -eq 0 }
        Press-Control $editor 'timeline.undo'
        $null = Wait-For 'undo practice cut' { (Read-Project).Clips.Count -eq 1 }
        Press-Control $editor 'inspector.back'
        $range.SetValue(1)
        $null = Wait-For 'playhead reset after crossing' { [Math]::Abs($range.Current.Value - 1) -lt .001 }
        Write-Host 'PASS cross-cut zoom drag, one visible bar with unchanged duration and focus, undo without touching video'
        if ($ChartDesktop) {
            $editor.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
            if (!$app.WaitForExit(15000) -or $app.ExitCode) { throw 'Isolated editor failed to close' }
            'PASS isolated real desktop mouse, canvas wheel, single clip placement, snap and pan' |
                Set-Content -Encoding UTF8 -LiteralPath "$Output/test.txt"
            return
        }
    }
    Write-Host "Editing at $($range.Current.Value) / $duration seconds"
    Press-Control $editor '分割'
    $null = Wait-For 'split displayed' { $seek.Current.ItemStatus -eq '主轨 2 段' }
    $saveControl = Find-Control $editor 'editor.save'
    [AffinityQA]::HoldRead($doc)
    $saveControl.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    $null = Wait-For 'save completed' { $saveControl.Current.ItemStatus -eq '已保存' }
    $null = Wait-For 'saved split' {
        $cuts = (Read-Project).Clips
        $cuts.Count -eq 2 -and [Math]::Abs($cuts[0].End - 1) -lt 0.001 -and
            [Math]::Abs($cuts[1].Start - 1) -lt 0.001 -and [Math]::Abs($cuts[1].End - $duration) -lt 0.001
    }
    Press-Control $editor 'editor.workspace.tool.运镜'
    Press-Control $editor 'effect.add.Motion'
    $null = Wait-For 'autosaved effect' { (Read-Project).Effects.Count -eq 1 }
    Press-Control $editor '播放' -ByName
    $null = Wait-For 'playing' { $range.Current.Value -gt 1.3 }
    Press-Control $editor '暂停' -ByName
    $null = Find-Control $editor '播放' -ByName
    # Verify OS visibility notifications on the actual top-level window.
    # The player must stop even with decoder frames waiting for the dispatcher.
    $range.SetValue(0)
    $null = Wait-For 'start before minimize' { [Math]::Abs($range.Current.Value) -lt 0.001 }
    Press-Control $editor '播放' -ByName
    $null = Wait-For 'second playback' { $range.Current.Value -gt 0.2 }
    $windowPattern = $editor.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern)
    $windowPattern.SetWindowVisualState([Windows.Automation.WindowVisualState]::Minimized)
    $null = Wait-For 'minimized editor' { $windowPattern.Current.WindowVisualState -eq [Windows.Automation.WindowVisualState]::Minimized }
    $rest = $range.Current.Value
    Start-Sleep -Milliseconds 450
    $windowPattern.SetWindowVisualState([Windows.Automation.WindowVisualState]::Normal)
    $null = Wait-For 'restored editor' { $windowPattern.Current.WindowVisualState -eq [Windows.Automation.WindowVisualState]::Normal }
    $null = Find-Control $editor '播放' -ByName
    if ([Math]::Abs($range.Current.Value - $rest) -gt 0.001 -or $rest -ge $duration) { throw 'Minimized editor advanced playback' }
    $restored = "PASS actual window minimize and restore at $rest seconds"
    Write-Host $restored
    # The recording island, tips, and project are separate top-level windows.
    # Close the actual editor used above, not an arbitrary process window.
    $windowPattern.Close()
    if (!$app.WaitForExit(15000)) {
        $app.Refresh()
        Write-Host "Editor responsive $($app.Responding), title $($app.MainWindowTitle)"
        if (Test-Path "$profileDir/crash.log") { Get-Content "$profileDir/crash.log" -Tail 20 }
        throw 'Editor did not close'
    }
    $dest = Join-Path $Output '首条视频.mp4'
    $export = Start-Process $Exe -Wait -PassThru -ArgumentList @('--export',('"{0}"' -f $doc),('"{0}"' -f $dest),720,30,'h264','standard')
    if ($export.ExitCode) { throw 'Reopening and exporting the user-edited project failed' }
    & "$bin/tools/ffmpeg.exe" -nostdin -v error -xerror -i $dest -map 0:v -f null -
    if ($LASTEXITCODE) { throw 'Decoding the exported movie failed' }
    $summary = 'PASS launch, window picker, chart recording, one marker, excluded controls, pause, completion card, split, save under reader contention, zoom, autosave, playback, close, reopen and export'
    $pointer = 'PASS real desktop mouse, wheel zoom without a split, drag to reframe from overview, clip placement with snap off and on, Ctrl stretch, trim, horizontal wheel, middle-button pan and fit, tail extension and undo, cross-cut zoom drag'
    $entry = 'PASS direct settings from the launch bar twice, same window after close'
    $entry, $pointer, $restored, $summary | Set-Content -Encoding UTF8 -LiteralPath "$Output/test.txt"
    Write-Host $summary
} catch {
    $failure = $_
    Get-ChildItem -Path "$Output/*/*/capture.log" -ErrorAction SilentlyContinue | ForEach-Object { Get-Content -LiteralPath $_.FullName -Tail 8 }
    try {
        if ($app -and !$app.HasExited) {
            $app.Refresh()
            Write-Host "FoxRec responsive $($app.Responding), visible titles $([AffinityQA]::Titles($app.Id).Values -join ' | ')"
        }
        if ($editor) {
            $saveButton = $editor.FindFirst([Windows.Automation.TreeScope]::Descendants, [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,'editor.save'))
            if ($saveButton) { Write-Host "Save state $($saveButton.Current.ItemStatus)" }
        }
        if ($range) { Write-Host "Timeline $($seek.Current.ItemStatus), cursor $($range.Current.Value) of $($range.Current.Maximum)" }
        if ($doc -and (Test-Path -LiteralPath $doc)) {
            $snapshot = Read-Project
            Write-Host "Saved clips $($snapshot.Clips.Count) effects $($snapshot.Effects.Count) markers $($snapshot.Markers.Count)"
            $snapshot.Clips | Select-Object Start,End,Speed | Format-Table
        }
    } catch { Write-Host 'Editor state unavailable' }
    throw $failure
} finally {
    if (Test-Path -LiteralPath "$Output/signal-error.txt") { Get-Content -LiteralPath "$Output/signal-error.txt" -Tail 30 }
    if (!$ChartDesktop) { [IO.File]::WriteAllText("$Output/end-signal",'') }
    if ($app -and !$app.HasExited) { $null = $app.CloseMainWindow() }
    foreach ($file in 'settings.json','language','recorder.mode','recent.json') {
        $path = Join-Path $profileDir $file
        if ($prior.ContainsKey($file)) { [IO.File]::WriteAllBytes($path,$prior[$file]) }
        elseif (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path }
    }
}
