@echo off
setlocal
if not "%GITHUB_ACTIONS%"=="true" exit /b 2
if not "%RUNNER_ENVIRONMENT%"=="github-hosted" exit /b 2
for /f "usebackq delims=" %%I in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.ARM64 -property installationPath`) do set "vs=%%I"
if not defined vs exit /b 2
call "%vs%\VC\Auxiliary\Build\vcvarsamd64_arm64.bat" >nul || exit /b 1
pushd "%RUNNER_TEMP%" || exit /b 1
cl /nologo /std:c++20 /EHsc /O2 /MT /utf-8 /DUNICODE /D_UNICODE "%~dp0ChartDesktop.cpp" /link user32.lib || exit /b 1
ChartDesktop.exe "%FOXREC_APP%" "%RUNNER_TEMP%\chart"
set "result=%errorlevel%"
popd
exit /b %result%
