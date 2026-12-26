[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Reference,
    [Parameter(Mandatory)][string]$Current,
    [Parameter(Mandatory)][string]$Output
)
$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $Output) { throw 'Use a new output directory' }
New-Item -ItemType Directory -Path $Output | Out-Null
$project = (Resolve-Path "$Current/../Demo/project.foxrec").Path
$measurements = @{ old = @{}; new = @{} }
$versions = @{ old = $Reference; new = $Current }
# Reverse the order in alternate runs to reduce cache and warm-up bias.
foreach ($run in 1..3) {
    $order = if ($run % 2) { 'old', 'new' } else { 'new', 'old' }
    foreach ($version in $order) {
        $dir = $versions[$version]
        $dest = "$Output/$version-$run"
        Write-Host "Run $run ($version)"
        $app = Start-Process "$dir/FoxRec.exe" -Wait -PassThru -ArgumentList @('--benchmark',('"{0}"' -f $project),('"{0}"' -f $dest))
        $report = Get-Content "$dest/benchmark.txt"
        $report
        if ($app.ExitCode -ne 0 -or $report[-1] -ne 'PASS') { throw 'Benchmark failed' }
        $records = $measurements[$version]
        foreach ($line in $report) {
            if ($line -match '^(.+?) (?:n=\d+ median=)?([\d.]+) ms') {
                $metric = $Matches[1]
                if (!$records.ContainsKey($metric)) { $records[$metric] = @() }
                $records[$metric] += [double]::Parse($Matches[2], [cultureinfo]::InvariantCulture)
            }
        }
    }
}
$stepHashes = @(Get-ChildItem -Path "$Output/*/benchmark.txt" | ForEach-Object {
    if ((Get-Content -Raw $_.FullName) -notmatch 'Step 24 .+checksum=([A-F0-9]{64})') { throw 'Missing step checksum' }
    $Matches[1]
})
if ($stepHashes.Count -ne 6 -or ($stepHashes | Sort-Object -Unique | Measure-Object).Count -ne 1) {
    throw 'Frame stepping returned different pixels'
}
Write-Host "PASS 24 directional 720p steps match across all six runs $($stepHashes[0])"
$summary = foreach ($metric in @('Cached 720p','Scrub 720p','Step 24','Overlay recovery','Composite 1080p','Aurora 1080p','Dense 3000 cuts','screen','hold','example','camera-cuts','jump-cuts','Lesson preview','lesson')) {
    if ($measurements.old[$metric].Count -ne 3 -or $measurements.new[$metric].Count -ne 3) { throw "Missing result for $metric" }
    $old = ($measurements.old[$metric] | Sort-Object)[1]
    $new = ($measurements.new[$metric] | Sort-Object)[1]
    $saving = [Math]::Round(100 * (1 - $new / $old), 2)
    "Median $metric (ms) old=$old new=$new time_saved=$saving%"
}
foreach ($label in 'screen', 'hold', 'example', 'camera-cuts', 'jump-cuts', 'lesson') {
    $a = "$Output/old-3/$label.mp4"
    $b = "$Output/new-3/$label.mp4"
    $counts = foreach ($file in $a, $b) {
        $n = & "$Current/tools/ffprobe.exe" -v error -select_streams v:0 -count_frames -show_entries stream=nb_read_frames -of csv=p=0 $file
        if ($LASTEXITCODE -or [int]$n -lt 1) { throw "Unreadable movie $label" }
        [int]$n
    }
    if ($counts[0] -ne $counts[1]) { throw "Mismatched frame count $label" }
    $out = (& "$Current/tools/ffmpeg.exe" -nostdin -hide_banner -i $a -i $b -lavfi ssim -f null - 2>&1 | Out-String)
    if ($LASTEXITCODE -or $out -notmatch 'All:([\d.]+)') { throw "No similarity result $out" }
    $similarity = [double]::Parse($Matches[1], [cultureinfo]::InvariantCulture)
    if ($similarity -lt .99) { throw "Export fidelity regression on $label ($similarity)" }
    $summary += "Similarity $label frames=$($counts[0]) SSIM=$similarity"
    $hashes = foreach ($file in $a, $b) {
        $samples = "$file.pcm"
        & "$Current/tools/ffmpeg.exe" -v error -nostdin -i $file -map 0:a:0 -ac 2 -ar 48000 -f s16le $samples
        if ($LASTEXITCODE -or (Get-Item -LiteralPath $samples).Length -lt 48000) { throw "Unreadable audio $label" }
        $frames = (Get-Item -LiteralPath $samples).Length / 4
        (Get-FileHash -LiteralPath $samples -Algorithm SHA256).Hash
        Remove-Item -LiteralPath $samples
    }
    if ($hashes[0] -ne $hashes[1]) { throw "Decoded stereo mismatch on $label" }
    $summary += "Audio $label frames=$frames identical 48 kHz stereo samples"
}
$summary | Set-Content "$Output/summary.txt"
$summary
