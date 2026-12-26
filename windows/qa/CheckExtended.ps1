# Run only on a disposable interactive test desktop containing the test chart.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('wgc','gdi')][string]$Mode,
    [switch]$WithEncoder,
    [switch]$Rapid,
    [switch]$SourceTiming
)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'This script is for disposable GitHub-hosted desktops.'
}
$dir = "$env:RUNNER_TEMP/soak"
$app = "$env:CAPTURE_BIN/FoxRec.Capture.exe"
$seconds = if ($Rapid) { 180 } elseif ($WithEncoder) { 600 } else { 3600 }
$options = @()
if ($Mode -eq 'gdi' -and $env:FOXREC_QA_DESKTOP_TIMING -eq '1') { $options += '--desktop-timing' }
if ($SourceTiming) {
    $env:FOXREC_QA_60 = '1'
    $options += '--fps60'
}
if ($Rapid) {
    if ($WithEncoder) { throw 'Rapid changes are a separate test.' }
    $env:FOXREC_QA_RAPID_CHART = '1'
    $options += '--rapid'
}
$worker = $null
try {
    if ($WithEncoder) {
        # A separate CPU encoder reads generated pixels at up to real time.
        # It never opens the desktop or an audio device and discards its output.
        $start = [Diagnostics.ProcessStartInfo]::new("$env:CAPTURE_BIN/tools/ffmpeg.exe")
        $start.UseShellExecute = $false
        $start.RedirectStandardOutput = $true
        $start.CreateNoWindow = $true
        foreach ($arg in @('-v','error','-nostdin','-progress','pipe:1','-nostats','-re','-f','lavfi','-i',
            'testsrc2=size=1920x1080:rate=30','-t','720','-an','-c:v','libx264','-preset','fast','-threads:v','2','-f','null','-')) {
            $start.ArgumentList.Add($arg)
        }
        $worker = [Diagnostics.Process]::Start($start)
        $stats = $worker.StandardOutput.ReadToEndAsync()
        if ($worker.WaitForExit(1500)) { throw 'Could not start concurrent H.264 workload' }
    }
    if ($env:RUNNER_ARCH -eq 'arm64') {
        ./ChartDesktop.exe $app $dir ./LongCapture.exe $Mode $seconds
    } else {
        $opts = @()
        if ($Mode -eq 'wgc') { $opts += '--wgc' }
        ./LongCapture.exe $app $dir $seconds @opts
    }
    if ($LASTEXITCODE) { throw "Recording interrupted (exit $LASTEXITCODE)" }
    if ($worker) {
        if ($worker.HasExited) { throw 'Second encoder stopped during capture' }
        $cpu = $worker.TotalProcessorTime.TotalSeconds
    }
} finally {
    if ($worker) {
        if (!$worker.HasExited) { $worker.Kill() }
        $worker.WaitForExit()
        $worker.Dispose()
    }
}
if ($WithEncoder) {
    $frames = [regex]::Matches($stats.GetAwaiter().GetResult(), '(?m)^frame=(\d+)')
    if ($frames.Count -eq 0) { throw 'Encoder did not report progress' }
    $count = [int]$frames[-1].Groups[1].Value
    if ($count -lt $seconds -or $cpu -le 0) { throw 'No sustained encoding workload' }
    "Concurrent 1080p30 H.264 workload processed $count frames in $([math]::Round($cpu,2)) seconds of CPU time"
}
Get-Content "$dir/capture-stats.json"
if ((Get-Content "$dir/capture-stats.json" | ConvertFrom-Json).source -ne $Mode) { throw 'Unexpected recording backend' }
python windows/qa/CheckLongCapture.py $dir --seconds $seconds --tools "$env:CAPTURE_BIN/tools" @options
if ($LASTEXITCODE) {
    # Retain timing without window content, pointer positions or device IDs.
    if (Test-Path "$dir/pointer.csv") {
        Get-Content "$dir/pointer.csv" | ForEach-Object { $_.Split(',')[0] } | Set-Content "$dir/timing.csv"
    }
    throw 'Long capture verification failed'
}
