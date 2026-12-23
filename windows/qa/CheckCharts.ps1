$ErrorActionPreference = 'Stop'
if ($env:RUNNER_ARCH -eq 'arm64') {
  & "$env:FOXREC_APP/VerifyWindows.ps1" -CaptureOnly -Capture window,window-1080-60 -Output "$env:RUNNER_TEMP/window-check"
  & ./windows/qa/ChartDesktop.cmd
  if ($LASTEXITCODE) { throw "Isolated desktop verification failed ($LASTEXITCODE)" }
} else {
  & "$env:FOXREC_APP/VerifyWindows.ps1" -CaptureOnly -Capture gdi,gdi-hevc,wgc,window,window-1080-60 -Output "$env:RUNNER_TEMP/chart"
}

# Validate the original file, not the downscaled 12 fps sample used in the
# editor check. Media Foundation may deliver VFR when the CPU falls behind.
$root = if ($env:RUNNER_ARCH -eq 'arm64') { 'window-check' } else { 'chart' }
$folder = "$env:RUNNER_TEMP/$root/window-1080-60"
$movie = "$folder/screen.mp4"
$stats = Get-Content -Raw -LiteralPath "$folder/capture-stats.json" | ConvertFrom-Json
$probe = & "$env:FOXREC_APP/tools/ffprobe.exe" -v error -select_streams v:0 -show_entries 'stream=width,height,codec_name,duration:frame=best_effort_timestamp_time' -of json $movie | ConvertFrom-Json
if ($LASTEXITCODE) { throw 'Cannot read window recording' }
$video = $probe.streams[0]
if ($stats.source -ne 'wgc' -or $stats.targetFps -ne 60 -or $video.width -ne 1920 -or $video.height -ne 1080 -or $video.codec_name -ne 'h264') {
    throw 'Expected a 1920x1080 WGC recording with 60 fps selected'
}
$pts = @($probe.frames | ForEach-Object { [double]$_.best_effort_timestamp_time })
$maximum = 0.0
for ($i = 1; $i -lt $pts.Count; $i++) {
    $gap = $pts[$i] - $pts[$i-1]
    if ($gap -le 0) { throw "Non-increasing timestamp at frame $i" }
    $maximum = [Math]::Max($gap, $maximum)
}
if ($pts.Count -lt 30 -or $pts[0] -gt .1 -or $maximum -ge .5 -or [Math]::Abs([double]$video.duration - $pts[-1]) -ge .25 -or
    ($stats.writer -eq 'media-foundation' -and $pts.Count -ne $stats.submitted)) { throw "Incomplete or stalled recording: $($pts.Count) frames, $maximum s max gap" }
& "$env:FOXREC_APP/tools/ffmpeg.exe" -nostdin -v error -xerror -i $movie -map 0:v -f null -
if ($LASTEXITCODE) { throw 'Full HD recording decode failed' }
$report = 'PASS {0} 1920x1080 frames, 60 fps target, {1:F2} fps encoded, maximum timestamp gap {2:F4} s' -f $pts.Count, ($pts.Count / [double]$video.duration), $maximum
$report | Tee-Object -FilePath "$folder/test.txt" -Append
