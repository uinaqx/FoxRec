[CmdletBinding()]
param(
    [ValidateSet('x64','arm64')][string] $Arch = 'x64',
    [string] $Destination,
    [string] $ArchiveCache,
    [switch] $Offline,
    [switch] $Compact,
    [switch] $SkipFFmpeg
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
if (!$Destination) {
    $Destination = Join-Path $PSScriptRoot 'vendor'
    if ($Arch -eq 'arm64') { $Destination = Join-Path $Destination 'arm64' }
}
$null = New-Item -ItemType Directory -Force -Path $Destination
$Destination = (Resolve-Path -LiteralPath $Destination).ProviderPath
$work = Join-Path ([IO.Path]::GetTempPath()) ('FoxRec-deps-' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $work
$digests = @{}
$checksums = @(Get-Content -LiteralPath (Join-Path $PSScriptRoot 'notices/Tools.sha256'))
if ($Arch -eq 'arm64') { $checksums += Get-Content -LiteralPath (Join-Path $PSScriptRoot 'notices/FFmpeg-arm64.sha256') }
if ($Compact) { $checksums += Get-Content -LiteralPath (Join-Path $PSScriptRoot 'notices/Whisper-base.sha256') }
foreach ($line in $checksums) {
    if ($line -notmatch '^([0-9a-f]{64})  ([\w.-]+)$') { throw "Invalid tools manifest entry $line" }
    $digests[$Matches[2]] = $Matches[1]
}
function Test-ToolDigest([string] $Path, [string[]] $Expected) {
    return ((Test-Path -LiteralPath $Path -PathType Leaf) -and
        $Expected -contains (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash)
}
function Get-FoxRecDownload([string] $BaseUri, [string] $Name, [string[]] $Expected) {
    if ($ArchiveCache) {
        $cached = Join-Path $ArchiveCache $Name
        if (Test-ToolDigest $cached $Expected) { return $cached }
    }
    if ($Offline) { throw "Missing or unverified archive $Name. Supply -ArchiveCache or run once online." }
    $file = Join-Path $work $Name
    Write-Host "Downloading $Name"
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    Invoke-WebRequest -UseBasicParsing -Uri "$BaseUri/$Name" -OutFile $file
    if (!(Test-ToolDigest $file $Expected)) { throw "SHA-256 mismatch for $Name" }
    if ($ArchiveCache) {
        $null = New-Item -ItemType Directory -Force -Path $ArchiveCache
        Copy-Item -LiteralPath $file -Destination $cached -Force
    }
    return $file
}
function Test-FoxRecSet([string[]] $Names) {
    foreach ($name in $Names) {
        if (!(Test-ToolDigest (Join-Path $Destination $name) $digests[$name])) { return $false }
    }
    return $true
}
function Install-FoxRecTool([string] $Source, [string] $Name) {
    if (!(Test-ToolDigest $Source $digests[$Name])) { throw "Unexpected file in archive $Name" }
    Copy-Item -LiteralPath $Source -Destination (Join-Path $Destination $Name) -Force
}
function Install-SpeechModel([string] $Model, [string[]] $Sha256, [hashtable] $Files) {
    if (Test-FoxRecSet @($Files.Values)) { return }
    $archive = Get-FoxRecDownload $models "$Model.tar.bz2" $Sha256
    $entries = @($Files.Keys | ForEach-Object { "$Model/$_" })
    & tar -xf $archive -C $work @entries
    if ($LASTEXITCODE) { throw "Could not extract $Model. Use the tar provided by Windows 11." }
    foreach ($file in $Files.Keys) { Install-FoxRecTool (Join-Path $work "$Model/$file") $Files[$file] }
}
try {
    $tools = @($digests.Keys | Where-Object { $_ -match '\.(exe|dll)$' })
    if (!$SkipFFmpeg -and !(Test-FoxRecSet $tools)) {
        $release = 'https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/download/autobuild-2026-12-18-12-47'
        $build = 'ffmpeg-n8.1.4-43-gfc652537fd-win64-gpl-shared-8.1'
        $hash = 'a3fc0a4f0a0ca3da9bd64f841b7c411c577041c1e14581f0c1ae5aa27a0be5de'
        if ($Arch -eq 'arm64') {
            $build = 'ffmpeg-n8.1.4-43-gfc652537fd-winarm64-gpl-shared-8.1'
            $hash = 'ce214bb90e316f0ffd082c7245edbc13fe40c1500e60544a3f7349baab54619d'
        }
        $zip = Get-FoxRecDownload $release "$build.zip" $hash
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $archive = [IO.Compression.ZipFile]::OpenRead($zip)
        try {
            foreach ($tool in $tools) {
                $entry = $archive.GetEntry("$build/bin/$tool")
                if (!$entry) { throw "Missing $tool in $build" }
                $path = Join-Path $work $tool
                [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $path)
                Install-FoxRecTool $path $tool
            }
        } finally { $archive.Dispose() }
    }
    $models = 'https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models'
    $vad = 'silero_vad_v5.onnx'
    if (!(Test-FoxRecSet @($vad))) { Install-FoxRecTool (Get-FoxRecDownload $models $vad $digests[$vad]) $vad }
    Install-SpeechModel 'sherpa-onnx-zipformer-ctc-small-zh-int8-2025-07-16' '6a71c0cc442ba85ac1455ca23e4561e2a1ef18e55269a184a649d54e9cd0524c' @{
        'model.int8.onnx' = 'zh-ctc.int8.onnx'
        'tokens.txt' = 'zh-tokens.txt'
    }
    if ($Compact) {
        Install-SpeechModel 'sherpa-onnx-whisper-base' '911b2083efd7c0dca2ac3b358b75222660dc09fb716d64fbfc417ba6c99ff3de' @{
            'base-tokens.txt' = 'base-tokens.txt'
            'base-encoder.int8.onnx' = 'base-encoder.int8.onnx'
            'base-decoder.int8.onnx' = 'base-decoder.int8.onnx'
        }
    } else {
        Install-SpeechModel 'sherpa-onnx-whisper-small' '486a46afbb7ba798507190ffe02fea2dd726049af212e774537efac6afb210a6' @{
            'small-tokens.txt' = 'small-tokens.txt'
            'small-encoder.int8.onnx' = 'small-encoder.int8.onnx'
            'small-decoder.int8.onnx' = 'small-decoder.int8.onnx'
        }
    }
    $models = 'https://github.com/k2-fsa/sherpa-onnx/releases/download/tts-models'
    # Upstream repacked the archive on 2026-12-22. All seven files we
    # ship are identical and rechecked individually against Tools.sha256.
    Install-SpeechModel 'vits-melo-tts-zh_en' @(
        '826530766943389dad1512371db97997f51676922039268178105d79b5db8217',
        'e58351ed7149f290a54534538badd4077cdbe6fddc964b24d0bee870415d1514'
    ) @{
        'model.onnx' = 'melo.onnx'
        'tokens.txt' = 'melo-tokens.txt'
        'lexicon.txt' = 'melo-lexicon.txt'
        'date.fst' = 'melo-date.fst'
        'phone.fst' = 'melo-phone.fst'
        'number.fst' = 'melo-number.fst'
        'new_heteronym.fst' = 'melo-new_heteronym.fst'
    }
    Write-Host 'Verified local FoxRec tools.'
} finally {
    # Only the randomly named scratch directory created above is disposable.
    [IO.Directory]::Delete($work, $true)
}
