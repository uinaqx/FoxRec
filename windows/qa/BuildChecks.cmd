@echo off
setlocal
set "tools=vcvars64.bat"
set "component=Microsoft.VisualStudio.Component.VC.Tools.x86.x64"
if /i "%~1"=="arm64" (
    set "tools=vcvarsamd64_arm64.bat"
    set "component=Microsoft.VisualStudio.Component.VC.Tools.ARM64"
)
for /f "usebackq delims=" %%I in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires %component% -property installationPath`) do set "vs=%%I"
if not defined vs exit /b 2
call "%vs%\VC\Auxiliary\Build\%tools%" >nul || exit /b 1
if /i "%~2"=="moving-only" (
    cl /nologo /std:c++20 /EHsc /O2 /MT /utf-8 /DUNICODE /D_UNICODE "%~dp0DynamicCapture.cpp" /link user32.lib gdi32.lib winmm.lib psapi.lib dwmapi.lib d3d11.lib dxgi.lib || exit /b 1
    exit /b 0
)
cl /nologo /std:c++20 /EHsc /O2 /MT /utf-8 /DUNICODE /D_UNICODE "%~dp0Gpu420Tests.cpp" /link windowsapp.lib d3d11.lib ole32.lib oleaut32.lib || exit /b 1
for %%T in (LongCapture AudioClockTests FrameLayoutTests RawStreamTests ChartDesktop DynamicCapture) do (
    cl /nologo /std:c++20 /EHsc /O2 /MT /utf-8 /DUNICODE /D_UNICODE "%~dp0%%T.cpp" /link user32.lib gdi32.lib winmm.lib psapi.lib dwmapi.lib d3d11.lib dxgi.lib || exit /b 1
)
cl /nologo /std:c++20 /EHsc /O2 /MT /utf-8 /DUNICODE /D_UNICODE "%~dp0CadenceTests.cpp" /link windowsapp.lib d3d11.lib mfplat.lib mf.lib mfreadwrite.lib mfuuid.lib ole32.lib oleaut32.lib user32.lib gdi32.lib || exit /b 1
if /i "%FOXREC_TEST_OBSERVER%"=="true" (
    cl /nologo /std:c++20 /EHsc /O2 /MT /utf-8 /DUNICODE /D_UNICODE "%~dp0ObserveWindow.cpp" /link windowsapp.lib d3d11.lib ole32.lib user32.lib || exit /b 1
)
