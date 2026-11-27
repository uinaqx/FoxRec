@echo off
setlocal
for /f "usebackq delims=" %%I in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "vs=%%I"
if not defined vs exit /b 2
call "%vs%\VC\Auxiliary\Build\vcvars64.bat" >nul || exit /b 1
if not exist "%~dp0out" mkdir "%~dp0out"
pushd "%~dp0out"
cl /nologo /std:c++20 /EHsc /O2 /MT /utf-8 /DUNICODE /D_UNICODE ..\capture.cpp ..\tracks.cpp /Fe:FoxRec.Capture.exe /link windowsapp.lib d3d11.lib dwmapi.lib mfplat.lib mf.lib mfreadwrite.lib mfuuid.lib ole32.lib user32.lib
set "result=%errorlevel%"
popd
exit /b %result%