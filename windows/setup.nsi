; Compiled from build.ps1 against a new, verified staging directory.
Target amd64-unicode
Unicode true
ManifestDPIAware true
RequestExecutionLevel user
SetCompressor /SOLID lzma
SetCompressorDictSize 16
SetDatablockOptimize on
Name "FoxRec"
OutFile "${OUTPUT}"
InstallDir "$LOCALAPPDATA\Programs\FoxRec"
InstallDirRegKey HKCU "Software\FoxRec" "InstallDir"
ShowInstDetails nevershow
ShowUninstDetails nevershow
VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "FoxRec"
VIAddVersionKey "FileVersion" "${VERSION}.0"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "FileDescription" "FoxRec for Windows"
VIAddVersionKey "LegalCopyright" "FoxRec contributors. Adapted from DogSC under the MIT license."
!include "MUI2.nsh"
!include "LogicLib.nsh"
!define MUI_ICON "app\FoxRec.ico"
!define MUI_UNICON "app\FoxRec.ico"
!define MUI_ABORTWARNING
!define MUI_FINISHPAGE_RUN "$INSTDIR\FoxRec.exe"
!define MUI_FINISHPAGE_RUN_NOTCHECKED
!define MUI_COMPONENTSPAGE_SMALLDESC
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_LICENSE "..\LICENSE"
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_UNPAGE_FINISH
!insertmacro MUI_LANGUAGE "SimpChinese"
!insertmacro MUI_LANGUAGE "English"

LangString App ${LANG_SIMPCHINESE} "FoxRec 录屏与剪辑"
LangString App ${LANG_ENGLISH} "FoxRec recorder and editor"
LangString AppInfo ${LANG_SIMPCHINESE} "安装到当前账户的本地应用目录。包括运行库、离线字幕和配音模型、示例工程以及开始菜单快捷方式。"
LangString AppInfo ${LANG_ENGLISH} "Installs the desktop app, runtime, offline speech models, example and Start menu shortcut for the current user."
LangString Shortcut ${LANG_SIMPCHINESE} "桌面快捷方式"
LangString Shortcut ${LANG_ENGLISH} "Desktop shortcut"
LangString ShortcutInfo ${LANG_SIMPCHINESE} "在当前用户的桌面上放置 FoxRec 快捷方式。"
LangString ShortcutInfo ${LANG_ENGLISH} "Add a shortcut to your desktop."
LangString Projects ${LANG_SIMPCHINESE} "关联 FoxRec 工程文件"
LangString Projects ${LANG_ENGLISH} "Register FoxRec project files"
LangString ProjectsInfo ${LANG_SIMPCHINESE} "为 .foxrec 和 .dogscwin 注册打开方式。保留已有的默认程序。"
LangString ProjectsInfo ${LANG_ENGLISH} "Offer FoxRec for .foxrec and .dogscwin files. Keep existing defaults."
!define UNINSTALL "Software\Microsoft\Windows\CurrentVersion\Uninstall\FoxRec"
!define CLASS "FoxRec.Project"

!if "${ARCH}" == "arm64"
; Windows 11 on Arm runs the small AMD64 NSIS stub. The installed .NET,
; capture and media binaries are all native ARM64.
Function .onInit
  System::Call 'kernel32::IsWow64Process2(p -1, *i .r0, *i .r1) i.r2'
  IntOp $1 $1 & 0xFFFF
  ${If} $2 == 0
  ${OrIf} $1 != 0xAA64
    MessageBox MB_OK|MB_ICONSTOP "This build needs Windows 11 on Arm. For an Intel or AMD PC, use the x64 installer." /SD IDOK
    SetErrorLevel 1633
    Quit
  ${EndIf}
FunctionEnd
!endif

Section "$(App)" Main
  SectionIn RO
  SetShellVarContext current
  SetRegView 64
  SetOutPath "$INSTDIR"
  File /r "${STAGE}\FoxRec-win-${ARCH}\*"
  SetOutPath "$INSTDIR\Demo"
  File /r "${STAGE}\Demo\*"
  SetOutPath "$INSTDIR"
  CreateShortcut "$SMPROGRAMS\FoxRec.lnk" "$INSTDIR\FoxRec.exe"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  WriteRegStr HKCU "Software\FoxRec" "InstallDir" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTALL}" "DisplayName" "FoxRec"
  WriteRegStr HKCU "${UNINSTALL}" "DisplayIcon" "$INSTDIR\FoxRec.exe"
  WriteRegStr HKCU "${UNINSTALL}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${UNINSTALL}" "Publisher" "FoxRec"
  WriteRegStr HKCU "${UNINSTALL}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTALL}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${UNINSTALL}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "${UNINSTALL}" "NoRepair" 1
  WriteRegDWORD HKCU "${UNINSTALL}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINSTALL}" "EstimatedSize" ${SIZEKB}
SectionEnd

Section /o "$(Shortcut)" Desktop
  CreateShortcut "$DESKTOP\FoxRec.lnk" "$INSTDIR\FoxRec.exe"
  WriteRegDWORD HKCU "Software\FoxRec" "DesktopLink" 1
SectionEnd

Section /o "$(Projects)" Link
  WriteRegStr HKCU "Software\Classes\${CLASS}" "" "FoxRec Project"
  WriteRegStr HKCU "Software\Classes\${CLASS}\DefaultIcon" "" "$INSTDIR\FoxRec.exe,0"
  WriteRegStr HKCU "Software\Classes\${CLASS}\shell\open\command" "" '"$INSTDIR\FoxRec.exe" "%1"'
  !macro RegisterProject EXT
    ReadRegStr $0 HKCU "Software\Classes\${EXT}" ""
    ${If} $0 == ""
      ReadRegStr $0 HKCR "${EXT}" ""
      ${If} $0 == ""
        WriteRegStr HKCU "Software\Classes\${EXT}" "" "${CLASS}"
      ${EndIf}
    ${EndIf}
    WriteRegStr HKCU "Software\Classes\${EXT}\OpenWithProgids" "${CLASS}" ""
  !macroend
  !insertmacro RegisterProject ".foxrec"
  !insertmacro RegisterProject ".dogscwin"
  WriteRegDWORD HKCU "Software\FoxRec" "OpenWith" 1
  System::Call 'shell32::SHChangeNotify(i 0x8000000, i 0, p 0, p 0)'
SectionEnd

!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
  !insertmacro MUI_DESCRIPTION_TEXT ${Main} "$(AppInfo)"
  !insertmacro MUI_DESCRIPTION_TEXT ${Desktop} "$(ShortcutInfo)"
  !insertmacro MUI_DESCRIPTION_TEXT ${Link} "$(ProjectsInfo)"
!insertmacro MUI_FUNCTION_DESCRIPTION_END

Section "Uninstall"
  SetShellVarContext current
  SetRegView 64
  Delete "$SMPROGRAMS\FoxRec.lnk"
  ReadRegDWORD $0 HKCU "Software\FoxRec" "DesktopLink"
  ${If} $0 == 1
    Delete "$DESKTOP\FoxRec.lnk"
  ${EndIf}
  ReadRegDWORD $0 HKCU "Software\FoxRec" "OpenWith"
  ${If} $0 == 1
    !macro UnregisterProject EXT
      ReadRegStr $0 HKCU "Software\Classes\${EXT}" ""
      ${If} $0 == "${CLASS}"
        DeleteRegValue HKCU "Software\Classes\${EXT}" ""
      ${EndIf}
      DeleteRegValue HKCU "Software\Classes\${EXT}\OpenWithProgids" "${CLASS}"
      DeleteRegKey /ifempty HKCU "Software\Classes\${EXT}\OpenWithProgids"
      DeleteRegKey /ifempty HKCU "Software\Classes\${EXT}"
    !macroend
    !insertmacro UnregisterProject ".foxrec"
    !insertmacro UnregisterProject ".dogscwin"
    DeleteRegKey HKCU "Software\Classes\${CLASS}"
    System::Call 'shell32::SHChangeNotify(i 0x8000000, i 0, p 0, p 0)'
  ${EndIf}
  DeleteRegKey HKCU "${UNINSTALL}"
  DeleteRegKey HKCU "Software\FoxRec"
  ; Exact file list only. Preserve user recordings, preferences and any other files.
  !include "${CLEANUP}"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
SectionEnd
