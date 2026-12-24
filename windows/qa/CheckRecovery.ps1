param(
    [Parameter(Mandatory)][string]$Output,
    [string]$Recorder = "$PSScriptRoot\..\native\out\FoxRec.Capture.exe",
    [ValidateRange(1,20)][int]$Repetitions = 1
)
$ErrorActionPreference = 'Stop'
$Output = [IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $Output) { throw 'Use a new output directory' }
$null = New-Item -ItemType Directory -Path $Output
$summary = Join-Path $Output 'results.txt'

for ($attempt = 1; $attempt -le $Repetitions; $attempt++) {
    foreach ($kind in 'closed','interrupted') {
        $name = if ($Repetitions -gt 1) { "$kind-$attempt" } else { $kind }
        $folder = Join-Path $Output $name
        $null = New-Item -ItemType Directory -Path $folder
        $fixture = Start-Process pwsh.exe -WindowStyle Hidden -PassThru -ArgumentList @(
            '-NoProfile','-NonInteractive','-ExecutionPolicy','RemoteSigned','-Sta','-File',
            ('"{0}"' -f "$PSScriptRoot\SignalWindow.ps1"),'-Folder',('"{0}"' -f $folder),'-Seconds',50,'-ConfirmClosure'
        ) -RedirectStandardError "$folder\signal-error.log" -RedirectStandardOutput "$folder\signal.log"
        $capture = $null
        $stopwatch = $null
        try {
            for ($i = 0; $i -lt 120 -and !(Test-Path "$folder\handle") -and !$fixture.HasExited; $i++) {
                Start-Sleep -Milliseconds 100
            }
            if ($fixture.HasExited -or !(Test-Path "$folder\handle")) { throw 'The test window did not open.' }
            $hwnd = [long](Get-Content -Raw "$folder\handle")
            if (!$hwnd) { throw 'Invalid test window.' }
            $capture = Start-Process $Recorder -WindowStyle Hidden -PassThru -ArgumentList @(
                ('"{0}"' -f $folder),'window',$hwnd,0,0,0,0,30,0
            )
            for ($i = 0; $i -lt 200 -and !(Test-Path "$folder\.ready") -and !$capture.HasExited; $i++) {
                Start-Sleep -Milliseconds 100
            }
            if (!(Test-Path "$folder\.ready")) { throw 'No captured frames' }
            Start-Sleep -Seconds 9
            if ($fixture.HasExited -or $capture.HasExited) { throw 'Fixture or capture exited before the test event' }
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
                if ($capture.ExitCode -ne 0 -or !(Test-Path "$folder\capture-stats.json")) {
                    throw "Recording was not finalized on close (exit $($capture.ExitCode))"
                }
                $stats = Get-Content -Raw "$folder\capture-stats.json" | ConvertFrom-Json
                if ($stats.source -ne 'wgc' -or $stats.submitted -le 0) { throw 'Unexpected recording mode or missing samples' }
            }
            $probe = & ffprobe -v error -select_streams v:0 -show_entries stream=duration -of csv=p=0 "$folder\screen.mp4"
            $minimum = if ($kind -eq 'closed') { 8.5 } else { 7 }
            if ($LASTEXITCODE -ne 0 -or [double]$probe -lt $minimum) { throw "Insufficient recoverable video for $kind ($probe)" }
            $null = & ffmpeg -nostdin -v error -xerror -i "$folder\screen.mp4" -map 0:v:0 -f null -
            if ($LASTEXITCODE -ne 0) { throw 'Full decode failed' }
            "$name $probe seconds decodable, exit after $elapsed ms" | Tee-Object -FilePath $summary -Append
        } catch {
            "$name failure after $($stopwatch.ElapsedMilliseconds) ms. Window exited=$($fixture.HasExited), confirmed=$(Test-Path "$folder\window-closed"), capture exited=$($capture.HasExited)"
            foreach ($file in 'capture-stats.json','pointer.csv','screen.mp4','signal-error.log','capture.log') {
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
