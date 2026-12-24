$ErrorActionPreference = 'Stop'
$dest = "$env:RUNNER_TEMP/motion"
$app = Start-Process "$env:FOXREC_APP/FoxRec.exe" -Wait -PassThru -ArgumentList @('--verify-html',('"{0}"' -f $dest))
Get-Content "$dest/motion.txt"
if ($app.ExitCode -ne 0) { throw 'HTML check failed' }
$project = (Resolve-Path "$env:FOXREC_APP/../Demo/project.foxrec").Path
$dest = "$env:RUNNER_TEMP/motion-ui"
$app = Start-Process "$env:FOXREC_APP/FoxRec.exe" -Wait -PassThru -ArgumentList @('--verify-motion-ui',('"{0}"' -f $project),('"{0}"' -f $dest))
Get-Content "$dest/editor.txt"
if ($app.ExitCode -ne 0) { throw 'HTML element editor failed' }
