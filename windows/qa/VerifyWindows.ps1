[CmdletBinding()]
param(
    [string] $AppFolder = $PSScriptRoot,
    [string] $Output,
    [string] $CameraReference,
    [ValidateSet('wgc','window','window-1080-60','window-1080-source-60','window-1080-source-half-60','window-4k-source-half-60','gdi','gdi-hevc','gdi-source-60','gdi-source-hevc','gdi-source-half-60','gdi-1080','gdi-1080-hevc')]
    [string[]] $Capture = @(),
    [switch] $CaptureOnly,
    [switch] $IntegrityOnly
)

# Run in an interactive Windows session. Use a new directory for each check.
# No desktop capture is made unless -Capture was explicitly supplied.
$ErrorActionPreference = 'Stop'
$AppFolder = (Resolve-Path -LiteralPath $AppFolder).ProviderPath
$exe = Join-Path $AppFolder 'FoxRec.exe'
$manifest = Join-Path $AppFolder 'notices/Tools.sha256'
$demo = Join-Path $AppFolder 'Demo'
if (!(Test-Path -LiteralPath (Join-Path $demo 'project.foxrec'))) {
    $demo = Join-Path (Split-Path -Parent $AppFolder) 'Demo'
}
foreach ($path in $exe, (Join-Path $AppFolder 'FoxRec.Capture.exe'), (Join-Path $AppFolder 'FoxRec.Pixels.dll'), $manifest,
        (Join-Path $demo 'project.foxrec'), (Join-Path $demo 'project.dogscwin')) {
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing $path. Set -AppFolder to the directory containing FoxRec.exe." }
}
if ($CaptureOnly -and !$Capture.Count) { throw 'Choose one or more -Capture modes.' }
if ($IntegrityOnly -and ($CaptureOnly -or $Capture.Count)) { throw 'Choose either -IntegrityOnly or -Capture.' }
$count = 0
foreach ($line in Get-Content -LiteralPath $manifest) {
    if ($line -notmatch '^([0-9a-f]{64})  ([\w.-]+)$') { throw "Unexpected checksum entry $line" }
    $expected = $Matches[1]
    $tool = Join-Path $AppFolder ('tools/' + $Matches[2])
    if ((Get-FileHash -LiteralPath $tool -Algorithm SHA256).Hash -ne $expected) { throw "SHA256 mismatch for $tool" }
    $count++
}
if (!$count) { throw 'Empty tools manifest.' }
Write-Host "PASS $count tool and model checksums"
if ($IntegrityOnly) { return }
if (!$Output) { $Output = Join-Path ([IO.Path]::GetTempPath()) ('FoxRec-QA-' + [guid]::NewGuid().ToString('N')) }
if (Test-Path -LiteralPath $Output) { throw "Choose an unused output directory. Already exists at $Output" }
$Output = (New-Item -ItemType Directory -Path $Output).FullName
Write-Host "Saving reports to $Output"
$failures = [Collections.Generic.List[string]]::new()
function Invoke-FoxRecCheck([string] $Name, [string[]] $Command, [string] $Report) {
    Write-Host "Checking $Name"
    $arguments = @($Command | ForEach-Object { '"' + $_ + '"' })
    $process = Start-Process -FilePath $exe -ArgumentList $arguments -PassThru -Wait -WorkingDirectory $AppFolder
    $exists = Test-Path -LiteralPath $Report -PathType Leaf
    if ($exists -and $Report.EndsWith('.txt')) { Get-Content -LiteralPath $Report -Encoding UTF8 }
    if ($process.ExitCode -ne 0 -or !$exists -or (Get-Item -LiteralPath $Report).Length -eq 0) {
        $failures.Add("$Name (exit $($process.ExitCode))")
    } else { Write-Host "PASS $Name" }
}
if (!$CaptureOnly) {
    $path = Join-Path $Output 'media'
    Invoke-FoxRecCheck 'Media' @('--verify', $demo, $path, '0.175') (Join-Path $path 'verification.txt')
    $path = Join-Path $Output 'editing'
    $editingArgs = @('--verify-workflow', $demo, $path)
    if ($CameraReference) { $editingArgs += (Resolve-Path -LiteralPath $CameraReference).ProviderPath }
    Invoke-FoxRecCheck 'Editing and offline speech' $editingArgs (Join-Path $path 'workflow.txt')
    $path = Join-Path $Output 'ui'
    Invoke-FoxRecCheck 'Editor controls' @('--verify-ui', (Join-Path $demo 'project.dogscwin'), $path) (Join-Path $path 'editor.txt')
    $path = Join-Path $Output 'Example.mp4'
    Invoke-FoxRecCheck 'Sample project export' @('--export', (Join-Path $demo 'project.foxrec'), $path, '1080', '30', 'h264', 'maximum') $path
}
foreach ($mode in ($Capture | Select-Object -Unique)) {
    Write-Host 'Keep the color chart visible. The test uses no microphone, camera or system audio.'
    $path = Join-Path $Output $mode
    Invoke-FoxRecCheck $mode @('--verify-capture', $mode, $path) (Join-Path $path 'test.txt')
}
if ($failures.Count) { throw ("Failed in $Output -- " + ($failures -join ', ')) }
Write-Host "All requested checks passed in $Output"
