$ErrorActionPreference = 'Stop'
if ($env:RUNNER_ARCH -eq 'arm64') {
  & "$env:FOXREC_APP/VerifyWindows.ps1" -CaptureOnly -Capture window,window-1080-60,window-1080-source-60,window-1080-source-half-60,window-4k-source-half-60 -Output "$env:RUNNER_TEMP/window-check"
  & ./windows/qa/ChartDesktop.cmd
  if ($LASTEXITCODE) { throw "Isolated desktop verification failed ($LASTEXITCODE)" }
} else {
  & "$env:FOXREC_APP/VerifyWindows.ps1" -CaptureOnly -Capture gdi,gdi-hevc,gdi-source-60,gdi-source-hevc,gdi-source-half-60,wgc,window,window-1080-60,window-1080-source-60,window-1080-source-half-60,window-4k-source-half-60 -Output "$env:RUNNER_TEMP/chart"
}

# Validate the original file, not the downscaled 12 fps sample used in the
# editor check. Media Foundation may deliver VFR when the CPU falls behind.
$root = if ($env:RUNNER_ARCH -eq 'arm64') { 'window-check' } else { 'chart' }
function Test-Recording([string]$source, [bool]$adaptive) {
    $desktop = $source.StartsWith('gdi-')
    $path = if ($desktop) { 'chart' } else { $root }
    $folder = "$env:RUNNER_TEMP/$path/$source"
    $movie = "$folder/screen.mp4"
    $stats = Get-Content -Raw -LiteralPath "$folder/capture-stats.json" | ConvertFrom-Json
    $probe = & "$env:FOXREC_APP/tools/ffprobe.exe" -v error -select_streams v:0 -show_entries 'stream=width,height,codec_name,duration:frame=best_effort_timestamp_time' -of json $movie | ConvertFrom-Json
    if ($LASTEXITCODE) { throw 'Cannot read window recording' }
    $video = $probe.streams[0]
    $factor = if ($source.Contains('-half-')) { 2 } else { 1 }
    $uhd = $source -eq 'window-4k-source-half-60'
    $originalW = if ($desktop) { 320 } elseif ($uhd) { 3840 } else { 1920 }
    $originalH = if ($desktop) { 180 } elseif ($uhd) { 2160 } else { 1080 }
    if ($uhd -and ($stats.resizes -lt 2 -or $stats.overlapped -lt 0 -or $stats.overlapped -gt $stats.prefetched)) {
        throw '4K window resize or transfer counters missing'
    }
    if ($stats.inputWidth -ne $originalW -or $stats.inputHeight -ne $originalH -or
        $video.width * $factor -ne $originalW -or $video.height * $factor -ne $originalH -or
        $stats.outputWidth -ne $video.width -or $stats.outputHeight -ne $video.height) {
        throw "Unexpected physical area or encoded dimensions for $source"
    }
    if ($desktop) {
        python -B ./windows/qa/CheckLongCapture.py $folder --fragments-only | Tee-Object -FilePath "$folder/test.txt" -Append
        if ($LASTEXITCODE) { throw 'Incomplete timed desktop recording' }
        $codec = if ($source.EndsWith('hevc')) { 'hevc' } else { 'h264' }
        if ($stats.source -ne 'gdi' -or $stats.targetFps -ne 60 -or
            $video.codec_name -ne $codec -or $stats.writer -ne 'ffmpeg' -or $stats.writerDropped -ne 0 -or
            $stats.samples -ne $stats.submitted + $stats.omitted -or $stats.submitted -ne $stats.samples - $stats.identical + $stats.checkpoints) {
            throw 'Unexpected timed desktop settings or frame counts'
        }
    } elseif ($stats.source -ne 'wgc' -or $stats.targetFps -ne 60 -or $video.codec_name -ne 'h264') {
        throw 'Expected a WGC recording with 60 fps selected'
    }
    $pts = @($probe.frames | ForEach-Object { [double]$_.best_effort_timestamp_time })
    $maximum = 0.0
    for ($i = 1; $i -lt $pts.Count; $i++) {
        $gap = $pts[$i] - $pts[$i-1]
        if ($gap -le 0) { throw "Non-increasing timestamp at frame $i" }
        $maximum = [Math]::Max($gap, $maximum)
    }
    # Media Foundation can fill a missed scheduler tick with a repeated frame.
    # Verify the complete tick grid in that case and retain the true submitted
    # count separately. A file with a missing sample must still fail this test.
    $expected = [int][Math]::Round([double]$stats.seconds * $stats.targetFps)
    $inputTimes = @(Import-Csv "$folder/pointer.csv" | ForEach-Object { [double]$_.time })
    $minimum = if ($adaptive) { 5 } else { 30 }
    if ($inputTimes.Count -ne $stats.samples -or $stats.submitted -gt $stats.samples -or $stats.submitted -lt $minimum -or
        [Math]::Abs($inputTimes[-1] - [double]$video.duration) -ge .22) { throw 'Capture and cursor samples do not agree' }
    if ($pts.Count -lt $stats.submitted -or $pts.Count -gt $expected -or $pts[0] -gt .1 -or $maximum -ge .5 -or
        [Math]::Abs([double]$video.duration - [double]$stats.seconds) -gt .00005 -or [Math]::Abs([double]$video.duration - $pts[-1]) -ge .25) {
        throw "Incomplete or stalled recording: $($stats.submitted) submitted, $($pts.Count) decoded, $expected ticks, $maximum s max gap"
    }
    if ($adaptive) {
        if ($stats.timing -ne 'source' -or $pts.Count -ne $stats.submitted -or $stats.omitted -lt $stats.samples * .5 -or
            $stats.submitted + $stats.omitted -ne $stats.samples -or $maximum -gt .35 -or $stats.checkpoints -le 0) {
            throw 'Expected source timestamps, idle suppression, complete samples and recovery checkpoints'
        }
        Write-Host "PASS source timing skipped $($stats.omitted) redundant frames, kept $($stats.checkpoints) recovery checkpoints"
    } elseif ($pts.Count -ne $stats.submitted) {
        if ($pts.Count -ne $expected) { throw 'Incomplete CFR presentation grid' }
        for ($i = 0; $i -lt $pts.Count; $i++) {
            if ([Math]::Abs($pts[$i] - $i / $stats.targetFps) -gt .001) { throw "Off-grid timestamp at frame $i" }
        }
    }
    # Check opposite colors above and below the midline on every decoded frame.
    $crop = '64:' + $(if ($desktop) { 100 / $factor } else { 400 / $factor })
    & "$env:FOXREC_APP/tools/ffmpeg.exe" -nostdin -v error -xerror -i $movie -map 0:v -vf "crop=$crop,scale=1:2:flags=neighbor,format=rgb24" -fps_mode passthrough -f rawvideo "$folder/chart.rgb"
    if ($LASTEXITCODE) { throw "Recording decode failed for $source" }
    $pixels = [IO.File]::ReadAllBytes("$folder/chart.rgb")
    if ($pixels.Length -ne $pts.Count * 6) { throw 'Missing RGB samples' }
    $flipped = $false
    for ($i = 0; $i -lt $pts.Count; $i++) {
        $k = $i * 6
        $top = [int]$pixels[$k+2] - $pixels[$k+1]
        $bottom = [int]$pixels[$k+5] - $pixels[$k+4]
        if ($top -lt -45 -and $bottom -gt 45 -and $i -gt 0) { $flipped = $true }
        elseif ($flipped -or $top -lt 45 -or $bottom -gt -45) { throw "Unexpected or paused color at frame $i" }
    }
    if (!$flipped) { throw 'No post-pause transition' }
    $report = 'PASS {4}x{5}, 60 fps target, {0} submitted, {1} decoded, {2:F2} fps encoded, maximum timestamp gap {3:F4} s, all colors correct' -f $stats.submitted, $pts.Count, ($pts.Count / [double]$video.duration), $maximum, $video.width, $video.height
    if ($desktop) {
        foreach ($t in $pts) {
            if ([Math]::Abs($t * 60 - [Math]::Round($t * 60)) -gt .0001) { throw 'Off-grid GDI sample' }
        }
        $report = "PASS GDI $codec VFR, $($stats.samples) samples, $($pts.Count) decoded, $($stats.checkpoints) recovery samples, all colors correct"
    }
    $report | Tee-Object -FilePath "$folder/test.txt" -Append
}
Test-Recording 'window-1080-60' $false
Test-Recording 'window-1080-source-60' $true
Test-Recording 'gdi-source-60' $true
Test-Recording 'gdi-source-hevc' $true
Test-Recording 'gdi-source-half-60' $true
Test-Recording 'window-1080-source-half-60' $true
Test-Recording 'window-4k-source-half-60' $true

# Use the extracted recorder and the actual export CLI, not just a copy of
# the sampler. Only the synthetic chart is visible to this capture helper.
& ./windows/qa/BuildChecks.cmd $env:RUNNER_ARCH moving-only
if ($LASTEXITCODE) { throw 'Could not build the moving test window' }
$moving = "$env:RUNNER_TEMP/moving-edit"
./DynamicCapture.exe "$env:FOXREC_APP/FoxRec.Capture.exe" $moving 60 15 --source
if ($LASTEXITCODE) { throw "Moving capture failed ($LASTEXITCODE)" }
python -B ./windows/qa/CheckDynamic.py $moving 60 15 "$env:FOXREC_APP/tools" --source --editor
if ($LASTEXITCODE) { throw 'Moving capture to editor verification failed' }
Get-Content -LiteralPath "$moving/delivery.txt" | Add-Content -LiteralPath "$env:RUNNER_TEMP/$root/window-1080-source-60/test.txt"
