; AI CreditPulse — per-user Windows 11 installer.
; Produces a single Setup .exe with a registered uninstaller in
; Settings → Apps → Installed apps (and the classic Programs and Features list).
;
; Safety rules (rev. 2):
;  * The install directory always ends in "\AI CreditPulse" — whatever folder
;    the user picks, we install into our own subfolder of it.
;  * Nothing is ever removed recursively. Upgrade and uninstall delete exactly
;    the files listed in install-manifest.txt (written by the build), then
;    remove directories non-recursively, so a user's own files survive.
;  * The running agent is asked to quit (--quit) before files are replaced;
;    taskkill is only the fallback, so no ghost tray icon is left behind.

Unicode True
SetCompressor /SOLID lzma
SetCompressorDictSize 64
RequestExecutionLevel user

!include "MUI2.nsh"
!include "FileFunc.nsh"
!include "LogicLib.nsh"

!ifndef APP_VERSION
  !define APP_VERSION "0.2.0"
!endif
!ifndef PUBLISH_DIR
  !define PUBLISH_DIR "..\dist\publish"
!endif
!ifndef MANIFEST
  !define MANIFEST "..\dist\install-manifest.txt"
!endif
!ifndef OUT_FILE
  !define OUT_FILE "..\dist\AI-CreditPulse-Setup-${APP_VERSION}.exe"
!endif
!ifndef APP_ICON
  !define APP_ICON "..\src\AICreditPulse.App\Assets\app.ico"
!endif

!define APP_NAME "AI CreditPulse"
!define APP_FOLDER "AI CreditPulse"
!define APP_PUBLISHER "AI CreditPulse"
!define APP_EXE "AICreditPulse.exe"
!define APP_ID "AICreditPulse"
!define UNINST_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APP_ID}"
!define RUN_KEY "Software\Microsoft\Windows\CurrentVersion\Run"
!define APPROVED_KEY "Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"
!define APP_REG_KEY "Software\${APP_ID}"
!define MANIFEST_NAME "install-manifest.txt"

Name "${APP_NAME}"
Caption "${APP_NAME} ${APP_VERSION} Setup"
OutFile "${OUT_FILE}"
InstallDir "$LOCALAPPDATA\Programs\${APP_FOLDER}"
InstallDirRegKey HKCU "${APP_REG_KEY}" "InstallDir"
BrandingText "${APP_NAME} ${APP_VERSION}"

VIProductVersion "${APP_VERSION}.0"
VIAddVersionKey "ProductName" "${APP_NAME}"
VIAddVersionKey "CompanyName" "${APP_PUBLISHER}"
VIAddVersionKey "FileDescription" "${APP_NAME} Setup"
VIAddVersionKey "FileVersion" "${APP_VERSION}.0"
VIAddVersionKey "ProductVersion" "${APP_VERSION}.0"
VIAddVersionKey "LegalCopyright" "${APP_PUBLISHER}"

!define MUI_ICON "${APP_ICON}"
!define MUI_UNICON "${APP_ICON}"
!define MUI_ABORTWARNING
!define MUI_WELCOMEPAGE_TITLE "Install ${APP_NAME}"
!define MUI_WELCOMEPAGE_TEXT "This installs the ${APP_NAME} tray agent for your Windows account.$\r$\n$\r$\nIt shows the remaining AI credit across Claude, Codex, OpenRouter, DeepSeek, Z.ai, OpenCode, CommandCode, Nous and ILMU. Keys stay on this PC in %LOCALAPPDATA%\${APP_FOLDER}\.env."
!define MUI_DIRECTORYPAGE_TEXT_TOP "${APP_NAME} is installed into its own '${APP_FOLDER}' folder. If you choose another location, that folder is created inside it."
!define MUI_FINISHPAGE_RUN "$INSTDIR\${APP_EXE}"
!define MUI_FINISHPAGE_RUN_PARAMETERS "--open"
!define MUI_FINISHPAGE_RUN_TEXT "Launch ${APP_NAME}"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_COMPONENTS
!define MUI_PAGE_CUSTOMFUNCTION_LEAVE DirectoryLeave
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "English"

; ------------------------------------------------------------ shared helpers
; Defined once for the installer and once (un.) for the uninstaller.

!macro DEFINE_HELPERS UN

; Asks a running agent to quit, waits up to 3 s, then force-kills this user's
; copy only as a fallback.
Function ${UN}StopAgent
  Push $R7
  Push $R8
  Push $R9
  IfFileExists "$INSTDIR\${APP_EXE}" 0 +2
    ExecWait '"$INSTDIR\${APP_EXE}" --quit'
  StrCpy $R9 0
  wait_loop:
    nsExec::ExecToStack 'cmd.exe /d /c tasklist /FI "IMAGENAME eq ${APP_EXE}" /FI "USERNAME eq %USERNAME%" /NH | find /I "${APP_EXE}"'
    Pop $R8
    Pop $R7
    StrCmp $R8 "0" 0 stopped
    IntOp $R9 $R9 + 1
    IntCmp $R9 6 force_kill
    Sleep 500
    Goto wait_loop
  force_kill:
    nsExec::ExecToLog 'cmd.exe /d /c taskkill /F /IM "${APP_EXE}" /FI "USERNAME eq %USERNAME%"'
    Sleep 300
  stopped:
  Pop $R9
  Pop $R8
  Pop $R7
FunctionEnd

; Deletes exactly the paths listed in $INSTDIR\install-manifest.txt.
; Lines are relative paths; a trailing "\" marks a directory (removed only if
; empty). Absolute paths, drive letters and ".." are refused.
Function ${UN}RemoveManifestFiles
  Push $R0
  Push $R1
  Push $R2
  Push $R3
  Push $R4
  IfFileExists "$INSTDIR\${MANIFEST_NAME}" 0 done
  ClearErrors
  FileOpen $R0 "$INSTDIR\${MANIFEST_NAME}" r
  IfErrors done
  read_line:
    ClearErrors
    FileRead $R0 $R1
    IfErrors close_file
  strip:
    StrCpy $R2 $R1 1 -1
    StrCmp $R2 "$\r" trim
    StrCmp $R2 "$\n" trim
    Goto stripped
  trim:
    StrCpy $R1 $R1 -1
    Goto strip
  stripped:
    StrCmp $R1 "" read_line
    StrCpy $R2 $R1 1
    StrCmp $R2 "\" read_line
    StrCmp $R2 "/" read_line
    ; scan for ":" and ".." anywhere in the line
    StrCpy $R3 0
  scan:
    StrCpy $R2 $R1 1 $R3
    StrCmp $R2 "" scan_ok
    StrCmp $R2 ":" read_line
    StrCpy $R4 $R1 2 $R3
    StrCmp $R4 ".." read_line
    IntOp $R3 $R3 + 1
    Goto scan
  scan_ok:
    StrCpy $R2 $R1 1 -1
    StrCmp $R2 "\" is_dir
    Delete "$INSTDIR\$R1"
    Goto read_line
  is_dir:
    StrCpy $R1 $R1 -1
    RMDir "$INSTDIR\$R1"
    Goto read_line
  close_file:
    FileClose $R0
    Delete "$INSTDIR\${MANIFEST_NAME}"
  done:
  Pop $R4
  Pop $R3
  Pop $R2
  Pop $R1
  Pop $R0
FunctionEnd

!macroend

!insertmacro DEFINE_HELPERS ""
!insertmacro DEFINE_HELPERS "un."

; Whatever folder the user picks, install into our own subfolder of it.
Function EnsureAppSubdir
  ${GetFileName} "$INSTDIR" $0
  StrCmp $0 "${APP_FOLDER}" +2
    StrCpy $INSTDIR "$INSTDIR\${APP_FOLDER}"
FunctionEnd

Function DirectoryLeave
  Call EnsureAppSubdir
FunctionEnd

Function .onInit
  SetShellVarContext current
  Call EnsureAppSubdir
FunctionEnd

Function un.onInit
  SetShellVarContext current
FunctionEnd

; ---------------------------------------------------------------- install

Section "AI CreditPulse (required)" SecApp
  SectionIn RO
  Call EnsureAppSubdir

  ; Upgrade: stop the old agent, then remove exactly the files the previous
  ; version installed (no stale assemblies, no recursive delete).
  Call StopAgent
  Call RemoveManifestFiles
  ; Rev. 1 preview was a single-file EXE without a manifest.
  Delete "$INSTDIR\${APP_EXE}"

  SetOutPath "$INSTDIR"
  File /r "${PUBLISH_DIR}\*.*"
  File "/oname=${MANIFEST_NAME}" "${MANIFEST}"
  WriteUninstaller "$INSTDIR\Uninstall.exe"

  WriteRegStr HKCU "${APP_REG_KEY}" "InstallDir" "$INSTDIR"

  WriteRegStr HKCU "${UNINST_KEY}" "DisplayName" "${APP_NAME}"
  WriteRegStr HKCU "${UNINST_KEY}" "DisplayVersion" "${APP_VERSION}"
  WriteRegStr HKCU "${UNINST_KEY}" "Publisher" "${APP_PUBLISHER}"
  WriteRegStr HKCU "${UNINST_KEY}" "DisplayIcon" "$INSTDIR\${APP_EXE},0"
  WriteRegStr HKCU "${UNINST_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINST_KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${UNINST_KEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "${UNINST_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINST_KEY}" "NoRepair" 1

  ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
  IntFmt $0 "0x%08X" $0
  WriteRegDWORD HKCU "${UNINST_KEY}" "EstimatedSize" "$0"

  ; Startup is not removed when its component is unchecked: the app's own
  ; General toggle is authoritative and an upgrade must not silently disable a
  ; user's existing choice.
SectionEnd

Section "Start Menu shortcut" SecStartMenu
  SetShellVarContext current
  CreateDirectory "$SMPROGRAMS\${APP_FOLDER}"
  CreateShortCut "$SMPROGRAMS\${APP_FOLDER}\AI CreditPulse.lnk" "$INSTDIR\${APP_EXE}" "--open"
  CreateShortCut "$SMPROGRAMS\${APP_FOLDER}\Uninstall AI CreditPulse.lnk" "$INSTDIR\Uninstall.exe"
SectionEnd

Section /o "Desktop shortcut" SecDesktop
  SetShellVarContext current
  CreateShortCut "$DESKTOP\AI CreditPulse.lnk" "$INSTDIR\${APP_EXE}" "--open"
SectionEnd

Section /o "Start with Windows" SecStartup
  WriteRegStr HKCU "${RUN_KEY}" "AI CreditPulse" '"$INSTDIR\${APP_EXE}" --autostart'
  ; Clear a previous Windows-Settings disable so the checked option works.
  DeleteRegValue HKCU "${APPROVED_KEY}" "AI CreditPulse"
SectionEnd

!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
  !insertmacro MUI_DESCRIPTION_TEXT ${SecApp} "The tray agent, provider adapters and local key store."
  !insertmacro MUI_DESCRIPTION_TEXT ${SecStartMenu} "Add AI CreditPulse to the Start menu."
  !insertmacro MUI_DESCRIPTION_TEXT ${SecDesktop} "Add a desktop shortcut."
  !insertmacro MUI_DESCRIPTION_TEXT ${SecStartup} "Start the tray gauge automatically when you sign in. You can change this later in the app or in Settings → Apps → Startup."
!insertmacro MUI_FUNCTION_DESCRIPTION_END

; -------------------------------------------------------------- uninstall

Section "Uninstall"
  SetShellVarContext current

  Call un.StopAgent

  Delete "$DESKTOP\AI CreditPulse.lnk"
  Delete "$SMPROGRAMS\${APP_FOLDER}\AI CreditPulse.lnk"
  Delete "$SMPROGRAMS\${APP_FOLDER}\Uninstall AI CreditPulse.lnk"
  RMDir "$SMPROGRAMS\${APP_FOLDER}"

  DeleteRegValue HKCU "${RUN_KEY}" "AI CreditPulse"
  DeleteRegValue HKCU "${APPROVED_KEY}" "AI CreditPulse"
  DeleteRegKey HKCU "${APP_REG_KEY}"
  DeleteRegKey HKCU "${UNINST_KEY}"

  ; Only what we installed; directories only if they are now empty.
  Call un.RemoveManifestFiles
  Delete "$INSTDIR\${APP_EXE}"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"

  ; Silent uninstall (/S) always keeps user data: there is nobody to answer the
  ; prompt, and deleting keys must never be an implicit default.
  IfSilent keep_user_data
  MessageBox MB_YESNO|MB_ICONQUESTION|MB_DEFBUTTON2 \
    "Also delete your saved API keys and settings?$\r$\n$\r$\nThis removes %LOCALAPPDATA%\${APP_FOLDER} (the .env file, custom providers and preferences). Choose No to keep them for a future reinstall." \
    IDNO keep_user_data
  ; The data folder holds only files this app creates.
  RMDir /r "$LOCALAPPDATA\${APP_FOLDER}"
  RMDir /r "$LOCALAPPDATA\AI Credit Pulse"
  keep_user_data:
SectionEnd
