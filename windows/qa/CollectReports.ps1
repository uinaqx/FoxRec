# The public QA archive contains only explicit synthetic test reports.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('x64','arm64')][string]$Arch,
    [Parameter(Mandatory)][ValidateSet('base','small')][string]$Model
)
$ErrorActionPreference = 'Stop'
if ($env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or !$env:GITHUB_SHA) { throw 'Use a clean hosted test runner' }
$folder = (New-Item -Type Directory -Path "results/$Arch-$Model" -Force).FullName
$items = @('functional/media/verification','functional/ui/editor','functional/editing/workflow','motion/motion','motion-ui/editor','studio-check/studio',
                  'chart/gdi/test','chart/gdi-hevc/test','chart/gdi-source-60/test','chart/gdi-source-hevc/test','chart/gdi-source-half-60/test',
                  'chart/wgc/test','chart/window/test','chart/window-1080-60/test','chart/window-1080-source-60/test','chart/window-1080-source-half-60/test','chart/window-4k-source-half-60/test')
if ($Model -eq 'base') { $items += 'journey/test' }
foreach ($item in $items) {
    $name = $item.Replace('/','-')
    $source = if ($Arch -eq 'arm64' -and $item.StartsWith('chart/window')) { $item.Replace('chart/', 'window-check/') } else { $item }
    $body = [IO.File]::ReadAllText("$env:RUNNER_TEMP/$source.txt")
    if (!$body.Trim() -or $body -match '(?m)^(?:FAILED|DISPATCHER)') { throw "Missing or failed report: $source" }
    $body = $body.Replace($env:RUNNER_TEMP, '%TEMP%').Replace($env:USERPROFILE,'%USERPROFILE%').Replace($env:GITHUB_WORKSPACE,'%WORKSPACE%')
    [IO.File]::WriteAllText("$folder/$name.txt", $body)
}
"Commit $env:GITHUB_SHA" | Set-Content -Encoding utf8 -LiteralPath "$folder/commit.txt"
