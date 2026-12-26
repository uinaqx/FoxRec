# Destructive to the *test* installation, so only run in disposable hosted profiles.
[CmdletBinding()]
param([Parameter(Mandatory)][ValidateSet('x64','arm64')][string]$Arch,
    [Parameter(Mandatory)][string]$Folder)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
    [Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString() -ne $Arch) {
    throw 'A clean GitHub-hosted Windows runner of the same architecture is required.'
}
$Folder = (Resolve-Path -LiteralPath $Folder).ProviderPath
$expectedVersion = ([xml](Get-Content -Raw "$PSScriptRoot/../app/FoxRec.csproj")).Project.PropertyGroup.Version
$setup = Join-Path $Folder "FoxRec-Windows-$Arch-compact-Setup.exe"
$checksums = Get-Content -LiteralPath "$Folder/payload.sha256" -Encoding utf8
if ($checksums.Count -lt 100 -or (Get-FileHash -LiteralPath $setup).Hash -ne ((Get-Content -Raw "$setup.sha256") -split '\s+')[0]) { throw 'Incomplete installer input' }
$app = Join-Path $env:LOCALAPPDATA 'Programs/FoxRec'
$reg = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\FoxRec'
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'FoxRec.lnk'
foreach ($path in $app, $reg, 'HKCU:\Software\FoxRec', $shortcut) {
    if (Test-Path -LiteralPath $path) { throw "Refusing to touch an existing installation at $path" }
}

$report = [Collections.Generic.List[string]]::new()
$report.Add("Commit $env:GITHUB_SHA")
function Confirm-Check([string]$Message) {
    $report.Add($Message)
    Write-Host $Message
}
function Start-Setup([string]$Path) {
    $process = Start-Process -FilePath $Path -ArgumentList '/S' -PassThru -Wait
    if ($process.ExitCode) { throw "Installer failure $($process.ExitCode)" }
}
function Check-Payload {
    $info = Get-ItemProperty -LiteralPath $reg
    if ($info.DisplayVersion -ne $expectedVersion -or [IO.Path]::GetFullPath($info.InstallLocation) -ne [IO.Path]::GetFullPath($app) -or
        !(Test-Path -LiteralPath $shortcut) -or !(Test-Path -LiteralPath "$app/Uninstall.exe")) { throw 'Invalid Start menu or uninstall registration' }
    if ((Get-Item "$app/FoxRec.exe").VersionInfo.FileVersion -ne "$expectedVersion.0") { throw 'Mismatched program version' }
    foreach ($guide in '交接.md', '验收记录.md', 'Demo/说明.md', 'guide/foxrec-sound.png', 'guide/foxrec-sound-en.png') {
        if (!(Test-Path -LiteralPath (Join-Path $app $guide) -PathType Leaf)) { throw "Missing installed guide $guide" }
    }
    Confirm-Check 'PASS Chinese document names and both offline guide screenshots'
    foreach ($line in $checksums) {
        if ($line -notmatch '^([a-f0-9]{64})  ((?:Demo|FoxRec-win-[a-z0-9]+)/.+)$') { throw "Invalid file manifest entry $line" }
        $sha = $Matches[1]
        $name = $Matches[2] -replace "^FoxRec-win-$Arch/",''
        if ((Get-FileHash -LiteralPath (Join-Path $app $name)).Hash -ne $sha) { throw "Installed file mismatch $name" }
    }
    Confirm-Check "PASS $($checksums.Count) installed $Arch files match the portable ZIP and Add/Remove Programs reports $expectedVersion"
}
function Remove-TestApp {
    Start-Setup "$app/Uninstall.exe"
    for ($i=0; $i -lt 120 -and (Test-Path -LiteralPath "$app/Uninstall.exe"); $i++) { Start-Sleep -Milliseconds 250 }
    foreach ($path in "$app/Uninstall.exe","$app/FoxRec.exe","$app/tools/ffmpeg.exe",$reg,'HKCU:\Software\FoxRec',$shortcut) {
        if (Test-Path -LiteralPath $path) { throw "Setup did not remove $path" }
    }
}
if ($Arch -eq 'x64') {
    $other = Join-Path $Folder 'FoxRec-Windows-arm64-compact-Setup.exe'
    if ((Get-FileHash $other).Hash -ne ((Get-Content -Raw "$other.sha256") -split '\s+')[0]) { throw 'Broken ARM64 setup' }
    $reject = Start-Process -FilePath $other -ArgumentList '/S' -Wait -PassThru
    if ($reject.ExitCode -ne 1633 -or (Test-Path $app) -or (Test-Path $reg)) { throw 'ARM64 setup should reject x64 before writing files' }
    Confirm-Check 'PASS ARM64 installer rejected x64 before writing any files'
}
Start-Setup $setup
Check-Payload
& "$app/VerifyWindows.ps1" -IntegrityOnly
$env:FOXREC_APP = $app
& "$PSScriptRoot/CheckStudio.ps1"
Confirm-Check (Get-Content -Raw "$env:RUNNER_TEMP/studio-check/studio.txt").Trim()
Remove-TestApp
if (Test-Path -LiteralPath $app) { Get-ChildItem -Recurse -LiteralPath $app; throw 'Leftover files after clean uninstall' }
Confirm-Check 'PASS clean uninstall'
# Exercise the update our current users will actually take. Keep a full
# working copy of the old example, including linked media, outside setup.
$previous = Join-Path $env:RUNNER_TEMP "FoxRec-Windows-$Arch-0.4.0.exe"
$previousHash = if ($Arch -eq 'x64') {
    '96eeb7d207e3c8951e3632f47a6048241cdb01f322bc72113621bc24e61001b4'
} else {
    'd5aec6358c8da80eca06ebe4f01d99513afb5462de71456ae1c7294f6acbf94d'
}
curl.exe -fsSL --retry 4 --max-time 240 "https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/FoxRec-Windows-$Arch-compact-Setup.exe" -o $previous
if ($LASTEXITCODE -or (Get-FileHash -LiteralPath $previous).Hash -ne $previousHash) { throw 'Previous stable installer integrity check failed' }
Start-Setup $previous
if ((Get-ItemProperty -LiteralPath $reg).DisplayVersion -ne '0.4.0') { throw 'Missing stable installation' }
$oldFolder = Join-Path $env:RUNNER_TEMP '0.4.0 旧工程'
Copy-Item -LiteralPath "$app/Demo" -Destination $oldFolder -Recurse
$oldProject = Join-Path $oldFolder 'project.foxrec'
$oldHash = (Get-FileHash -LiteralPath $oldProject).Hash
Start-Setup $setup
Check-Payload
$converted = Join-Path $env:RUNNER_TEMP '0.4.0 兼容性.mp4'
$run = Start-Process "$app/FoxRec.exe" -PassThru -Wait -ArgumentList @('--export', ('"{0}"' -f $oldProject), ('"{0}"' -f $converted), '720', '30', 'h264', 'standard')
if ($run.ExitCode -or (Get-Item -LiteralPath $converted).Length -lt 10000) { throw 'Could not export previous stable project' }
$frames = & "$app/tools/ffprobe.exe" -v error -select_streams v:0 -count_frames -show_entries stream=nb_read_frames -of csv=p=0 $converted
if ($LASTEXITCODE -or [int]$frames -ne 205) { throw "Unexpected previous stable frame count $frames" }
& "$app/tools/ffmpeg.exe" -nostdin -v error -xerror -i $converted -map 0:v -map 0:a -f null -
if ($LASTEXITCODE -or (Get-FileHash -LiteralPath $oldProject).Hash -ne $oldHash) { throw 'Old project changed or output failed to decode' }
Remove-TestApp
Confirm-Check "PASS upgraded 0.4.0 to $expectedVersion on $Arch and decoded 205 frames plus audio from an unchanged 0.4.0 project"
if ($Arch -eq 'x64') {
    $preview = Join-Path $env:RUNNER_TEMP 'FoxRec-preview.exe'
    curl.exe --retry 3 -fsSL 'https://github.com/uinaqx/FoxRec/releases/download/windows-0.3.1-preview/FoxRec-Windows-x64-compact-Setup.exe' -o $preview
    if ($LASTEXITCODE -or (Get-FileHash $preview).Hash -ne '4eee0e1f41babc592d040ec2f65f1264853e6598768375a077d661443d831eec') { throw 'Preview installer integrity check failed' }
    Start-Setup $preview
    if ((Get-ItemProperty -LiteralPath $reg).DisplayVersion -notlike '0.3.1*') { throw 'Missing preview installation' }
    Confirm-Check 'PASS installed the public 0.3.1 preview for an in-place upgrade'
} else { Start-Setup $setup }
$project = Join-Path $app '本地工程 keep.foxrec'
Copy-Item -LiteralPath "$app/Demo/project.foxrec" -Destination $project
$sha = (Get-FileHash -LiteralPath $project).Hash
Set-Content -LiteralPath "$app/en.strings" -Value 'Test damaged file' -Encoding utf8
Start-Setup $setup
Check-Payload
if ((Get-FileHash -LiteralPath $project).Hash -ne $sha) { throw 'Upgrade damaged the test project' }
$dest = Join-Path $env:RUNNER_TEMP '本地工程 output.mp4'
$proc = Start-Process -FilePath "$app/FoxRec.exe" -PassThru -Wait -ArgumentList @('--export', ('"{0}"' -f "$app/Demo/project.foxrec"), ('"{0}"' -f $dest), '720', '30', 'h264', 'standard')
if ($proc.ExitCode -or (Get-Item -LiteralPath $dest).Length -lt 10000) { throw 'Installed application failed to export' }
& "$app/tools/ffmpeg.exe" -v error -xerror -i $dest -map 0:v -map 0:a -f null -
if ($LASTEXITCODE) { throw 'Export could not be decoded' }
Remove-TestApp
if ((Get-FileHash -LiteralPath $project).Hash -ne $sha) { throw 'Uninstall removed the test project' }
Confirm-Check 'PASS upgrade, repair, installed export with audio and user file retention'
$report | Set-Content -Encoding utf8 -LiteralPath "installed-$Arch.txt"
