@echo off
setlocal
for /f "usebackq delims=" %%I in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "vs=%%I"
if not defined vs exit /b 2
call "%vs%\VC\Auxiliary\Build\vcvars64.bat" >nul || exit /b 1
link /nologo /subsystem:console /out:"%~3" "%~1" "%~2\swiftrt.obj" /libpath:"%~2" msvcrt.lib