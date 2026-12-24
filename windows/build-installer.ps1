[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string] $Stage,
    [Parameter(Mandatory=$true)][string] $Output,
    [ValidateSet('x64','arm64')][string] $Arch = 'x64',
    [string] $MakeNSIS = 'makensis'
)
$ErrorActionPreference = 'Stop'
$Stage = (Resolve-Path -LiteralPath $Stage).ProviderPath
$Output = [IO.Path]::GetFullPath($Output)
$cleanup = Join-Path ([IO.Path]::GetTempPath()) ('FoxRec-' + [Guid]::NewGuid().ToString('N') + '.nsh')
$prefix = if ([IO.Path]::DirectorySeparatorChar -eq '\') { '/' } else { '-' }
if ($MakeNSIS -eq 'makensis' -and !(Get-Command makensis -ErrorAction SilentlyContinue)) {
    $candidate = [Environment]::GetFolderPath('ProgramFilesX86')
    if ($candidate) { $MakeNSIS = Join-Path $candidate 'NSIS/makensis.exe' }
}
$size = 0L
$lines = [Collections.Generic.List[string]]::new()
$dirs = [Collections.Generic.List[string]]::new()
$app = "FoxRec-win-$Arch"
$version = ([xml](Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'app/FoxRec.csproj'))).Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "Expected a numeric release version for the installer" }
foreach ($name in $app, 'Demo') {
    $folder = Join-Path $Stage $name
    $relativeRoot = if ($name -eq 'Demo') { $Stage } else { $folder }
    foreach ($file in Get-ChildItem -LiteralPath $folder -Force -Recurse) {
        $relative = $file.FullName.Substring($relativeRoot.Length + 1).Replace('/', '\').Replace('$', '$$')
        if ($file.PSIsContainer) { $dirs.Add($relative) }
        else {
            $size += $file.Length
            $lines.Add('Delete "$INSTDIR\' + $relative + '"')
        }
    }
}
$dirs.Add('Demo')
foreach ($dir in ($dirs | Sort-Object Length -Descending)) { $lines.Add('RMDir "$INSTDIR\' + $dir + '"') }
try {
    [IO.File]::WriteAllLines($cleanup, $lines, [Text.UTF8Encoding]::new($true))
    $kilobytes = [Math]::Ceiling($size / 1024)
    $temp = "$Output.partial"
    & $MakeNSIS "$($prefix)V2" "$($prefix)DSTAGE=$Stage" "$($prefix)DARCH=$Arch" "$($prefix)DVERSION=$version" "$($prefix)DOUTPUT=$temp" "$($prefix)DCLEANUP=$cleanup" "$($prefix)DSIZEKB=$kilobytes" (Join-Path $PSScriptRoot 'setup.nsi')
    if ($LASTEXITCODE -or !(Test-Path -LiteralPath $temp)) { throw 'NSIS build failed. Install NSIS 3.11 or newer.' }
    Move-Item -LiteralPath $temp -Destination $Output -Force
    $hash = (Get-FileHash -LiteralPath $Output -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText("$Output.sha256", $hash + '  ' + [IO.Path]::GetFileName($Output) + [Environment]::NewLine, [Text.Encoding]::ASCII)
    Get-Item -LiteralPath $Output
} finally {
    [IO.File]::Delete($cleanup)
}
