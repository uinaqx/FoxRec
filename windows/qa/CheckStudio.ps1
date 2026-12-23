# Read only the bundled synthetic recording. Never enumerate or open a camera.
$ErrorActionPreference = 'Stop'
$name = 'Local\FoxRec-preview-' + [Guid]::NewGuid().ToString('N')
$map = [IO.MemoryMappedFiles.MemoryMappedFile]::CreateNew($name, 16 + 320 * 240 * 4)
$view = $map.CreateViewAccessor(0, 0, [IO.MemoryMappedFiles.MemoryMappedFileAccess]::Read)
$stop = [Threading.EventWaitHandle]::new($false, 'ManualReset', "$name-stop")
$app = $null
try {
    $root = (New-Item -ItemType Directory -Path "$env:RUNNER_TEMP/studio-check").FullName
    $app = Start-Process "$env:FOXREC_APP/FoxRec.Capture.exe" -WorkingDirectory $root -PassThru -WindowStyle Hidden -RedirectStandardError "$env:RUNNER_TEMP/preview.log" `
        -ArgumentList @('--demo-preview', $name, $PID, 'example', 1080, 30)
    $count = 0
    $last = 0
    $until = [Diagnostics.Stopwatch]::StartNew()
    while ($until.Elapsed.TotalSeconds -lt 12 -and !$app.HasExited -and $count -lt 8) {
        Start-Sleep -Milliseconds 35
        $serial = $view.ReadInt32(0)
        if (($serial -band 1) -or $serial -eq $last) { continue }
        $w = $view.ReadInt32(4)
        $h = $view.ReadInt32(8)
        $size = $view.ReadInt32(12)
        if ($w -lt 1 -or $w -gt 320 -or $h -lt 1 -or $h -gt 240 -or ($size -shr 16) -ne 1338 -or ($size -band 65535) -ne 808) {
            throw "Unexpected input $size or preview dimensions $w x $h"
        }
        $sample = [byte[]]::new(4 * $w * $h)
        $n = $view.ReadArray[byte](16, $sample, 0, $sample.Length)
        [Threading.Thread]::MemoryBarrier()
        if ($view.ReadInt32(0) -ne $serial) { continue }
        if ($n -ne $sample.Length -or $sample[3] -ne 255) { throw 'Incomplete BGRA frame' }
        $last = $serial
        $count++
    }
    $null = $stop.Set()
    if (!$app.WaitForExit(8000) -or $app.ExitCode -ne 0 -or $count -lt 8) { throw "Camera rehearsal failed after $count frames, exit $($app.ExitCode)" }
    if (Get-ChildItem -Force $root) { throw 'Rehearsal should not write any media or logs' }
    "PASS $count stable camera previews via Media Foundation from the bundled 1338x808 example, $w x $h BGRA, no files written" |
        Tee-Object -FilePath "$root/studio.txt"
} finally {
    $null = $stop.Set()
    if ($app -and !$app.WaitForExit(3000)) { $app.Kill() }
    if (Test-Path "$env:RUNNER_TEMP/preview.log") { Get-Content "$env:RUNNER_TEMP/preview.log" }
    $stop.Dispose()
    $view.Dispose()
    $map.Dispose()
}
