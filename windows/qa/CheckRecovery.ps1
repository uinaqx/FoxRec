param(
    [Parameter(Mandatory)][string]$Output,
    [string]$Recorder = "$PSScriptRoot\..\native\out\FoxRec.Capture.exe",
    [ValidateRange(1,20)][int]$Repetitions = 1,
    [switch]$SourceTiming
)
$ErrorActionPreference = 'Stop'
$Output = [IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $Output) { throw 'Use a new output directory' }
$null = New-Item -ItemType Directory -Path $Output
$summary = Join-Path $Output 'results.txt'
$signalHost = (Get-Command pwsh.exe).Source

for ($attempt = 1; $attempt -le $Repetitions; $attempt++) {
    foreach ($kind in 'closed','interrupted') {
        $name = if ($Repetitions -gt 1) { "$kind-$attempt" } else { $kind }
        $folder = Join-Path $Output $name
        $null = New-Item -ItemType Directory -Path $folder
        $startup = [Diagnostics.Stopwatch]::StartNew()
        $fixture = Start-Process $signalHost -NoNewWindow -PassThru -ArgumentList @(
            '-NoProfile','-NonInteractive','-ExecutionPolicy','RemoteSigned','-Sta','-File',
            ('"{0}"' -f "$PSScriptRoot\SignalWindow.ps1"),'-Folder',('"{0}"' -f $folder),'-Seconds',50,'-ConfirmClosure'
        ) -RedirectStandardError "$folder\signal-error.log" -RedirectStandardOutput "$folder\signal.log"
        $capture = $null
        $stopwatch = $null
        try {
            # Cold-starting this separate PowerShell/WPF process is not
            # part of recorder startup or the measured 10 second exit.
            while ($startup.Elapsed.TotalSeconds -lt 30 -and !(Test-Path "$folder\handle") -and !$fixture.HasExited) {
                Start-Sleep -Milliseconds 100
            }
            if ($fixture.HasExited -or !(Test-Path "$folder\handle")) { throw 'The test window did not open.' }
            "$name target ready in $($startup.ElapsedMilliseconds) ms"
            $hwnd = [long](Get-Content -Raw "$folder\handle")
            if (!$hwnd) { throw 'Invalid test window.' }
            $arguments = @(('"{0}"' -f $folder),'window',$hwnd,0,0,0,0)
            if ($SourceTiming) {
                $arguments += @(60,0,$PID,'""','""','""','h264',0,'""','""',0,'source')
            } else { $arguments += @(30,0) }
            $capture = Start-Process $Recorder -WindowStyle Hidden -PassThru -ArgumentList $arguments
            for ($i = 0; $i -lt 200 -and !(Test-Path "$folder\.ready") -and !$capture.HasExited; $i++) {
                Start-Sleep -Milliseconds 100
            }
            if (!(Test-Path "$folder\.ready")) { throw 'No captured frames' }
            Start-Sleep -Seconds 9
            if ($fixture.HasExited -or $capture.HasExited) { throw 'Fixture or capture exited before the test event' }
            $requested = [Diagnostics.Stopwatch]::GetTimestamp()
            $stopwatch = [Diagnostics.Stopwatch]::StartNew()
            if ($kind -eq 'closed') {
                [IO.File]::WriteAllText("$folder\end-signal",'')
            } else {
                $capture.Kill()
            }
            if (!$capture.WaitForExit(10000)) { throw "Capture did not exit after $kind" }
            $elapsed = $stopwatch.ElapsedMilliseconds
            if ($kind -eq 'closed') {
                if (!$fixture.WaitForExit(4000) -or $fixture.ExitCode -ne 0 -or !(Test-Path "$folder\window-closed")) {
                    throw 'No successful window closure acknowledgement'
                }
                $closed = [long](Get-Content -Raw "$folder\window-closed")
                $closedMs = [math]::Round(1000.0 * ($closed - $requested) / [Diagnostics.Stopwatch]::Frequency, 2)
                "$name window acknowledged in $closedMs ms"
                if ($capture.ExitCode -ne 0 -or !(Test-Path "$folder\capture-stats.json")) {
                    throw "Recording was not finalized on close (exit $($capture.ExitCode))"
                }
                $stats = Get-Content -Raw "$folder\capture-stats.json" | ConvertFrom-Json
                if ($stats.source -ne 'wgc' -or $stats.submitted -le 0) { throw 'Unexpected recording mode or missing samples' }
                if ($SourceTiming -and ($stats.timing -ne 'source' -or $stats.targetFps -ne 60)) {
                    throw 'Expected 60 FPS source timing'
                }
            }
            $probe = & ffprobe -v error -select_streams v:0 -show_entries stream=duration -of csv=p=0 "$folder\screen.mp4"
            $minimum = if ($kind -eq 'closed') { 8.5 } else { 7 }
            if ($LASTEXITCODE -ne 0 -or [double]$probe -lt $minimum) { throw "Insufficient recoverable video for $kind ($probe)" }
            $null = & ffmpeg -nostdin -v error -xerror -i "$folder\screen.mp4" -map 0:v:0 -f null -
            if ($LASTEXITCODE -ne 0) { throw 'Full decode failed' }
            "$name $probe seconds decodable, exit after $elapsed ms" | Tee-Object -FilePath $summary -Append
        } catch {
            "$name failure after $($stopwatch.ElapsedMilliseconds) ms. Window exited=$($fixture.HasExited), confirmed=$(Test-Path "$folder\window-closed"), capture exited=$($capture.HasExited)"
            foreach ($file in 'capture-stats.json','pointer.csv','screen.mp4','signal.log','signal-error.log','capture.log') {
                $path = Join-Path $folder $file
                if (Test-Path -LiteralPath $path) {
                    "$file $((Get-Item -LiteralPath $path).Length) bytes"
                    if ($file -eq 'capture-stats.json' -or $file.EndsWith('.log')) { Get-Content $path -Tail 10 }
                }
            }
            throw
        } finally {
            [IO.File]::WriteAllText("$folder\end-signal",'')
            [IO.File]::WriteAllText("$folder\.stop",'')
            foreach ($child in $capture,$fixture) {
                if ($null -eq $child) { continue }
                if (!$child.HasExited -and !$child.WaitForExit(5000)) { $child.Kill($true) }
                $child.Dispose()
            }
        }
    }
}
