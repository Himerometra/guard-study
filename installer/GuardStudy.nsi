; UTF-8 NSIS 3 Unicode installer. Build with scripts/build_cross.py.
Unicode true
!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "FileFunc.nsh"
!include "x64.nsh"

!ifndef PAYLOAD_DIR
  !error "PAYLOAD_DIR must point to a compiled release directory."
!endif
!ifndef OUTPUT_FILE
  !error "OUTPUT_FILE is required."
!endif
!ifndef UNINSTALL_INCLUDE
  !error "UNINSTALL_INCLUDE is required."
!endif
!ifndef PRODUCT_VERSION
  !define PRODUCT_VERSION "1.0.0"
!endif

Name "卫戍补课"
OutFile "${OUTPUT_FILE}"
InstallDir "G:\guard-study"
RequestExecutionLevel user
SetCompressor /SOLID lzma
SetCompressorDictSize 32
ShowInstDetails show
ShowUninstDetails show
BrandingText "卫戍补课 · 离线词库版"
VIProductVersion "${PRODUCT_VERSION}.0"
VIAddVersionKey /LANG=2052 "ProductName" "卫戍补课"
VIAddVersionKey /LANG=2052 "FileDescription" "卫戍补课安装程序"
VIAddVersionKey /LANG=2052 "FileVersion" "${PRODUCT_VERSION}"
VIAddVersionKey /LANG=2052 "ProductVersion" "${PRODUCT_VERSION}"
VIAddVersionKey /LANG=2052 "LegalCopyright" "Guard Study contributors"

!define MUI_ABORTWARNING
!define MUI_DIRECTORYPAGE_TEXT_TOP "选择非 C 盘中的安装目录，然后点击“安装”。程序包含离线四级、六级、考研和雅思词库，安装完成后即可启动。升级会保留此目录下 data 文件夹中的学习进度、导入词库和校准设置。"
!define MUI_DIRECTORYPAGE_TEXT_DESTINATION "安装目录（请选择非 C 盘）"
!define MUI_PAGE_CUSTOMFUNCTION_LEAVE ValidateDestination
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\卫戍补课.exe"
!define MUI_FINISHPAGE_RUN_TEXT "启动卫戍补课"
!define MUI_FINISHPAGE_TEXT "安装完成。可从桌面快捷方式启动。所有词库均可离线使用；学习记录保存在安装目录的 data 文件夹内。"
!insertmacro MUI_PAGE_FINISH
!define MUI_UNCONFIRMPAGE_TEXT_TOP "将移除卫戍补课的程序文件和快捷方式。data 文件夹中的学习进度、导入词库及校准设置会保留，便于以后重新安装。请先关闭正在运行的卫戍补课。"
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"

Var Candidate
Var CandidateOK
Var CandidateCreated

Function CheckSystem
  ${IfNot} ${RunningX64}
    MessageBox MB_ICONSTOP "此版本需要 64 位 Windows 10（1903 或更新版本）或 Windows 11。" /SD IDOK
    SetErrorLevel 2
    Abort
  ${EndIf}
  SetRegView 64
  ReadRegStr $0 HKLM "SOFTWARE\Microsoft\Windows NT\CurrentVersion" "CurrentBuildNumber"
  ${If} $0 < 18362
    MessageBox MB_ICONSTOP "此版本需要 Windows 10 1903 或更新版本。请更新 Windows 后再运行安装程序。" /SD IDOK
    SetErrorLevel 2
    Abort
  ${EndIf}
  ReadRegDWORD $0 HKLM "SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full" "Release"
  ${If} $0 < 528040
    SetRegView 32
    ReadRegDWORD $0 HKLM "SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full" "Release"
    SetRegView 64
  ${EndIf}
  ${If} $0 < 528040
    MessageBox MB_ICONSTOP "需要 Microsoft .NET Framework 4.8 或更新版本。Windows 11 已包含该组件。请先从微软官方下载并安装，再重新运行本安装程序：$\r$\nhttps://dotnet.microsoft.com/download/dotnet-framework/net48" /SD IDOK
    SetErrorLevel 2
    Abort
  ${EndIf}
FunctionEnd

; Try a local, non-C drive without leaving a probe directory behind.
Function ProbeCandidate
  StrCpy $CandidateOK 0
  StrCpy $CandidateCreated 0
  StrCpy $1 $Candidate 1 2
  ${If} $1 != "\"
    Return
  ${EndIf}
  GetFullPathName $Candidate "$Candidate"
  ${GetRoot} "$Candidate" $0
  ${If} $0 == "C:"
    Return
  ${EndIf}
  StrCpy $1 $0 1 1
  ${If} $1 != ":"
    Return
  ${EndIf}
  System::Call 'kernel32::GetDriveTypeW(w "$0\") i .r1'
  ${If} $1 != 3
    Return
  ${EndIf}
  ${If} $Candidate == "$0\"
    Return
  ${EndIf}
  ${If} $Candidate == "$0"
    Return
  ${EndIf}
  IfFileExists "$Candidate\*.*" candidate_exists
    StrCpy $CandidateCreated 1
  candidate_exists:
  ClearErrors
  CreateDirectory "$Candidate"
  FileOpen $2 "$Candidate\.guardstudy-install-probe-$HWNDPARENT.tmp" w
  ${IfNot} ${Errors}
    FileWrite $2 "GuardStudy installer write probe"
    FileClose $2
    Delete "$Candidate\.guardstudy-install-probe-$HWNDPARENT.tmp"
    StrCpy $CandidateOK 1
  ${EndIf}
  ${If} $CandidateCreated == 1
    RMDir "$Candidate"
  ${EndIf}
FunctionEnd

Function .onInit
  SetShellVarContext current
  Call CheckSystem
  ; NSIS strips /D= from $CMDLINE. Read the original Windows command line.
  ; A caller's explicit destination takes precedence over registry/default drives.
  System::Call 'kernel32::GetCommandLineW() w .r3'
  ClearErrors
  ${GetOptionsS} "$3" "/D=" $Candidate
  ${IfNot} ${Errors}
    StrCpy $INSTDIR $Candidate
    Call ValidateDestination
    Return
  ${EndIf}
  ReadRegStr $Candidate HKCU "Software\GuardStudy" "InstallDir"
  ${If} $Candidate != ""
    Call ProbeCandidate
    ${If} $CandidateOK == 1
      StrCpy $INSTDIR $Candidate
      Return
    ${EndIf}
  ${EndIf}
  StrCpy $R0 "GDEFHIJKLMNOPQRSTUVWXYZAB"
  StrCpy $R1 0
  drive_loop:
    StrCpy $R2 $R0 1 $R1
    ${If} $R2 == ""
      MessageBox MB_ICONSTOP "没有找到可写入的非 C 盘固定磁盘。请准备 D、E、G 等非 C 盘目录后重新运行。" /SD IDOK
      SetErrorLevel 2
      Abort
    ${EndIf}
    StrCpy $Candidate "$R2:\guard-study"
    Call ProbeCandidate
    ${If} $CandidateOK == 1
      StrCpy $INSTDIR $Candidate
      Return
    ${EndIf}
    IntOp $R1 $R1 + 1
    Goto drive_loop
FunctionEnd

Function ValidateDestination
  StrCpy $Candidate $INSTDIR
  Call ProbeCandidate
  ${If} $CandidateOK != 1
    MessageBox MB_ICONSTOP "请选择可写入的非 C 盘固定磁盘目录，例如 G:\guard-study。不能直接选择磁盘根目录。" /SD IDOK
    SetErrorLevel 2
    Abort
  ${EndIf}
  StrCpy $INSTDIR $Candidate
  IfFileExists "$INSTDIR\data\instance.lock" 0 destination_ready
    System::Call 'kernel32::CreateFileW(w "$INSTDIR\data\instance.lock", i 0x80000000, i 0, p 0, i 3, i 0x80, p 0) p .r0'
    ${If} $0 == -1
    ${OrIf} $0 == 4294967295
      MessageBox MB_ICONEXCLAMATION "卫戍补课正在运行，或其数据目录当前不可用。请关闭程序后再点击安装。" /SD IDOK
      SetErrorLevel 2
      Abort
    ${EndIf}
    System::Call 'kernel32::CloseHandle(p r0)'
  destination_ready:
FunctionEnd

Section "卫戍补课" MainSection
  SetShellVarContext current
  SetRegView 64
  ; Also enforce validation when NSIS is invoked with /S.
  Call ValidateDestination
  SetOutPath "$INSTDIR"
  ; Build staging never contains data or data-test. File copies only app payload.
  File /r "${PAYLOAD_DIR}/*"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  CreateShortcut "$DESKTOP\卫戍补课.lnk" "$INSTDIR\卫戍补课.exe" "" "$INSTDIR\卫戍补课.exe" 0
  CreateDirectory "$SMPROGRAMS\卫戍补课"
  CreateShortcut "$SMPROGRAMS\卫戍补课\卫戍补课.lnk" "$INSTDIR\卫戍补课.exe"
  CreateShortcut "$SMPROGRAMS\卫戍补课\卸载卫戍补课.lnk" "$INSTDIR\Uninstall.exe"
  WriteRegStr HKCU "Software\GuardStudy" "InstallDir" "$INSTDIR"
  WriteRegStr HKCU "Software\GuardStudy" "Version" "${PRODUCT_VERSION}"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\GuardStudy" "DisplayName" "卫戍补课"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\GuardStudy" "DisplayVersion" "${PRODUCT_VERSION}"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\GuardStudy" "DisplayIcon" "$INSTDIR\卫戍补课.exe"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\GuardStudy" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\GuardStudy" "UninstallString" '$\"$INSTDIR\Uninstall.exe$\"'
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\GuardStudy" "NoModify" 1
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\GuardStudy" "NoRepair" 1
SectionEnd

Function un.onInit
  SetShellVarContext current
  SetRegView 64
  IfFileExists "$INSTDIR\data\instance.lock" 0 uninstall_ready
    System::Call 'kernel32::CreateFileW(w "$INSTDIR\data\instance.lock", i 0x80000000, i 0, p 0, i 3, i 0x80, p 0) p .r0'
    ${If} $0 == -1
    ${OrIf} $0 == 4294967295
      MessageBox MB_ICONEXCLAMATION "请先关闭卫戍补课，再运行卸载。" /SD IDOK
      SetErrorLevel 2
      Abort
    ${EndIf}
    System::Call 'kernel32::CloseHandle(p r0)'
  uninstall_ready:
FunctionEnd

Section "Uninstall"
  SetShellVarContext current
  SetRegView 64
  ; Generated delete list contains only files shipped in this release.
  !include "${UNINSTALL_INCLUDE}"
  Delete "$INSTDIR\Uninstall.exe"
  ReadRegStr $0 HKCU "Software\GuardStudy" "InstallDir"
  ${If} $0 == $INSTDIR
    Delete "$DESKTOP\卫戍补课.lnk"
    Delete "$SMPROGRAMS\卫戍补课\卫戍补课.lnk"
    Delete "$SMPROGRAMS\卫戍补课\卸载卫戍补课.lnk"
    RMDir "$SMPROGRAMS\卫戍补课"
    DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\GuardStudy"
    DeleteRegKey HKCU "Software\GuardStudy"
  ${EndIf}
  ; Plain RMDir removes only an empty folder. User data is never recursively removed.
  RMDir "$INSTDIR"
SectionEnd
