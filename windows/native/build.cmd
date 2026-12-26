@echo off
setlocal
set "tools=vcvars64.bat"
set "component=Microsoft.VisualStudio.Component.VC.Tools.x86.x64"
set "output=%~dp0out"
if /i "%~1"=="arm64" (
    set "tools=vcvarsamd64_arm64.bat"
    set "component=Microsoft.VisualStudio.Component.VC.Tools.ARM64"
    set "output=%~dp0out\arm64"
)
for /f "usebackq delims=" %%I in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires %component% -property installationPath`) do set "vs=%%I"
if not defined vs exit /b 2
call "%vs%\VC\Auxiliary\Build\%tools%" >nul || exit /b 1
if not exist "%output%" mkdir "%output%"
pushd "%output%" || exit /b 1
cl /nologo /std:c++20 /EHsc /O2 /MT /LD /utf-8 "%~dp0pixels.cpp" /Fe:FoxRec.Pixels.dll
if errorlevel 1 (
    popd
    exit /b 1
)
cl /nologo /std:c++20 /EHsc /O2 /MT /utf-8 /DUNICODE /D_UNICODE "%~dp0capture.cpp" "%~dp0tracks.cpp" /Fe:FoxRec.Capture.exe /link windowsapp.lib d3d11.lib dwmapi.lib mfplat.lib mf.lib mfreadwrite.lib mfuuid.lib ole32.lib user32.lib gdi32.lib oleaut32.lib propsys.lib avrt.lib
set "result=%errorlevel%"
popd
exit /b %result%
