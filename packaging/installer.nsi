Unicode true
RequestExecutionLevel user
SetCompressor /SOLID lzma
SetDateSave off
ShowInstDetails show
ShowUninstDetails show

!define MUI_ICON "..\player\Assets\parallax.ico"
!define MUI_UNICON "${MUI_ICON}"
!include "MUI2.nsh"
!include "WinVer.nsh"
!include "x64.nsh"
!include "FileFunc.nsh"

!ifdef SMOKE
  !define PRODUCT "Parallax Player Packaging Smoke"
  !define PRODUCT_ID "ParallaxPlayer.PackagingSmoke"
!else
  !define PRODUCT "Parallax Player"
  !define PRODUCT_ID "ParallaxPlayer"
!endif
!define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\${PRODUCT_ID}"
!define SHORTCUT "$SMPROGRAMS\${PRODUCT}.lnk"
Var StaleLocation
Var ShortcutBackup
Var ShortcutTouched
Var RegistrationTouched

; Load the existing link without resolving or starting its target.
!macro ReadShortcutTarget PREFIX
Function ${PREFIX}ReadShortcutTarget
  StrCpy $0 ""
  System::Call 'ole32::CoInitialize(p 0)i.r6'
  System::Call 'ole32::CoCreateInstance(g "{00021401-0000-0000-C000-000000000046}",p 0,i 1,g "{000214F9-0000-0000-C000-000000000046}",*p .r3)i.r5'
  ${If} $5 = 0
    System::Call '$3->0(g "{0000010B-0000-0000-C000-000000000046}",*p .r4)i.r5'
    ${If} $5 = 0
      System::Call '$4->5(w "${SHORTCUT}",i 0)i.r5'
      ${If} $5 = 0
        System::Call '$3->3(w .r0,i ${NSIS_MAX_STRLEN},p 0,i 4)i.r5'
        ${If} $5 != 0
          StrCpy $0 ""
        ${EndIf}
      ${EndIf}
      System::Call '$4->2()'
    ${EndIf}
    System::Call '$3->2()'
  ${EndIf}
  ${If} $6 = 0
  ${OrIf} $6 = 1
    System::Call 'ole32::CoUninitialize()'
  ${EndIf}
FunctionEnd
!macroend
!insertmacro ReadShortcutTarget ""
!insertmacro ReadShortcutTarget "un."

Name "${PRODUCT} ${VERSION}"
OutFile "${OUTPUT}"
InstallDir "$LOCALAPPDATA\Programs\${PRODUCT}"
VIProductVersion "${VERSION}.0"
VIAddVersionKey /LANG=1033 "ProductName" "${PRODUCT}"
VIAddVersionKey /LANG=1033 "ProductVersion" "${VERSION}"
VIAddVersionKey /LANG=1033 "FileVersion" "${VERSION}.0"
VIAddVersionKey /LANG=1033 "FileDescription" "${PRODUCT} Windows x64 Installer"
VIAddVersionKey /LANG=1033 "CompanyName" "Parallax Player"
VIAddVersionKey /LANG=1033 "LegalCopyright" "Parallax Player contributors"

!define MUI_WELCOMEPAGE_TEXT "Setup installs Parallax Player and downloads its media engine from GitHub. Internet access to GitHub and NuGet is required during installation."
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

Function .onInit
  SetShellVarContext current
  SetRegView 64
  System::Call 'kernel32::CreateMutexW(p 0,i 0,w "Local\${PRODUCT_ID}.Setup")p.r1 ?e'
  Pop $2
  ${If} $2 = 183
    SetErrorLevel 4
    Quit
  ${EndIf}
  ${IfNot} ${AtLeastWin10}
  ${OrIfNot} ${IsNativeAMD64}
    MessageBox MB_ICONSTOP "Parallax Player requires Windows 10 or later on an x64 PC." /SD IDOK
    SetErrorLevel 3
    Quit
  ${EndIf}
  ; Detect malformed or foreign occupancy of this key, even with no InstallLocation.
  System::Call 'advapi32::RegOpenKeyExW(p 0x80000001,w "${UNINSTALL_KEY}",i 0,i 0x101,*p .r1)i.r2'
  ${If} $2 = 2
    Return
  ${ElseIf} $2 != 0
    MessageBox MB_ICONSTOP "Could not check the existing per-user registration." /SD IDOK
    SetErrorLevel 4
    Quit
  ${EndIf}
  System::Call 'advapi32::RegCloseKey(p r1)'
  ReadRegStr $StaleLocation HKCU "${UNINSTALL_KEY}" "InstallLocation"
  ReadRegStr $1 HKCU "${UNINSTALL_KEY}" "DisplayName"
  ReadRegStr $2 HKCU "${UNINSTALL_KEY}" "Publisher"
  ReadRegStr $3 HKCU "${UNINSTALL_KEY}" "DisplayIcon"
  ReadRegStr $4 HKCU "${UNINSTALL_KEY}" "UninstallString"
  ${If} $StaleLocation == ""
  ${OrIf} $1 != "${PRODUCT}"
  ${OrIf} $2 != "Parallax Player"
  ${OrIf} $3 != "$StaleLocation\ParallaxPlayer.exe"
  ${OrIf} $4 != '$\"$StaleLocation\Uninstall.exe$\"'
    MessageBox MB_ICONSTOP "This registration could not be identified as a Parallax Player installation." /SD IDOK
    SetErrorLevel 4
    Quit
  ${EndIf}
  ${If} ${FileExists} "$StaleLocation\Uninstall.exe"
  ${OrIf} ${FileExists} "$StaleLocation\ParallaxPlayer.exe"
    MessageBox MB_ICONSTOP "A Parallax Player executable still exists in the registered location. Uninstall the existing copy from Settings > Apps before reinstalling." /SD IDOK
    SetErrorLevel 4
    Quit
  ${EndIf}
  IfSilent stale_silent
  MessageBox MB_ICONQUESTION|MB_YESNO|MB_DEFBUTTON2 "The registered Parallax Player executables are missing. Replace the registration? Existing files in that folder will be preserved." IDYES stale_accepted
  Goto stale_declined
  stale_silent:
    ${GetParameters} $0
    ClearErrors
    ${GetOptions} $0 "/RECOVERSTALE" $1
    IfErrors stale_declined
    StrCmp $1 "" stale_accepted
  stale_declined:
    SetErrorLevel 4
    Quit
  stale_accepted:
FunctionEnd

Function RequireEmptyDirectory
  IfFileExists "$INSTDIR\*.*" 0 empty
  FindFirst $0 $1 "$INSTDIR\*.*"
  ${DoWhile} $1 != ""
    ${If} $1 != "."
    ${AndIf} $1 != ".."
      FindClose $0
      MessageBox MB_ICONSTOP "Select a new or empty installation folder." /SD IDOK
      SetErrorLevel 5
      Quit
    ${EndIf}
    FindNext $0 $1
  ${Loop}
  FindClose $0
  empty:
FunctionEnd

Section "Parallax Player"
  Call RequireEmptyDirectory
  ${If} ${FileExists} "${SHORTCUT}"
    Call ReadShortcutTarget
    ${If} $StaleLocation == ""
    ${OrIf} $0 != "$StaleLocation\ParallaxPlayer.exe"
      MessageBox MB_ICONSTOP "A Start menu shortcut with this name already exists and cannot be identified as the stale Parallax shortcut." /SD IDOK
      SetErrorLevel 5
      Quit
    ${EndIf}
    InitPluginsDir
    StrCpy $ShortcutBackup "$PLUGINSDIR\${PRODUCT}.lnk"
    ClearErrors
    CopyFiles /SILENT "${SHORTCUT}" "$PLUGINSDIR"
    IfErrors install_failed
  ${EndIf}
  SetOutPath "$INSTDIR"
  ClearErrors
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  IfErrors install_failed
  File /r "${PAYLOAD}\*"
  IfErrors install_failed
  SetOutPath "$INSTDIR"
  InitPluginsDir
  SetOutPath "$PLUGINSDIR"
  File "install-media-engine.ps1"
  DetailPrint "Downloading and verifying the x64 media engine..."
  nsExec::ExecToLog '"$WINDIR\Sysnative\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -File "$PLUGINSDIR\install-media-engine.ps1" -InstallDirectory "$INSTDIR"'
  Pop $0
  ${If} $0 != 0
    MessageBox MB_ICONSTOP "Media engine download or verification failed. Check your connection to GitHub and NuGet and run Setup again." /SD IDOK
    Goto install_failed
  ${EndIf}
  SetOutPath "$INSTDIR"
  StrCpy $ShortcutTouched "1"
  CreateShortCut "${SHORTCUT}" "$INSTDIR\ParallaxPlayer.exe"
  IfErrors install_failed
  StrCpy $RegistrationTouched "1"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayName" "${PRODUCT}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "Publisher" "Parallax Player"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayIcon" "$INSTDIR\ParallaxPlayer.exe"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "UninstallString" '$\"$INSTDIR\Uninstall.exe$\"'
  WriteRegStr HKCU "${UNINSTALL_KEY}" "QuietUninstallString" '$\"$INSTDIR\Uninstall.exe$\" /S'
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoRepair" 1
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "EstimatedSize" ${SIZE_KB}
  IfErrors install_failed
  Goto done

  install_failed:
    !include "${REMOVE_MANIFEST}"
    !include "${REMOVE_DIRECTORIES}"
    ${If} $ShortcutTouched == "1"
      Delete "${SHORTCUT}"
      ${If} $ShortcutBackup != ""
        CopyFiles /SILENT "$ShortcutBackup" "$SMPROGRAMS"
      ${EndIf}
    ${EndIf}
    ${If} $RegistrationTouched == "1"
      DeleteRegKey HKCU "${UNINSTALL_KEY}"
    ${EndIf}
    Delete "$INSTDIR\Uninstall.exe"
    SetOutPath "$TEMP"
    RMDir "$INSTDIR"
    MessageBox MB_ICONSTOP "Installation failed. Check disk space and folder permissions." /SD IDOK
    SetErrorLevel 6
    Abort
  done:
SectionEnd

Section "Uninstall"
  SetShellVarContext current
  SetRegView 64
  SetOutPath "$TEMP"
  Call un.ReadShortcutTarget
  ${If} $0 == "$INSTDIR\ParallaxPlayer.exe"
    InitPluginsDir
  SetOutPath "$PLUGINSDIR"
  File "install-media-engine.ps1"
  DetailPrint "Downloading and verifying the x64 media engine..."
  nsExec::ExecToLog '"$WINDIR\Sysnative\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -File "$PLUGINSDIR\install-media-engine.ps1" -InstallDirectory "$INSTDIR"'
  Pop $0
  ${If} $0 != 0
    MessageBox MB_ICONSTOP "Media engine download or verification failed. Check your connection to GitHub and NuGet and run Setup again." /SD IDOK
    Goto install_failed
  ${EndIf}
  SetOutPath "$INSTDIR"
  StrCpy $ShortcutTouched "1"
  ${EndIf}
  ClearErrors
  !include "${REMOVE_MANIFEST}"
  IfErrors player_in_use
  !include "${REMOVE_DIRECTORIES}"
  ClearErrors
  ${If} $ShortcutTouched == "1"
    ClearErrors
    Delete "${SHORTCUT}"
    IfErrors player_in_use
  ${EndIf}
  ReadRegStr $1 HKCU "${UNINSTALL_KEY}" "InstallLocation"
  ReadRegStr $2 HKCU "${UNINSTALL_KEY}" "DisplayName"
  ReadRegStr $3 HKCU "${UNINSTALL_KEY}" "UninstallString"
  ${If} $1 == "$INSTDIR"
  ${AndIf} $2 == "${PRODUCT}"
  ${AndIf} $3 == '$\"$INSTDIR\Uninstall.exe$\"'
    ClearErrors
    DeleteRegKey HKCU "${UNINSTALL_KEY}"
    IfErrors player_in_use
  ${EndIf}
  ClearErrors
  Delete "$INSTDIR\Uninstall.exe"
  IfErrors player_in_use
  RMDir "$INSTDIR"
  Goto done
  player_in_use:
    MessageBox MB_ICONSTOP "Close Parallax Player and retry removal of any files still in use." /SD IDOK
    SetErrorLevel 7
    Abort
  done:
SectionEnd
