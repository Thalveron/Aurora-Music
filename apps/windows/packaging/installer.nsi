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
; Non-solid LZMA compresses each file independently so double-click startup seeks
; directly to UI plugins and bitmaps (<1s wizard popup) instead of decompressing
; the entire 150+ MB solid archive before showing the first dialog.
SetCompressor lzma
SetCompressorDictSize 8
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

; Place startup UI plugins at the front of the datablock for immediate cold launch.
ReserveFile /plugin System.dll
ReserveFile /plugin Banner.dll
!insertmacro MUI_RESERVEFILE_LANGDLL

VIAddVersionKey /LANG=${LANG_ENGLISH} "ProductVersion" "${VERSION}"
VIAddVersionKey /LANG=${LANG_ENGLISH} "FileVersion" "${VERSION}"
VIAddVersionKey /LANG=${LANG_ENGLISH} "FileDescription" "Aurora Music Setup"
VIAddVersionKey /LANG=${LANG_ENGLISH} "LegalCopyright" "Aurora Music and contributors"

Var online
Var portable
Var attempts
Var sysLangId
Var auroraLocale
Var updateMutex
Var bannerVisible
Var bannerTitleFont
Var bannerBodyFont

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
!macro DefineDetectSystemLanguage UN
Function ${UN}DetectSystemLanguage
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
!macroend

!insertmacro DefineDetectSystemLanguage ""
!insertmacro DefineDetectSystemLanguage "un."

; Pure Win32 graceful shutdown + targeted cleanup of AuroraWinUI.exe and ONLY
; java.exe / javaw.exe processes whose full image path lies inside $INSTDIR\.
; Never spawns PowerShell and never touches unrelated Java processes on the system.
!macro DefineCloseAuroraProcesses UN
Function ${UN}SendAuroraPipeQuit
  Push $0
  Push $1
  Push $2
  Push $3
  ; CreateFileW("\\.\pipe\AuroraMusicWindows.SingleInstance.Pipe", GENERIC_WRITE, 0, NULL, OPEN_EXISTING, 0, NULL)
  System::Call 'kernel32::CreateFileW(w "\\.\pipe\AuroraMusicWindows.SingleInstance.Pipe", i 0x40000000, i 0, p 0, i 3, i 0, p 0) p.r0'
  ${If} $0 != -1
  ${AndIf} $0 != 0
    ; Exact UTF-8 bytes for "QUIT\n"
    System::Call '*(&i1 81, &i1 85, &i1 73, &i1 84, &i1 10) p.r1'
    ${If} $1 != 0
      System::Call 'kernel32::WriteFile(p r0, p r1, i 5, *i .r2, p 0) i.r3'
      System::Call 'kernel32::FlushFileBuffers(p r0)'
      System::Free $1
    ${EndIf}
    System::Call 'kernel32::CloseHandle(p r0)'
  ${EndIf}
  Pop $3
  Pop $2
  Pop $1
  Pop $0
FunctionEnd

; Stack input: top = mode (0=probe only, 1=terminate matching), second = normalized dirPrefix with trailing '\'
; Stack output: top = bitmask (1 = AuroraWinUI.exe in dir, 2 = java.exe/javaw.exe in dir)
Function ${UN}ScanAuroraProcessesInDir
  Exch $R1 ; mode
  Exch
  Exch $R0 ; dirPrefix
  Push $0
  Push $1
  Push $2
  Push $3
  Push $4
  Push $5
  Push $6
  Push $7
  Push $8
  Push $9
  Push $R2
  Push $R3
  Push $R4

  StrCpy $R2 0
  StrLen $R3 $R0
  ; Defensive guard: require at least a subfolder path (never empty or bare drive root like "C:\").
  ${If} $R3 < 4
    Goto scanDone
  ${EndIf}

  ; TH32CS_SNAPPROCESS = 0x00000002
  System::Call 'kernel32::CreateToolhelp32Snapshot(i 0x00000002, i 0) p.r0'
  ${If} $0 == -1
  ${OrIf} $0 == 0
    Goto scanDone
  ${EndIf}

  ; PROCESSENTRY32W: 36 bytes header + WCHAR[260] (520 bytes) = 556 bytes on x86-unicode.
  !if ${NSIS_PTR_SIZE} == 4
    System::Call '*(i 556, i 0, i 0, p 0, i 0, i 0, i 0, i 0, i 0, &w260 "") p.r1'
  !else
    System::Call '*(i 568, i 0, i 0, i 0, p 0, i 0, i 0, i 0, i 0, i 0, &w260 "", i 0) p.r1'
  !endif
  ${If} $1 == 0
    System::Call 'kernel32::CloseHandle(p r0)'
    Goto scanDone
  ${EndIf}

  System::Call 'kernel32::Process32FirstW(p r0, p r1) i.r2'
  ${While} $2 != 0
    !if ${NSIS_PTR_SIZE} == 4
      System::Call '*$1(i, i, i.r3, p, i, i, i, i, i, &w260.r4)'
    !else
      System::Call '*$1(i, i, i.r3, i, p, i, i, i, i, i, &w260.r4, i)'
    !endif
    StrCpy $R4 0
    ${If} $4 == "AuroraWinUI.exe"
      StrCpy $R4 1
    ${ElseIf} $4 == "java.exe"
    ${OrIf} $4 == "javaw.exe"
      StrCpy $R4 2
    ${EndIf}

    ${If} $R4 != 0
    ${AndIf} $3 != 0
      ; PROCESS_QUERY_LIMITED_INFORMATION = 0x1000 (works across WOW64 to 64-bit targets)
      System::Call 'kernel32::OpenProcess(i 0x1000, i 0, i r3) p.r5'
      ${If} $5 != 0
        StrCpy $7 1020
        System::Call 'kernel32::QueryFullProcessImageNameW(p r5, i 0, w.r6, *i r7 r7) i.r8'
        System::Call 'kernel32::CloseHandle(p r5)'
        ${If} $8 != 0
          StrCpy $9 $6 $R3
          ${If} $9 == $R0
            IntOp $R2 $R2 | $R4
            ${If} $R1 == 1
              ; PROCESS_TERMINATE (0x1) | SYNCHRONIZE (0x100000)
              System::Call 'kernel32::OpenProcess(i 0x00100001, i 0, i r3) p.r5'
              ${If} $5 != 0
                System::Call 'kernel32::TerminateProcess(p r5, i 0)'
                System::Call 'kernel32::WaitForSingleObject(p r5, i 3000)'
                System::Call 'kernel32::CloseHandle(p r5)'
              ${EndIf}
            ${EndIf}
          ${EndIf}
        ${EndIf}
      ${EndIf}
    ${EndIf}

    System::Call 'kernel32::Process32NextW(p r0, p r1) i.r2'
  ${EndWhile}

  System::Free $1
  System::Call 'kernel32::CloseHandle(p r0)'

  scanDone:
  StrCpy $R0 $R2 ; return mask in $R0
  Pop $R4
  Pop $R3
  Pop $R2
  Pop $9
  Pop $8
  Pop $7
  Pop $6
  Pop $5
  Pop $4
  Pop $3
  Pop $2
  Pop $1
  Pop $0
  Exch $R0 ; push return mask, restore caller's $R0
  Exch
  Pop $R1  ; restore caller's $R1, leave return mask on top of stack
FunctionEnd

Function ${UN}CloseAuroraProcesses
  Push $0
  Push $1
  Push $2
  Push $3
  Push $4

  ; Fast exit when target directory does not exist yet (brand-new install).
  ${IfNot} ${FileExists} "$INSTDIR\*.*"
    Goto closeDone
  ${EndIf}

  ; Normalize $INSTDIR to full long path + trailing '\' for exact prefix matching.
  System::Call 'kernel32::GetFullPathNameW(w "$INSTDIR", i 1020, w.r0, p 0) i.r1'
  ${If} $1 > 0
    System::Call 'kernel32::GetLongPathNameW(w r0, w.r2, i 1020) i.r3'
    ${If} $3 > 0
      StrCpy $0 $2
    ${EndIf}
  ${Else}
    StrCpy $0 "$INSTDIR"
  ${EndIf}

  ; Strip any trailing backslashes, then append a single directory boundary '\'.
  StrCpy $1 $0 1 -1
  ${While} $1 == "\"
    StrCpy $0 $0 -1
    StrCpy $1 $0 1 -1
  ${EndWhile}
  StrLen $1 $0
  ${If} $1 < 3
    Goto closeDone
  ${EndIf}
  StrCpy $0 "$0\"

  ; Stage 1: Probe whether any AuroraWinUI.exe or bundled java.exe/javaw.exe is running from $INSTDIR\.
  Push $0
  Push 0
  Call ${UN}ScanAuroraProcessesInDir
  Pop $2
  ${If} $2 == 0
    Goto closeDone
  ${EndIf}

  ; Stage 2: Request clean exit via single-instance named pipe (disposes tray icon & shuts down backend/mpv).
  IntOp $3 $2 & 1
  ${If} $3 != 0
    Call ${UN}SendAuroraPipeQuit
  ${EndIf}

  ; Poll up to 3.6s (18 x 200ms), exiting early as soon as all processes from $INSTDIR\ have terminated.
  StrCpy $4 0
  ${While} $4 < 18
    Sleep 200
    Push $0
    Push 0
    Call ${UN}ScanAuroraProcessesInDir
    Pop $2
    ${If} $2 == 0
      Sleep 150
      Goto closeDone
    ${EndIf}
    IntOp $4 $4 + 1
  ${EndWhile}

  ; Stage 3: Targeted termination of stubborn processes strictly inside $INSTDIR\.
  Push $0
  Push 1
  Call ${UN}ScanAuroraProcessesInDir
  Pop $2
  Sleep 300

  closeDone:
  Pop $4
  Pop $3
  Pop $2
  Pop $1
  Pop $0
FunctionEnd
!macroend

!insertmacro DefineCloseAuroraProcesses ""
!insertmacro DefineCloseAuroraProcesses "un."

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

; Creates and owns Local\AuroraMusicUpdating during /AURORAUPDATE so any manual launch
; before overwrite completes exits cleanly instead of loading half-written files.
Function AcquireUpdateMutex
  Push $0
  Push $1
  ${If} $updateMutex != 0
  ${AndIf} $updateMutex != ""
    Pop $1
    Pop $0
    Return
  ${EndIf}
  System::Call 'kernel32::CreateMutexW(p 0, i 1, w "Local\AuroraMusicUpdating") p.r0 ?e'
  Pop $1
  ${If} $0 != 0
    ${If} $1 == 183 ; ERROR_ALREADY_EXISTS: another updater already holds the mutex
      System::Call 'kernel32::CloseHandle(p r0)'
      StrCpy $updateMutex 0
      Pop $1
      Pop $0
      Abort
    ${EndIf}
    StrCpy $updateMutex $0
  ${Else}
    StrCpy $updateMutex 0
  ${EndIf}
  Pop $1
  Pop $0
FunctionEnd

; Idempotently releases and closes Local\AuroraMusicUpdating before relaunch or on exit/failure.
Function ReleaseUpdateMutex
  Push $0
  ${If} $updateMutex != 0
  ${AndIf} $updateMutex != ""
    StrCpy $0 $updateMutex
    System::Call 'kernel32::ReleaseMutex(p r0)'
    System::Call 'kernel32::CloseHandle(p r0)'
    StrCpy $updateMutex 0
  ${EndIf}
  Pop $0
FunctionEnd

; Shows a concise, DPI-aware, non-blocking status banner during silent online updates so users
; know the update is in progress and will relaunch automatically without text clipping.
Function ShowUpdateBanner
  ${If} $online == 1
  ${AndIf} $bannerVisible != 1
    Push $0
    Push $1
    Push $2
    Push $3
    Push $4
    Push $5
    Push $6
    Push $7
    Push $8
    Push $9
    Push $R0
    Push $R1
    Push $R2
    Push $R3
    Push $R4

    Banner::show /set 76 "$(STR_UPDATING_TITLE)" /set 1030 "$(STR_UPDATING_BODY)" ""
    StrCpy $bannerVisible 1

    Banner::getWindow
    Pop $R0
    ${If} $R0 != 0
      ; Query real per-window DPI (Win10 1607+), fallback to 96 DPI.
      System::Call 'user32::GetDpiForWindow(p $R0) i.r1'
      ${If} $1 <= 0
        StrCpy $1 96
      ${EndIf}

      ; Compute DPI-scaled outer window size: 460x142 @ 96 DPI.
      IntOp $2 460 * $1
      IntOp $2 $2 / 96
      IntOp $3 142 * $1
      IntOp $3 $3 / 96

      ; Center on primary screen.
      System::Call 'user32::GetSystemMetrics(i 0) i.r4'
      System::Call 'user32::GetSystemMetrics(i 1) i.r5'
      IntOp $4 $4 - $2
      IntOp $4 $4 / 2
      IntOp $5 $5 - $3
      IntOp $5 $5 / 2

      ; Resize & center banner window (SWP_NOZORDER=0x0004 | SWP_NOACTIVATE=0x0010).
      System::Call 'user32::SetWindowPos(p $R0, p 0, i $4, i $5, i $2, i $3, i 0x0014)'

      ; Apply Windows 11 rounded corners when supported (DWMWA_WINDOW_CORNER_PREFERENCE=33, DWMWCP_ROUND=2).
      System::Call 'dwmapi::DwmSetWindowAttribute(p $R0, i 33, *i 2, i 4)'

      ; Compute DPI-scaled client padding & layout coordinates.
      IntOp $6 24 * $1
      IntOp $6 $6 / 96 ; padX = 24
      IntOp $7 22 * $1
      IntOp $7 $7 / 96 ; titleY = 22

      ; Check whether the built-in icon control (ID 103) exists; align it cleanly on the left.
      StrCpy $8 $6 ; textX = padX
      System::Call 'user32::GetDlgItem(p $R0, i 103) p.R1'
      ${If} $R1 != 0
        IntOp $9 36 * $1
        IntOp $9 $9 / 96 ; iconSize = 36
        IntOp $R2 26 * $1
        IntOp $R2 $R2 / 96 ; iconY = 26
        System::Call 'user32::MoveWindow(p $R1, i $6, i $R2, i $9, i $9, i 1)'
        IntOp $8 74 * $1
        IntOp $8 $8 / 96 ; textX = 74 when icon is present
      ${EndIf}

      ; textW = winW - textX - padX
      IntOp $9 $2 - $8
      IntOp $9 $9 - $6

      ; Create crisp DPI-scaled Segoe UI fonts (title 15px SemiBold, body 13px Regular).
      IntOp $R2 0 - 15
      IntOp $R2 $R2 * $1
      IntOp $R2 $R2 / 96
      System::Call 'gdi32::CreateFontW(i $R2, i 0, i 0, i 0, i 600, i 0, i 0, i 0, i 1, i 0, i 0, i 5, i 0, w "Segoe UI") p.s'
      Pop $bannerTitleFont

      IntOp $R2 0 - 13
      IntOp $R2 $R2 * $1
      IntOp $R2 $R2 / 96
      System::Call 'gdi32::CreateFontW(i $R2, i 0, i 0, i 0, i 400, i 0, i 0, i 0, i 1, i 0, i 0, i 5, i 0, w "Segoe UI") p.s'
      Pop $bannerBodyFont

      ; Style & position Title control (ID 76): left-aligned, word-wrap enabled, no prefix.
      System::Call 'user32::GetDlgItem(p $R0, i 76) p.R1'
      ${If} $R1 != 0
        System::Call 'user32::GetWindowLongW(p $R1, i -16) i.R3'
        IntOp $R3 $R3 & 0xFFFFFFE0 ; clear SS_CENTER / SS_LEFTNOWORDWRAP low type bits -> SS_LEFT (0x0)
        IntOp $R3 $R3 | 0x00000080 ; SS_NOPREFIX
        System::Call 'user32::SetWindowLongW(p $R1, i -16, i $R3)'
        ${If} $bannerTitleFont != 0
          SendMessage $R1 0x0030 $bannerTitleFont 1 ; WM_SETFONT
        ${EndIf}
        IntOp $R4 26 * $1
        IntOp $R4 $R4 / 96 ; titleH = 26
        System::Call 'user32::MoveWindow(p $R1, i $8, i $7, i $9, i $R4, i 1)'
      ${EndIf}

      ; Style & position Body control (ID 1030): left-aligned with automatic multi-line word-wrap.
      System::Call 'user32::GetDlgItem(p $R0, i 1030) p.R1'
      ${If} $R1 != 0
        System::Call 'user32::GetWindowLongW(p $R1, i -16) i.R3'
        IntOp $R3 $R3 & 0xFFFFFFE0 ; SS_LEFT (0x0) enables automatic word-wrap
        IntOp $R3 $R3 | 0x00000080 ; SS_NOPREFIX
        System::Call 'user32::SetWindowLongW(p $R1, i -16, i $R3)'
        ${If} $bannerBodyFont != 0
          SendMessage $R1 0x0030 $bannerBodyFont 1 ; WM_SETFONT
        ${EndIf}
        IntOp $R2 52 * $1
        IntOp $R2 $R2 / 96 ; bodyY = 52
        IntOp $R4 46 * $1
        IntOp $R4 $R4 / 96 ; bodyH = 46 (fits 2 full lines comfortably at any DPI)
        System::Call 'user32::MoveWindow(p $R1, i $8, i $R2, i $9, i $R4, i 1)'
      ${EndIf}

      ; Add a slim indeterminate marquee progress bar at the bottom of the banner.
      IntOp $R2 110 * $1
      IntOp $R2 $R2 / 96 ; barY = 110
      IntOp $R3 $2 - $6
      IntOp $R3 $R3 - $6 ; barW = winW - 2*padX
      IntOp $R4 6 * $1
      IntOp $R4 $R4 / 96 ; barH = 6
      ; WS_CHILD(0x40000000) | WS_VISIBLE(0x10000000) | PBS_MARQUEE(0x00000008) = 0x50000008
      System::Call 'user32::CreateWindowExW(i 0, w "msctls_progress32", w "", i 0x50000008, i $6, i $R2, i $R3, i $R4, p $R0, p 0, p 0, p 0) p.R1'
      ${If} $R1 != 0
        SendMessage $R1 0x040A 1 35 ; PBM_SETMARQUEE
      ${EndIf}

      System::Call 'user32::InvalidateRect(p $R0, p 0, i 1)'
      System::Call 'user32::UpdateWindow(p $R0)'
    ${EndIf}

    Pop $R4
    Pop $R3
    Pop $R2
    Pop $R1
    Pop $R0
    Pop $9
    Pop $8
    Pop $7
    Pop $6
    Pop $5
    Pop $4
    Pop $3
    Pop $2
    Pop $1
    Pop $0
  ${EndIf}
FunctionEnd

Function HideUpdateBanner
  ${If} $bannerVisible == 1
    Banner::destroy
    StrCpy $bannerVisible 0
  ${EndIf}
  ${If} $bannerTitleFont != 0
  ${AndIf} $bannerTitleFont != ""
    System::Call 'gdi32::DeleteObject(p $bannerTitleFont)'
    StrCpy $bannerTitleFont 0
  ${EndIf}
  ${If} $bannerBodyFont != 0
  ${AndIf} $bannerBodyFont != ""
    System::Call 'gdi32::DeleteObject(p $bannerBodyFont)'
    StrCpy $bannerBodyFont 0
  ${EndIf}
FunctionEnd

Function .onInit
  ; Keep .onInit strictly free of nsExec, PowerShell, process scans, or disk churn
  ; so the setup wizard appears immediately (<1s) after double-clicking the installer.
  StrCpy $updateMutex 0
  StrCpy $bannerVisible 0
  StrCpy $bannerTitleFont 0
  StrCpy $bannerBodyFont 0
  StrCpy $logfile "$TEMP\AuroraMusic-install.log"
  Call DetectSystemLanguage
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
    Call AcquireUpdateMutex
    Call ShowUpdateBanner
    System::Call 'kernel32::OpenProcess(i 0x100000, i 0, i r1) p.r2'
    ${If} $2 != 0
      System::Call 'kernel32::WaitForSingleObject(p r2, i 60000) i.r3'
      System::Call 'kernel32::CloseHandle(p r2)'
      ${If} $3 != 0
        Call HideUpdateBanner
        Call ReleaseUpdateMutex
        System::Call 'user32::MessageBoxW(p 0, t "$(STR_ERR_STILL_RUNNING)", t "$(STR_ERR_UPDATE_TITLE)", i 0x10)'
        Abort
      ${EndIf}
    ${EndIf}
  ${EndIf}
  ; Show language selector ONLY on interactive installs; silent /S and /AURORAUPDATE never block on dialogs.
  ${If} $online != 1
    ${IfNot} ${Silent}
      !insertmacro MUI_LANGDLL_DISPLAY
    ${EndIf}
  ${EndIf}
FunctionEnd

Function .onInstSuccess
  Call HideUpdateBanner
  Call ReleaseUpdateMutex
FunctionEnd

Function .onInstFailed
  Call HideUpdateBanner
  Call ReleaseUpdateMutex
FunctionEnd

Function un.onInit
  ; Restore the language chosen during installation, falling back to the OS UI language.
  ReadRegStr $0 HKCU "${REGKEY}" "InstallerLanguage"
  ${If} $0 != ""
    StrCpy $LANGUAGE $0
  ${Else}
    Call un.DetectSystemLanguage
  ${EndIf}
FunctionEnd

Section
  SetDetailsPrint none
  Delete "$logfile"
  StrCpy $logtext ""
  !insertmacro Trace "install start version=${VERSION} online=$online portable=$portable lang=$LANGUAGE sysLangId=$sysLangId updateMutex=$updateMutex"
  !insertmacro Trace "requested INSTDIR=$INSTDIR"
  ; Gracefully close any running AuroraWinUI.exe and bundled java.exe/javaw.exe
  ; strictly inside $INSTDIR\ before overwriting files (after user clicks Install).
  !insertmacro Trace "closing any running Aurora processes inside $INSTDIR"
  Call CloseAuroraProcesses
  !insertmacro Trace "process close check complete"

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
  WriteRegStr HKCU "${REGKEY}" "InstallerLanguage" "$LANGUAGE"
  ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
  IntFmt $0 "0x%08X" $0
  WriteRegDWORD HKCU "${REGKEY}" "EstimatedSize" "$0"
  ${If} ${Errors}
    !insertmacro Trace "registry failed (ignored)"
  ${EndIf}
  !insertmacro Trace "install done"
  launch:
  Call HideUpdateBanner
  Call ReleaseUpdateMutex
  ${If} $online == 1
    !insertmacro Trace "update mutex released; launching updated AuroraWinUI.exe"
    Exec '"$INSTDIR\winui\AuroraWinUI.exe"'
  ${EndIf}
  Goto done

  extractFailed:
    Call HideUpdateBanner
    Call ReleaseUpdateMutex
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
  ; 1. Gracefully stop AuroraWinUI.exe and ONLY this installation's bundled java.exe / javaw.exe
  ;    so audio playback stops, tray icon disappears, and no program files remain locked.
  Call un.CloseAuroraProcesses

  ; 2. Switch working directory out of $INSTDIR so the uninstaller itself never locks the folder.
  SetOutPath "$TEMP"

  ; 3. Remove all packaged program files and directories recorded at build time.
  !include "${REMOVEFILES}"

  ; 4. Clean any residual Aurora-owned subdirectories/files inside $INSTDIR
  ;    (e.g. runtime fallback jna/, crash logs, or legacy files from older upgrades).
  RMDir /r "$INSTDIR\winui"
  RMDir /r "$INSTDIR\runtime"
  RMDir /r "$INSTDIR\lib"
  RMDir /r "$INSTDIR\mpv"
  RMDir /r "$INSTDIR\licenses"
  RMDir /r "$INSTDIR\source"
  RMDir /r "$INSTDIR\jna"
  Delete "$INSTDIR\aurora.ico"
  Delete "$INSTDIR\LICENSE"
  Delete "$INSTDIR\NOTICE"
  Delete "$INSTDIR\README.txt"
  Delete "$INSTDIR\hs_err_pid*.log"
  Delete "$INSTDIR\replay_pid*.log"
  Delete "$INSTDIR\aurora_audio.dll"
  Delete "$INSTDIR\aurora_audio-NOTICE.txt"
  Delete "$INSTDIR\libsoxr.dll"
  Delete "$INSTDIR\avcodec-61.dll"
  Delete "$INSTDIR\avformat-61.dll"
  Delete "$INSTDIR\avutil-59.dll"
  Delete "$INSTDIR\Uninstall.exe"

  ; 5. Remove shortcuts and uninstall registry entry.
  Delete "$SMPROGRAMS\Aurora Music.lnk"
  Delete "$DESKTOP\Aurora Music.lnk"
  System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, p 0, p 0)'
  DeleteRegKey HKCU "${REGKEY}"

  ; 6. Remove the now-empty installation directory (non-recursive so unrelated user files are safe).
  RMDir "$INSTDIR"

  ; 7. Ask whether to also remove Aurora Music's own user data (default: No, preserving DPAPI data).
  MessageBox MB_YESNO|MB_ICONQUESTION|MB_DEFBUTTON2 "$(STR_UNINST_REMOVE_DATA)" /SD IDNO IDNO keepUserData
  ${If} $LOCALAPPDATA != ""
    RMDir /r "$LOCALAPPDATA\AuroraMusicWindows"
    RMDir /r "$LOCALAPPDATA\AuroraMusic"
  ${EndIf}
  ${If} $APPDATA != ""
    RMDir /r "$APPDATA\AuroraMusic"
  ${EndIf}
  Delete "$TEMP\AuroraMusic-install.log"
  Delete "$TEMP\AuroraMusic-update-*.exe"
  keepUserData:
SectionEnd
