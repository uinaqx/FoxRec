$ErrorActionPreference = 'Stop'
if ($env:RUNNER_ARCH -eq 'arm64') {
  & "$env:FOXREC_APP/VerifyWindows.ps1" -CaptureOnly -Capture window -Output "$env:RUNNER_TEMP/window-check"
  & ./windows/qa/ChartDesktop.cmd
  if ($LASTEXITCODE) { throw "Isolated desktop verification failed ($LASTEXITCODE)" }
} else {
  & "$env:FOXREC_APP/VerifyWindows.ps1" -CaptureOnly -Capture gdi,gdi-hevc,wgc,window -Output "$env:RUNNER_TEMP/chart"
}
