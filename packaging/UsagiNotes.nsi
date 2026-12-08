Unicode true
!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "x64.nsh"
!include "FileFunc.nsh"

Name "Usagi Notes 乌萨奇便签"
OutFile "${OutputExe}"
InstallDir "$LOCALAPPDATA\Programs\Usagi Notes"
RequestExecutionLevel user
ManifestDPIAware true
SetCompressor /SOLID lzma
!define Key "Software\Microsoft\Windows\CurrentVersion\Uninstall\UsagiNotes"
Var Installing
!define MUI_ICON "..\src\UsagiNotes.App\Assets\Usagi.ico"
!define MUI_UNICON "${MUI_ICON}"
BrandingText "Usagi Notes"
VIProductVersion "1.0.0.0"
VIAddVersionKey /LANG=2052 "ProductName" "Usagi Notes"
VIAddVersionKey /LANG=2052 "FileDescription" "Usagi Notes Windows x64 安装程序"
VIAddVersionKey /LANG=2052 "FileVersion" "1.0.0"
VIAddVersionKey /LANG=2052 "LegalCopyright" "Usagi Notes"
!define MUI_PAGE_CUSTOMFUNCTION_LEAVE CheckDestination
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\UsagiNotes.exe"
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"

Function .onInit
  ${IfNot} ${RunningX64}
    MessageBox MB_ICONSTOP "此版本需要 Windows x64。" /SD IDOK
    Abort
  ${EndIf}
  SetRegView 64
  ReadRegStr $0 HKCU "${Key}" "InstallLocation"
  ${If} $0 != ""
  ${AndIf} ${FileExists} "$0\Uninstall.exe"
    MessageBox MB_ICONINFORMATION "已安装 Usagi Notes。重新安装前，请从 Windows 设置卸载已有版本。便签数据会保留。" /SD IDOK
    Abort
  ${EndIf}
FunctionEnd

Function CheckDestination
  ${GetRoot} "$INSTDIR" $2
  StrCpy $3 "$2\"
  System::Call 'kernel32::GetDriveTypeW(w r3)i.r4'
  ${If} $4 != 2
  ${AndIf} $4 != 3
  ${AndIf} $4 != 6
    MessageBox MB_ICONEXCLAMATION "请选择本机或可移动磁盘中的文件夹。" /SD IDOK
    SetErrorLevel 2
    Abort
  ${EndIf}
  ClearErrors
  FindFirst $0 $1 "$INSTDIR\*"
  ${DoUntil} ${Errors}
    ${If} $1 != "."
    ${AndIf} $1 != ".."
      FindClose $0
      MessageBox MB_ICONEXCLAMATION "请选择一个空的专用文件夹，例如 D:\Apps\Usagi Notes。" /SD IDOK
      SetErrorLevel 2
      Abort
    ${EndIf}
    FindNext $0 $1
  ${Loop}
  FindClose $0
  ClearErrors
FunctionEnd

Section "Usagi Notes"
  Call CheckDestination
  SetShellVarContext current
  StrCpy $Installing 1
  ClearErrors
  SetOutPath "$INSTDIR"
  AllowSkipFiles off
  File /r "${Payload}\*"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  IfErrors failed
  CreateShortcut "$SMPROGRAMS\Usagi Notes.lnk" "$INSTDIR\UsagiNotes.exe"
  WriteRegStr HKCU "${Key}" "DisplayName" "Usagi Notes 乌萨奇便签"
  WriteRegStr HKCU "${Key}" "DisplayVersion" "1.0.0"
  WriteRegStr HKCU "${Key}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${Key}" "DisplayIcon" "$INSTDIR\UsagiNotes.exe"
  WriteRegStr HKCU "${Key}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegDWORD HKCU "${Key}" "NoModify" 1
  WriteRegDWORD HKCU "${Key}" "NoRepair" 1
  IfErrors failed
  StrCpy $Installing 0
  Goto done
failed:
  SetErrorLevel 4
  Abort "安装未完成，请检查文件夹权限及磁盘空间。"
done:
SectionEnd

Function .onInstFailed
  ${If} $Installing == 1
    Delete "$INSTDIR\UsagiNotes.exe"
    !include "${RemovalList}"
    Delete "$INSTDIR\Uninstall.exe"
    RMDir "$INSTDIR"
    Delete "$SMPROGRAMS\Usagi Notes.lnk"
    DeleteRegKey HKCU "${Key}"
  ${EndIf}
FunctionEnd

Section "Uninstall"
  SetRegView 64
  SetShellVarContext current
  ReadRegStr $0 HKCU "${Key}" "InstallLocation"
  GetFullPathName $1 "$INSTDIR"
  ${If} $0 != $1
    MessageBox MB_ICONSTOP "此目录与登记的安装位置不一致。" /SD IDOK
    SetErrorLevel 5
    Abort
  ${EndIf}
  ; Check the app is closed before removing the desktop runtime files.
  ClearErrors
  Delete "$INSTDIR\UsagiNotes.exe"
  ${If} ${Errors}
    MessageBox MB_ICONEXCLAMATION "请先从托盘菜单退出 Usagi Notes，再重试卸载。" /SD IDOK
    SetErrorLevel 3
    Abort
  ${EndIf}
  !include "${RemovalList}"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
  ReadRegStr $0 HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "UsagiNotes"
  ${If} $0 == '"$INSTDIR\UsagiNotes.exe" --tray'
    DeleteRegValue HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "UsagiNotes"
  ${EndIf}
  Delete "$SMPROGRAMS\Usagi Notes.lnk"
  DeleteRegKey HKCU "${Key}"
SectionEnd
