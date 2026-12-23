[CmdletBinding()]
param([Parameter(Mandatory)][ValidateSet('x64','arm64')][string]$Arch,
      [Parameter(Mandatory)][ValidateSet('base','small')][string]$Model)
$ErrorActionPreference = 'Stop'
if ([Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString() -ne $Arch) { throw 'Native QA host required' }
$compact = $Model -eq 'base'
& "$PSScriptRoot/../build.ps1" -Arch $Arch -Compact:$compact -Zip
$suffix = if ($compact) { '-compact' } else { '' }
$name = "FoxRec-Windows-$Arch$suffix.zip"
$file = (Resolve-Path "$PSScriptRoot/../dist/$name").ProviderPath
if ((Get-FileHash $file).Hash -ne ((Get-Content -Raw "$file.sha256") -split '\s+')[0]) { throw 'Package checksum mismatch' }
$extract = Join-Path $env:RUNNER_TEMP '便携包 test'
[IO.Compression.ZipFile]::ExtractToDirectory($file, $extract)
$dir = Join-Path $extract "FoxRec-win-$Arch"
if (!(Test-Path -LiteralPath "$dir/tools/$Model-encoder.int8.onnx")) { throw 'Incorrect speech model' }
"FOXREC_APP=$dir" | Out-File $env:GITHUB_ENV -Append
& "$dir/VerifyWindows.ps1" -Output "$env:RUNNER_TEMP/functional" -CameraReference "$PSScriptRoot/fixtures/astronaut.png"
