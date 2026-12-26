# Exercise only this test process's own synthetic window. No default
# endpoint or microphone is ever selected by this fixture.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'Use a disposable Windows runner for this check.'
}
Add-Type -AssemblyName System.Windows.Forms
$hostWindow = [Windows.Forms.Form]::new()
$hostWindow.Text = 'FoxRec application loopback fixture'
$hostWindow.ClientSize = [Drawing.Size]::new(460, 280)
$hostWindow.StartPosition = 'CenterScreen'
$hostWindow.BackColor = [Drawing.Color]::MidnightBlue
$hostWindow.Show()
$hostWindow.Refresh()
$service = Get-Service Audiosrv -ErrorAction SilentlyContinue
if ($service -and $service.Status -eq 'Stopped') {
    try { Start-Service Audiosrv -ErrorAction Stop; $service.Refresh() }
    catch { Write-Host 'No Windows audio service on this host. Checking the refusal path.' }
}
try {
    foreach ($mismatch in @($true, $false)) {
        $folder = Join-Path $env:RUNNER_TEMP ("app-sound-" + [Guid]::NewGuid().ToString('N'))
        [void](New-Item -ItemType Directory -Path $folder)
        $pidToCheck = if ($mismatch) { $PID + 1 } else { $PID }
        $psi = [Diagnostics.ProcessStartInfo]::new("$env:FOXREC_APP/FoxRec.Capture.exe")
        $psi.UseShellExecute = $false
        $psi.CreateNoWindow = $true
        # An intentionally unusable output-device ID proves that the scoped
        # path never depends on that endpoint, even on a silent desktop.
        foreach ($value in @($folder, 'window', $hostWindow.Handle.ToInt64(), 0, 0, 0, 0, 60, 1, $PID,
            'unused-render-device', '', '', 'h264', 0, '', '', 0, 'source', 0, $pidToCheck)) {
            $psi.ArgumentList.Add([string]$value)
        }
        $worker = [Diagnostics.Process]::Start($psi)
        try {
            $elapsed = [Diagnostics.Stopwatch]::StartNew()
            $active = $null
            while (!$worker.HasExited -and $elapsed.Elapsed.TotalSeconds -lt 24) {
                [Windows.Forms.Application]::DoEvents()
                if (Test-Path "$folder/.ready") {
                    if ($mismatch) { throw 'Window owner mismatch was accepted' }
                    if (!$active) { $active = [Diagnostics.Stopwatch]::StartNew() }
                    if ($active.Elapsed.TotalSeconds -gt 2.5) {
                        [IO.File]::WriteAllText("$folder/.stop", '1')
                        break
                    }
                }
                Start-Sleep -Milliseconds 15
            }
            if (!$worker.WaitForExit(10000)) { throw 'Application capture failed to exit' }
            $log = if (Test-Path "$folder/capture.log") { Get-Content "$folder/capture.log" -Raw } else { '' }
            if (Test-Path "$folder/mic.wav") { throw 'Unexpected microphone track' }
            if ($mismatch) {
                if (!$worker.ExitCode -or $log -notmatch 'Selected window has changed' -or (Test-Path "$folder/system.wav")) {
                    throw "Incorrect process validation $log"
                }
                'PASS re-used window handle refused before audio capture'
                continue
            }
            if ($worker.ExitCode) {
                if ($log -notmatch 'Selected application audio unavailable' -or $active -or (Test-Path "$folder/system.wav")) {
                    throw "Did not fail closed $log"
                }
                if ($service -and $service.Status -eq 'Running') { throw "Application activation failed $log" }
                "PASS unavailable audio service, stopped without a system capture $log"
                continue
            }
            $stats = Get-Content "$folder/system-stats.json" -Raw | ConvertFrom-Json
            if (!$active -or $stats.scope -ne 'application' -or $stats.rate -ne 48000 -or
                $stats.outputFrames -lt 96000 -or !(Test-Path "$folder/system.wav")) { throw "Missing process audio $log" }
            "PASS application-only loopback, $($stats.outputFrames) frames at 48 kHz, no microphone or output-device activation"
        } finally {
            if (!$worker.HasExited) { $worker.Kill(); $worker.WaitForExit() }
            $worker.Dispose()
        }
    }
} finally { $hostWindow.Dispose() }
