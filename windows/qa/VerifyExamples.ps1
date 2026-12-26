[CmdletBinding()]
param([Parameter(Mandatory)][string]$Folder)
$ErrorActionPreference = 'Stop'
$dir = $env:FOXREC_APP
$sample = (Resolve-Path "$dir/../Demo/project.foxrec").ProviderPath
$Folder = (New-Item -ItemType Directory -Path $Folder).FullName
$qa = (New-Item -ItemType Directory -Path "$env:RUNNER_TEMP/proof").FullName
$small = "$Folder/FoxRec-demo.mp4"
$large = "$Folder/FoxRec-demo-4K60.mp4"
Copy-Item "$env:RUNNER_TEMP/functional/Example.mp4" $small
$proc = Start-Process "$dir/FoxRec.exe" -Wait -PassThru -ArgumentList @('--export',('"{0}"' -f $sample),('"{0}"' -f $large),2160,60,'h264','maximum')
if ($proc.ExitCode) { throw '4K demo export failed' }
function Verify-Video([string]$path, [int]$height, [int]$fps) {
    $probe = & "$dir/tools/ffprobe.exe" -v error -show_streams -show_format -of json $path | ConvertFrom-Json
    $v = $probe.streams | Where-Object codec_type -eq video
    $a = $probe.streams | Where-Object codec_type -eq audio
    if ($LASTEXITCODE -or $v.codec_name -ne 'h264' -or $v.height -ne $height -or $v.width -ne ($height * 16 / 9) -or
        $v.r_frame_rate -ne "$fps/1" -or $a.codec_name -ne 'aac' -or [double]$v.duration -lt 6.5 -or
        [Math]::Abs([double]$v.duration - [double]$a.duration) -gt 0.08) { throw "Invalid streams in $path" }
    & "$dir/tools/ffmpeg.exe" -v error -xerror -i $path -map 0:v -map 0:a -f null -
    if ($LASTEXITCODE) { throw "Decode failed for $path" }
    "PASS $($v.nb_frames) H.264 frames $($v.width)x$height at $fps fps with AAC $($a.sample_rate) Hz" | Tee-Object -FilePath "$qa/exports.txt" -Append
}
Verify-Video $small 1080 30
Verify-Video $large 2160 60
Add-Type -AssemblyName System.Drawing
foreach ($locale in 'zh','en') {
    $screens = Join-Path $qa "UI/$locale"
    $proc = Start-Process "$dir/FoxRec.exe" -Wait -PassThru -ArgumentList @('--snapshot',('"{0}"' -f $sample),('"{0}"' -f $screens),$locale)
    if ($proc.ExitCode -or (Get-Content "$screens/locale.txt" -Raw) -ne $locale) {
        if (Test-Path "$screens/error.txt") { Get-Content -LiteralPath "$screens/error.txt" }
        throw "UI snapshot failed for $locale"
    }
    foreach ($state in 'completion','studio','prompter','recorder-island','settings','sound') {
        if ((Get-Item "$screens/snap-$state.png").Length -lt 5000) { throw "Missing UI $locale/$state" }
    }
    foreach ($state in 'overview','dark','motion-curve','wheel','color','small-200dpi','opening','assistant','share','sticker','wallpapers','frame','finder','original') {
        if ((Get-Item "$screens/snap-editor-$state.png").Length -lt 5000) { throw "Missing UI $locale/$state" }
    }
    $layouts = @{ 'wide'='1600x950'; 'overview'='1280x760'; 'small-200dpi'='1680x1200'; 'frame'='1400x872'; 'wheel'='1400x872' }
    foreach ($state in $layouts.Keys) {
        $bitmap = [System.Drawing.Bitmap]::new("$screens/snap-editor-$state.png")
        try {
            $geometry = "$($bitmap.Width)x$($bitmap.Height)"
            if ($geometry -ne $layouts[$state]) { throw "Unexpected $locale/$state layout $geometry" }
            Write-Host "PASS $locale/$state $geometry"
        } finally { $bitmap.Dispose() }
    }
    foreach ($state in 'studio','prompter','settings','settings-recording','recorder-island','sound') {
        $bitmap = [System.Drawing.Bitmap]::new("$screens/snap-$state.png")
        try {
            $expected = if ($state -eq 'recorder-island') { 0 } else { 255 }
            if ($bitmap.GetPixel(1,1).A -ne $expected) { throw "Missing or incorrect window background $locale/$state" }
        } finally { $bitmap.Dispose() }
    }
}
$zh = (Get-FileHash "$qa/UI/zh/snap-settings.png").Hash
$en = (Get-FileHash "$qa/UI/en/snap-settings.png").Hash
if ($zh -eq $en) { throw 'Language change did not update the settings UI' }
"Commit $env:GITHUB_SHA" | Set-Content -LiteralPath "$qa/commit.txt"
[IO.Compression.ZipFile]::CreateFromDirectory($qa,"$Folder/FoxRec-QA.zip")
