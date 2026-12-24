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
# A link that works in the repository may be broken in the ZIP or after setup.
$prefix = [IO.Path]::GetFullPath($dir) + [IO.Path]::DirectorySeparatorChar
$checked = 0
foreach ($doc in Get-ChildItem -LiteralPath $dir -File -Filter '*.md') {
    $content = Get-Content -Raw -LiteralPath $doc.FullName -Encoding UTF8
    foreach ($link in [regex]::Matches($content, '(?:\]\(|(?:src|href)=")([^#")\s]+)')) {
        $relative = $link.Groups[1].Value
        if ($relative -match '^https?://') { continue }
        $target = [IO.Path]::GetFullPath([uri]::UnescapeDataString($relative), $prefix)
        if (!$target.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) -or !(Test-Path -LiteralPath $target -PathType Leaf)) {
            throw "Missing portable link in $($doc.Name) to $relative"
        }
        $checked++
    }
}
if (!$checked) { throw 'No offline documentation links found' }
"PASS $checked local documentation links in the extracted package"
if ($compact) {
    # The Windows extraction is the reference for setup. A manifest made on
    # the packaging host would also accept any filenames it decoded wrongly.
    $files = foreach ($item in Get-ChildItem -LiteralPath $extract -File -Force -Recurse) {
        $path = [IO.Path]::GetRelativePath($extract, $item.FullName).Replace('\', '/')
        $digest = (Get-FileHash -Algorithm SHA256 -LiteralPath $item.FullName).Hash.ToLowerInvariant()
        "$digest  $path"
    }
    [IO.File]::WriteAllText("$env:RUNNER_TEMP/payload.sha256", ($files -join "`n") + "`n", [Text.UTF8Encoding]::new($false))
    "Recorded $($files.Count) original filenames and hashes from the Windows ZIP extraction"
}
"FOXREC_APP=$dir" | Out-File $env:GITHUB_ENV -Append
& "$dir/VerifyWindows.ps1" -Output "$env:RUNNER_TEMP/functional" -CameraReference "$PSScriptRoot/fixtures/astronaut.png"
