Unicode true
RequestExecutionLevel user
!include "x64.nsh"
!include "LogicLib.nsh"
!include "FileFunc.nsh"
!include "MUI2.nsh"
Name "Aurora Music"
Caption "$(STR_CAPTION)"
UninstallCaption "$(STR_UNINSTALL_CAPTION)"
BrandingText "Aurora Music   /   ${VERSION}"
ManifestDPIAware true
SetFont "Segoe UI" 9
OutFile "${OUTPUT}"
!define MUI_ICON "${ICONFILE}"
!define MUI_UNICON "${ICONFILE}"
!define MUI_LANGDLL_ALLLANGUAGES
VIProductVersion "${VERSION}.0"
InstallDir "$LOCALAPPDATA\Programs\Aurora Music"
!define REGKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\AuroraMusicWindows"
InstallDirRegKey HKCU "${REGKEY}" "InstallLocation"
SetCompressor /SOLID lzma
SetCompressorDictSize 64
ShowInstDetails nevershow
ShowUninstDetails nevershow

; The install ships no launcher exe in its root; shortcuts launch the WinUI 3 host directly.
!define MUI_BGCOLOR "FAFAFF"
!define MUI_TEXTCOLOR "192542"
!define MUI_HEADERIMAGE
!define MUI_HEADERIMAGE_RIGHT
!define MUI_HEADERIMAGE_BITMAP "${__FILEDIR__}\header.bmp"
!define MUI_WELCOMEFINISHPAGE_BITMAP "${__FILEDIR__}\studio.bmp"
!define MUI_WELCOMEPAGE_TITLE "$(STR_WELCOME_TITLE)"
!define MUI_WELCOMEPAGE_TEXT "$(STR_WELCOME_TEXT)"
!insertmacro MUI_PAGE_WELCOME
!define MUI_PAGE_HEADER_TEXT "$(STR_DIR_HEADER)"
!define MUI_PAGE_HEADER_SUBTEXT "$(STR_DIR_SUB)"
!define MUI_DIRECTORYPAGE_TEXT_TOP "$(STR_DIR_TOP)"
!insertmacro MUI_PAGE_DIRECTORY
!define MUI_PAGE_HEADER_TEXT "$(STR_INST_HEADER)"
!define MUI_PAGE_HEADER_SUBTEXT "$(STR_INST_SUB)"
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_TITLE "$(STR_FINISH_TITLE)"
!define MUI_FINISHPAGE_TEXT "$(STR_FINISH_TEXT)"
!define MUI_FINISHPAGE_RUN "$INSTDIR\winui\AuroraWinUI.exe"
!define MUI_FINISHPAGE_RUN_TEXT "$(STR_FINISH_RUN)"
!define MUI_FINISHPAGE_RUN_PARAMETERS ""
!define MUI_FINISHPAGE_SHOWREADME ""
!define MUI_FINISHPAGE_SHOWREADME_TEXT "$(STR_FINISH_SHORTCUT)"
!define MUI_FINISHPAGE_SHOWREADME_FUNCTION DesktopShortcut
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "English"
!insertmacro MUI_LANGUAGE "SimpChinese"
!insertmacro MUI_LANGUAGE "TradChinese"
!insertmacro MUI_LANGUAGE "German"
!insertmacro MUI_LANGUAGE "French"
!insertmacro MUI_LANGUAGE "Russian"
!insertmacro MUI_LANGUAGE "Spanish"
!insertmacro MUI_LANGUAGE "Portuguese"
!insertmacro MUI_LANGUAGE "PortugueseBR"
!insertmacro MUI_LANGUAGE "Japanese"
!insertmacro MUI_LANGUAGE "Korean"
!insertmacro MUI_LANGUAGE "Dutch"
!insertmacro MUI_LANGUAGE "Italian"
!insertmacro MUI_LANGUAGE "Polish"
!insertmacro MUI_LANGUAGE "Ukrainian"
!insertmacro MUI_LANGUAGE "Czech"
!insertmacro MUI_LANGUAGE "Swedish"
!insertmacro MUI_LANGUAGE "Hungarian"

!include "${__FILEDIR__}\installer-i18n.nsh"

VIAddVersionKey /LANG=${LANG_ENGLISH} "ProductVersion" "${VERSION}"
VIAddVersionKey /LANG=${LANG_ENGLISH} "FileVersion" "${VERSION}"
VIAddVersionKey /LANG=${LANG_ENGLISH} "FileDescription" "Aurora Music Setup"
VIAddVersionKey /LANG=${LANG_ENGLISH} "LegalCopyright" "Aurora Music and contributors"

Var online
Var portable
Var attempts
Var sysLangId
Var auroraLocale

Var logfile
Var logtext

; Rewriting the whole accumulated log every step keeps the last completed step on
; disk even when the installer is killed or stuck on a message box.
!macro Trace text
  StrCpy $logtext "$logtext${text}$\r$\n"
  FileOpen $9 "$logfile" w
  FileWrite $9 "$logtext"
  FileClose $9
!macroend

Function DesktopShortcut
  Delete "$DESKTOP\Aurora Music.lnk"
  CreateShortcut "$DESKTOP\Aurora Music.lnk" "$INSTDIR\winui\AuroraWinUI.exe" "" "$INSTDIR\aurora.ico" 0 "" "" "$(STR_SHORTCUT_DESC)"
  System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, p 0, p 0)'
FunctionEnd

; Maps Windows GetUserDefaultUILanguage() to the matching NSIS language table (fallback: English).
Function DetectSystemLanguage
  System::Call 'kernel32::GetUserDefaultUILanguage() i.r0'
  StrCpy $sysLangId $0
  ; Exact sublanguage matches for Chinese and Portuguese variants first.
  ${If} $sysLangId == 2052 ; zh-CN
  ${OrIf} $sysLangId == 4100 ; zh-SG
    StrCpy $LANGUAGE ${LANG_SIMPCHINESE}
    Return
  ${EndIf}
  ${If} $sysLangId == 1028 ; zh-TW
  ${OrIf} $sysLangId == 3076 ; zh-HK
  ${OrIf} $sysLangId == 5124 ; zh-MO
    StrCpy $LANGUAGE ${LANG_TRADCHINESE}
    Return
  ${EndIf}
  ${If} $sysLangId == 1046 ; pt-BR
    StrCpy $LANGUAGE ${LANG_PORTUGUESEBR}
    Return
  ${EndIf}
  ${If} $sysLangId == 2070 ; pt-PT
    StrCpy $LANGUAGE ${LANG_PORTUGUESE}
    Return
  ${EndIf}

  IntOp $1 $sysLangId & 0x03FF ; PRIMARYLANGID
  ${Switch} $1
    ${Case} 0x04 ; Chinese
      StrCpy $LANGUAGE ${LANG_SIMPCHINESE}
      ${Break}
    ${Case} 0x07 ; German
      StrCpy $LANGUAGE ${LANG_GERMAN}
      ${Break}
    ${Case} 0x0C ; French
      StrCpy $LANGUAGE ${LANG_FRENCH}
      ${Break}
    ${Case} 0x19 ; Russian
      StrCpy $LANGUAGE ${LANG_RUSSIAN}
      ${Break}
    ${Case} 0x0A ; Spanish
      StrCpy $LANGUAGE ${LANG_SPANISH}
      ${Break}
    ${Case} 0x16 ; Portuguese
      StrCpy $LANGUAGE ${LANG_PORTUGUESE}
      ${Break}
    ${Case} 0x11 ; Japanese
      StrCpy $LANGUAGE ${LANG_JAPANESE}
      ${Break}
    ${Case} 0x12 ; Korean
      StrCpy $LANGUAGE ${LANG_KOREAN}
      ${Break}
    ${Case} 0x13 ; Dutch
      StrCpy $LANGUAGE ${LANG_DUTCH}
      ${Break}
    ${Case} 0x10 ; Italian
      StrCpy $LANGUAGE ${LANG_ITALIAN}
      ${Break}
    ${Case} 0x15 ; Polish
      StrCpy $LANGUAGE ${LANG_POLISH}
      ${Break}
    ${Case} 0x22 ; Ukrainian
      StrCpy $LANGUAGE ${LANG_UKRAINIAN}
      ${Break}
    ${Case} 0x05 ; Czech
      StrCpy $LANGUAGE ${LANG_CZECH}
      ${Break}
    ${Case} 0x1D ; Swedish
      StrCpy $LANGUAGE ${LANG_SWEDISH}
      ${Break}
    ${Case} 0x0E ; Hungarian
      StrCpy $LANGUAGE ${LANG_HUNGARIAN}
      ${Break}
    ${Default}
      StrCpy $LANGUAGE ${LANG_ENGLISH}
      ${Break}
  ${EndSwitch}
FunctionEnd

; Writes initial locale.txt for brand-new installs ONLY; never overwrites an existing user preference.
Function WriteInitialLocaleIfFresh
  ${If} ${FileExists} "$LOCALAPPDATA\AuroraMusicWindows\session.json"
    !insertmacro Trace "existing session.json found; preserving user language"
    Return
  ${EndIf}
  ${If} ${FileExists} "$LOCALAPPDATA\AuroraMusicWindows\locale.txt"
    !insertmacro Trace "existing locale.txt found; preserving user language"
    Return
  ${EndIf}
  ${If} ${FileExists} "$APPDATA\AuroraMusic\session.json"
  ${OrIf} ${FileExists} "$LOCALAPPDATA\AuroraMusic\session.json"
    !insertmacro Trace "existing legacy session.json found; preserving user language"
    Return
  ${EndIf}

  ${Switch} $LANGUAGE
    ${Case} ${LANG_SIMPCHINESE}
      StrCpy $auroraLocale "CHINESE|zh-CN"
      ${Break}
    ${Case} ${LANG_TRADCHINESE}
      ${If} $sysLangId == 3076 ; zh-HK
      ${OrIf} $sysLangId == 5124 ; zh-MO
        StrCpy $auroraLocale "TRADITIONAL_HK|zh-HK"
      ${Else}
        StrCpy $auroraLocale "TRADITIONAL_TW|zh-TW"
      ${EndIf}
      ${Break}
    ${Case} ${LANG_GERMAN}
      StrCpy $auroraLocale "GERMAN|de"
      ${Break}
    ${Case} ${LANG_FRENCH}
      StrCpy $auroraLocale "FRENCH|fr"
      ${Break}
    ${Case} ${LANG_RUSSIAN}
      StrCpy $auroraLocale "RUSSIAN|ru"
      ${Break}
    ${Case} ${LANG_SPANISH}
      StrCpy $auroraLocale "SPANISH|es"
      ${Break}
    ${Case} ${LANG_PORTUGUESE}
      StrCpy $auroraLocale "PORTUGUESE_PT|pt-PT"
      ${Break}
    ${Case} ${LANG_PORTUGUESEBR}
      StrCpy $auroraLocale "PORTUGUESE_BR|pt-BR"
      ${Break}
    ${Case} ${LANG_JAPANESE}
      StrCpy $auroraLocale "JAPANESE|ja"
      ${Break}
    ${Case} ${LANG_KOREAN}
      StrCpy $auroraLocale "KOREAN|ko"
      ${Break}
    ${Case} ${LANG_DUTCH}
      StrCpy $auroraLocale "DUTCH|nl"
      ${Break}
    ${Case} ${LANG_ITALIAN}
      StrCpy $auroraLocale "ITALIAN|it"
      ${Break}
    ${Case} ${LANG_POLISH}
      StrCpy $auroraLocale "POLISH|pl"
      ${Break}
    ${Case} ${LANG_UKRAINIAN}
      StrCpy $auroraLocale "UKRAINIAN|uk"
      ${Break}
    ${Case} ${LANG_CZECH}
      StrCpy $auroraLocale "CZECH|cs"
      ${Break}
    ${Case} ${LANG_SWEDISH}
      StrCpy $auroraLocale "SWEDISH|sv"
      ${Break}
    ${Case} ${LANG_HUNGARIAN}
      StrCpy $auroraLocale "HUNGARIAN|hu"
      ${Break}
    ${Default}
      StrCpy $auroraLocale "ENGLISH|en"
      ${Break}
  ${EndSwitch}

  CreateDirectory "$LOCALAPPDATA\AuroraMusicWindows"
  ClearErrors
  FileOpen $8 "$LOCALAPPDATA\AuroraMusicWindows\locale.txt" w
  ${IfNot} ${Errors}
    FileWrite $8 "$auroraLocale"
    FileClose $8
    !insertmacro Trace "initial locale written=$auroraLocale"
  ${Else}
    !insertmacro Trace "initial locale write skipped (error)"
  ${EndIf}
FunctionEnd

Function .onInit
  StrCpy $logfile "$TEMP\AuroraMusic-install.log"
  !insertmacro Trace "initializing version=${VERSION}"
  Call DetectSystemLanguage
  !insertmacro Trace "detected sysLangId=$sysLangId defaultNsisLang=$LANGUAGE"
  ${IfNot} ${RunningX64}
    MessageBox MB_ICONSTOP "$(STR_ERR_X64)"
    Abort
  ${EndIf}
  ${GetParameters} $0
  ClearErrors
  ${GetOptions} $0 "/AURORAUPDATE" $1
  ${IfNot} ${Errors}
    StrCpy $online 1
    ReadEnvStr $INSTDIR AURORA_UPDATE_DIR
    ReadEnvStr $1 AURORA_UPDATE_PID
    ${IfNot} ${FileExists} "$INSTDIR\lib\AuroraMusic.jar"
      Abort
    ${EndIf}
    ${IfNot} ${FileExists} "$INSTDIR\winui\AuroraWinUI.exe"
      Abort
    ${EndIf}
    ${IfNot} ${FileExists} "$INSTDIR\Uninstall.exe"
      StrCpy $portable 1
    ${EndIf}
    System::Call 'kernel32::OpenProcess(i 0x100000, i 0, i r1) p.r2'
    ${If} $2 != 0
      System::Call 'kernel32::WaitForSingleObject(p r2, i 60000) i.r3'
      System::Call 'kernel32::CloseHandle(p r2)'
      ${If} $3 != 0
        MessageBox MB_ICONSTOP "$(STR_ERR_STILL_RUNNING)"
        Abort
      ${EndIf}
    ${EndIf}
  ${EndIf}
  ; Show language selector ONLY on interactive installs; silent /S and /AURORAUPDATE never block on dialogs.
  ${If} $online != 1
    ${IfNot} ${Silent}
      !insertmacro MUI_LANGDLL_DISPLAY
      !insertmacro Trace "user selected NSIS language=$LANGUAGE"
    ${EndIf}
  ${EndIf}
FunctionEnd

Section
  SetDetailsPrint none
  Delete "$logfile"
  !insertmacro Trace "install start version=${VERSION} online=$online portable=$portable"
  !insertmacro Trace "requested INSTDIR=$INSTDIR"
  ; Ensure any running previous instance exits cleanly (removing its tray icon and stopping
  ; its backend java.exe child process) before overwriting files during upgrade/reinstall.
  ${If} $online != 1
    !insertmacro Trace "closing any running AuroraWinUI instance"
    nsExec::ExecToLog 'powershell -NoProfile -NonInteractive -WindowStyle Hidden -Command "try { $$p = New-Object System.IO.Pipes.NamedPipeClientStream(\".\",\"AuroraMusicWindows.SingleInstance.Pipe\",[System.IO.Pipes.PipeDirection]::Out); $$p.Connect(400); $$b = [Text.Encoding]::UTF8.GetBytes(\"QUIT`n\"); $$p.Write($$b,0,$$b.Length); $$p.Flush(); $$p.Dispose() } catch {}"'
    Sleep 800
    ; Never force-kill unrelated instances. Locked files are handled by the retry loop.
  ${EndIf}
  StrCpy $attempts 0
  ; Verify destination directory & lib\ are writable BEFORE deleting any existing JARs
  ; so an unwritable directory (e.g. Program Files) never corrupts the current install.
  CreateDirectory "$INSTDIR\lib"
  ClearErrors
  FileOpen $8 "$INSTDIR\lib\.aurora-write-probe.tmp" w
  ${If} ${Errors}
    !insertmacro Trace "write probe FAILED in $INSTDIR\lib (unwritable directory)"
    Goto extractFailed
  ${EndIf}
  FileWrite $8 "ok"
  FileClose $8
  Delete "$INSTDIR\lib\.aurora-write-probe.tmp"

  retryFiles:
  SetOutPath "$INSTDIR"
  ClearErrors
  ; Clean previous dependency JARs so -cp "lib\*" never loads conflicting old/new versions.
  ${If} $attempts == 0
    Delete "$INSTDIR\lib\*.jar"
  ${EndIf}
  ClearErrors
  SetOverwrite on
  File /r "${PAYLOAD}\*.*"
  IntOp $attempts $attempts + 1
  ${If} ${Errors}
    !insertmacro Trace "extract attempt $attempts reported errors"
    ${If} $attempts < 4
      Sleep 900
      Goto retryFiles
    ${EndIf}
    !insertmacro Trace "extract FAILED (write errors)"
    Goto extractFailed
  ${EndIf}
  ${IfNot} ${FileExists} "$INSTDIR\lib\AuroraMusic.jar"
    ${If} $attempts < 4
      Sleep 900
      Goto retryFiles
    ${EndIf}
    !insertmacro Trace "extract FAILED (jar missing)"
    Goto extractFailed
  ${EndIf}
  !insertmacro Trace "extract done"
  Call WriteInitialLocaleIfFresh
  Delete "$INSTDIR\lib\vlcj-4.8.3.jar"
  Delete "$INSTDIR\lib\vlcj-natives-4.8.3.jar"
  ; Retire only the files previously installed for the experimental engine.
  Delete "$INSTDIR\aurora_audio.dll"
  Delete "$INSTDIR\aurora_audio-NOTICE.txt"
  Delete "$INSTDIR\libsoxr.dll"
  Delete "$INSTDIR\avcodec-61.dll"
  Delete "$INSTDIR\avformat-61.dll"
  Delete "$INSTDIR\avutil-59.dll"

  ; Everything below is a convenience: a failed shortcut or registry write must never
  ; make a complete, working install look broken.
  StrCmp $portable 1 launch
  ClearErrors
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  ClearErrors
  Delete "$SMPROGRAMS\Aurora Music.lnk"
  CreateShortcut "$SMPROGRAMS\Aurora Music.lnk" "$INSTDIR\winui\AuroraWinUI.exe" "" "$INSTDIR\aurora.ico" 0 "" "" "$(STR_SHORTCUT_DESC)"
  System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, p 0, p 0)'
  ${If} ${Errors}
    !insertmacro Trace "shortcut failed (ignored)"
  ${EndIf}
  ClearErrors
  WriteRegStr HKCU "${REGKEY}" "DisplayName" "Aurora Music"
  WriteRegStr HKCU "${REGKEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${REGKEY}" "Publisher" "Aurora Music"
  WriteRegStr HKCU "${REGKEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${REGKEY}" "DisplayIcon" "$INSTDIR\aurora.ico"
  WriteRegStr HKCU "${REGKEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
  IntFmt $0 "0x%08X" $0
  WriteRegDWORD HKCU "${REGKEY}" "EstimatedSize" "$0"
  ${If} ${Errors}
    !insertmacro Trace "registry failed (ignored)"
  ${EndIf}
  !insertmacro Trace "install done"
  launch:
  ${If} $online == 1
    Exec '"$INSTDIR\winui\AuroraWinUI.exe"'
  ${EndIf}
  Goto done

  extractFailed:
    ${If} $online == 1
      ; Silent /S suppresses NSIS MessageBox via /SD IDOK; use direct Win32 MessageBoxW during online updates
      ; so unwritable-directory or locked-file failures never silently vanish without user guidance.
      System::Call 'user32::MessageBoxW(p 0, t "$(STR_ERR_UPDATE_BODY)", t "$(STR_ERR_UPDATE_TITLE)", i 0x10)'
    ${Else}
      MessageBox MB_OK|MB_ICONSTOP "$(STR_ERR_INSTALL_BODY)" /SD IDOK
    ${EndIf}
    SetErrorLevel 1
    Abort
  done:
SectionEnd

Section "Uninstall"
  SetDetailsPrint none
  !include "${REMOVEFILES}"
  Delete "$SMPROGRAMS\Aurora Music.lnk"
  Delete "$DESKTOP\Aurora Music.lnk"
  DeleteRegKey HKCU "${REGKEY}"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
SectionEnd
