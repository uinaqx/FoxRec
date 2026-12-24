[CmdletBinding()]
param(
    [string] $Dotnet = 'dotnet',
    [ValidateSet('x64','arm64')][string] $Arch = 'x64',
    [string] $FFmpegBin,
    [string] $ArchiveCache,
    [switch] $Offline,
    [switch] $Compact,
    [switch] $UseExistingCapture,
    [switch] $Installer,
    [string] $MakeNSIS = 'makensis',
    [switch] $Zip
)
$ErrorActionPreference = 'Stop'
$win = $PSScriptRoot
$vendor = Join-Path $win 'vendor'
$native = Join-Path $win 'native/out'
$release = Join-Path $win 'dist'
$dist = $release
$machine = 34404
if ($Arch -eq 'arm64') {
    $vendor = Join-Path $vendor 'arm64'
    $native = Join-Path $native 'arm64'
    $dist = Join-Path $dist 'arm64'
    $machine = 43620
}
if ($Compact) { $dist = Join-Path $dist 'compact' }
$packageName = if ($Compact) { "FoxRec-Windows-$Arch-compact.zip" } else { "FoxRec-Windows-$Arch.zip" }
$stage = Join-Path $dist ('.build-' + [Guid]::NewGuid().ToString('N'))
$out = Join-Path $stage "FoxRec-win-$Arch"
$notices = Join-Path $out 'notices'
$guide = Join-Path $out 'guide'
$tools = Join-Path $out 'tools'
$demo = Join-Path $stage 'Demo'

function Test-WindowsExecutable([string] $Path) {
    if (!(Test-Path -LiteralPath $Path -PathType Leaf)) { throw "Missing Windows executable $Path" }
    $file = [IO.BinaryReader]::new([IO.File]::OpenRead($Path))
    try {
        if ($file.ReadUInt16() -ne 0x5a4d) { throw "Invalid executable $Path" }
        $file.BaseStream.Position = 60
        $file.BaseStream.Position = $file.ReadUInt32()
        if ($file.ReadUInt32() -ne 0x4550 -or $file.ReadUInt16() -ne $machine) { throw "Expected $Arch PE file $Path" }
    } finally { $file.Dispose() }
}

function Copy-PackageNotices([string] $Name, [string] $Path) {
    if (!(Test-Path -LiteralPath $Path -PathType Container)) { return }
    foreach ($file in Get-ChildItem -File -LiteralPath $Path | Where-Object Name -match 'LICENSE|THIRD.?PARTY') {
        Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $notices "$Name-$($file.Name)") -Force
    }
}

function Write-PortableZip {
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $target = Join-Path $release $packageName
    $temp = "$target.partial"
    $stream = [IO.File]::Create($temp)
    try {
        $archive = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create, $true, [Text.Encoding]::UTF8)
        try {
            # Archive only this build. Never include previous releases, user projects or local tools.
            foreach ($file in Get-ChildItem -LiteralPath $stage -File -Recurse | Sort-Object FullName) {
                $relative = $file.FullName.Substring($stage.Length + 1).Replace('\', '/')
                $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, $relative, [IO.Compression.CompressionLevel]::Optimal)
            }
        } finally { $archive.Dispose() }
    } finally { $stream.Dispose() }
    Move-Item -LiteralPath $temp -Destination $target -Force
    $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $target).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText("$target.sha256", "$hash  $packageName" + [Environment]::NewLine, [Text.Encoding]::ASCII)
    Get-Item -LiteralPath $target
}

if (!$UseExistingCapture) {
    & (Join-Path $win 'native/build.cmd') $Arch
    if ($LASTEXITCODE) { throw 'Native capture build failed. Install Visual Studio C++ and the Windows 11 SDK.' }
}
Test-WindowsExecutable (Join-Path $native 'FoxRec.Capture.exe')
Test-WindowsExecutable (Join-Path $native 'FoxRec.Pixels.dll')
& (Join-Path $win 'prepare-tools.ps1') -Arch $Arch -ArchiveCache $ArchiveCache -Offline:$Offline -Compact:$Compact -SkipFFmpeg:([bool]$FFmpegBin)
$null = New-Item -ItemType Directory -Force -Path $stage
try {
    $argsPublish = @('publish', (Join-Path $win 'app/FoxRec.csproj'), '-r', "win-$Arch", '-c', 'Release',
        '--self-contained', 'true', '-o', $out, '-p:EnableWindowsTargeting=true', '-p:IncludeVendor=false',
        '-p:DebugType=None', '-p:DebugSymbols=false')
    if ($Offline) { $argsPublish += @('-p:RestoreIgnoreFailedSources=true', '-p:NuGetAudit=false') }
    & $Dotnet @argsPublish
    if ($LASTEXITCODE) { throw 'Windows publish failed' }
    $null = New-Item -ItemType Directory -Force -Path $tools, $notices, $demo, $guide
    Get-ChildItem -LiteralPath (Join-Path $win 'guide') -File -Filter '*.png' | Copy-Item -Destination $guide
    Copy-Item -LiteralPath (Join-Path $win '../LICENSE'), (Join-Path $win 'README.md'), (Join-Path $win 'README.en.md'), (Join-Path $win '交接.md'), (Join-Path $win '验收记录.md'), (Join-Path $win 'PARITY.md') -Destination $out
    Copy-Item -LiteralPath (Join-Path $win 'qa/VerifyWindows.ps1') -Destination $out
    Get-ChildItem -LiteralPath (Join-Path $win 'example') | Copy-Item -Destination $demo -Recurse
    Get-ChildItem -File -LiteralPath (Join-Path $win 'notices') | Copy-Item -Destination $notices
    if ($Arch -eq 'arm64') {
        $manifest = Join-Path $notices 'Tools.sha256'
        $lines = @(Get-Content -LiteralPath $manifest | Where-Object { $_ -notmatch '\.(exe|dll)$' })
        $lines += Get-Content -LiteralPath (Join-Path $notices 'FFmpeg-arm64.sha256')
        $lines | Set-Content -Encoding ASCII -LiteralPath $manifest
    }
    if ($Compact) {
        $manifest = Join-Path $notices 'Tools.sha256'
        $lines = @(Get-Content -LiteralPath $manifest | Where-Object { $_ -notmatch '  small-' })
        $lines += Get-Content -LiteralPath (Join-Path $notices 'Whisper-base.sha256')
        $lines | Set-Content -Encoding ASCII -LiteralPath $manifest
    }
    foreach ($line in Get-Content -LiteralPath (Join-Path $notices 'Tools.sha256')) {
        $name = ($line -split '\s+')[1]
        if ($FFmpegBin -and $name -match '\.(exe|dll)$') { continue }
        Copy-Item -LiteralPath (Join-Path $vendor $name) -Destination $tools
    }
    if ($FFmpegBin) {
        $FFmpegBin = (Resolve-Path -LiteralPath $FFmpegBin).ProviderPath
        foreach ($name in 'ffmpeg.exe', 'ffprobe.exe') { Copy-Item -LiteralPath (Join-Path $FFmpegBin $name) -Destination $tools }
        Get-ChildItem -LiteralPath $FFmpegBin -File -Filter '*.dll' | Copy-Item -Destination $tools
        Copy-PackageNotices 'Custom-FFmpeg' (Split-Path $FFmpegBin)
        "Custom FFmpeg build. See Custom-FFmpeg notices for redistribution terms." | Set-Content -Encoding UTF8 -LiteralPath (Join-Path $notices 'Custom-FFmpeg.txt')
        Get-ChildItem -LiteralPath $tools -File | Sort-Object Name | ForEach-Object {
            (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant() + '  ' + $_.Name
        } | Set-Content -Encoding ASCII -LiteralPath (Join-Path $notices 'Tools.sha256')
    }
    $assets = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $win 'app/obj/project.assets.json') | ConvertFrom-Json
    $packages = @($assets.packageFolders.PSObject.Properties.Name)[0]
    foreach ($key in $assets.libraries.PSObject.Properties.Name) {
        if ($key -match 'macOS|android|linux|osx|win-x86') { continue }
        if ($key -match 'win-(x64|arm64)/' -and $Matches[1] -ne $Arch) { continue }
        Copy-PackageNotices ($key -replace '/', '-') (Join-Path $packages $key.ToLowerInvariant())
    }
    $settings = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $out 'FoxRec.runtimeconfig.json') | ConvertFrom-Json
    foreach ($framework in $settings.runtimeOptions.includedFrameworks) {
        $package = ($framework.name + ".Runtime.win-$Arch/").ToLowerInvariant() + $framework.version
        Copy-PackageNotices $framework.name (Join-Path $packages $package)
    }
    foreach ($name in 'FoxRec.exe', 'FoxRec.Capture.exe', 'FoxRec.Pixels.dll', 'tools/ffmpeg.exe', 'tools/ffprobe.exe', 'libSkiaSharp.dll', 'sherpa-onnx-c-api.dll', 'onnxruntime.dll') {
        Test-WindowsExecutable (Join-Path $out $name)
    }
    if ($Zip) { Write-PortableZip }
    if ($Installer) {
        $setupName = $packageName.Replace('.zip', '-Setup.exe')
        & (Join-Path $win 'build-installer.ps1') -MakeNSIS $MakeNSIS -Arch $Arch -Stage $stage -Output (Join-Path $release $setupName)
    }
    foreach ($item in Get-ChildItem -LiteralPath $stage) {
        $destination = Join-Path $dist $item.Name
        if (!(Test-Path -LiteralPath $destination)) {
            Move-Item -LiteralPath $item.FullName -Destination $dist
        } else {
            Get-ChildItem -LiteralPath $item.FullName | Copy-Item -Destination $destination -Recurse -Force
        }
    }
    Get-Item -LiteralPath (Join-Path $dist "FoxRec-win-$Arch/FoxRec.exe")
} finally {
    [IO.Directory]::Delete($stage, $true)
}
