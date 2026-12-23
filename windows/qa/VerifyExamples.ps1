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
$proc = Start-Process "$dir/FoxRec.exe" -Wait -PassThru -ArgumentList @('--snapshot',('"{0}"' -f $sample),('"{0}"' -f "$qa/UI"))
if ($proc.ExitCode -or !(Test-Path "$qa/UI/snap-editor-overview.png")) { throw 'UI snapshot failed' }
foreach ($item in 'functional/media/verification','functional/ui/editor','functional/editing/workflow','motion/motion','motion-ui/editor','chart/gdi/test','chart/gdi-hevc/test','chart/wgc/test','chart/window/test') {
    $label = $item.Replace('/','-')
    $body = [IO.File]::ReadAllText("$env:RUNNER_TEMP/$item.txt")
    $body = $body.Replace($env:RUNNER_TEMP, '%TEMP%').Replace($env:USERPROFILE,'%USERPROFILE%')
    [IO.File]::WriteAllText("$qa/$label.txt", $body)
}
"Commit $env:GITHUB_SHA" | Set-Content -LiteralPath "$qa/commit.txt"
[IO.Compression.ZipFile]::CreateFromDirectory($qa,"$Folder/FoxRec-QA.zip")
