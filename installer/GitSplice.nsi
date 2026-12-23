; GitSplice installer (NSIS 3, builds on Windows or Linux with makensis)
; makensis -DVERSION=0.5.0 -DSRCDIR=<publish dir> -DOUTFILE=<setup.exe> installer/GitSplice.nsi
;
; Install scope
;   "Just for me"     -> %LOCALAPPDATA%\Programs\GitSplice, HKCU, no admin rights needed.
;   "All users"       -> %ProgramFiles%\GitSplice, HKLM, asks for administrator rights (UAC).
; The installer always starts without elevation. When "All users" is chosen it starts an
; elevated copy of itself with /ALLUSERS and waits for it, so the UAC prompt only appears
; for the scope that needs it.
;
; Command line (also used by winget and by the in-app updater)
;   /S                 silent
;   /CURRENTUSER       install just for the current user (default)
;   /ALLUSERS          install for all users
;   /D=<path>          install folder (must be last, NSIS rule)
;   /RELAUNCH          start GitSplice after a silent install (used by the updater)

Unicode true
!include "MUI2.nsh"
!include "FileFunc.nsh"
!include "LogicLib.nsh"
!include "nsDialogs.nsh"
!include "x64.nsh"

!ifndef VERSION
  !define VERSION "0.0.0"
!endif
!ifndef SRCDIR
  !define SRCDIR "..\publish\win-x64"
!endif
!ifndef OUTFILE
  !define OUTFILE "GitSplice-Setup-${VERSION}.exe"
!endif

!define APPNAME "GitSplice"
!define PUBLISHER "Speedyjet"
!define EXE "GitSplice.exe"
!define UNINSTKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APPNAME}"
!define APPKEY "Software\${APPNAME}"
!define SCOPE_FILE "install-scope.txt"

Name "${APPNAME} ${VERSION}"
OutFile "${OUTFILE}"
RequestExecutionLevel user
SetCompressor /SOLID lzma
BrandingText "${APPNAME} ${VERSION}"

VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "${APPNAME}"
VIAddVersionKey "CompanyName" "${PUBLISHER}"
VIAddVersionKey "FileDescription" "${APPNAME} Setup"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "LegalCopyright" "© 2026 ${PUBLISHER}"

Var InstallForAllUsers      ; 1 = all users, 0 = current user
Var IsAdmin                 ; 1 when the process already runs elevated
Var ScopeRadioCurrentUser
Var ScopeRadioAllUsers

!define MUI_ICON "..\src\GitSplice.App\Assets\gitsplice.ico"
!define MUI_UNICON "..\src\GitSplice.App\Assets\gitsplice.ico"
!define MUI_ABORTWARNING
!define MUI_COMPONENTSPAGE_SMALLDESC
!define MUI_FINISHPAGE_RUN "$INSTDIR\${EXE}"
!define MUI_FINISHPAGE_RUN_FUNCTION RunAppWithoutElevation

!define MUI_PAGE_CUSTOMFUNCTION_PRE SkipPageInElevatedCopy
!insertmacro MUI_PAGE_WELCOME
Page custom ScopePageCreate ScopePageLeave
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "Russian"
!insertmacro MUI_LANGUAGE "English"

LangString SecApp ${LANG_RUSSIAN} "GitSplice (обязательно)"
LangString SecApp ${LANG_ENGLISH} "GitSplice (required)"
LangString SecStart ${LANG_RUSSIAN} "Ярлык в меню «Пуск»"
LangString SecStart ${LANG_ENGLISH} "Start menu shortcut"
LangString SecDesk ${LANG_RUSSIAN} "Ярлык на рабочем столе"
LangString SecDesk ${LANG_ENGLISH} "Desktop shortcut"
LangString SecCtx ${LANG_RUSSIAN} "«Открыть в GitSplice» в меню папок Проводника"
LangString SecCtx ${LANG_ENGLISH} "'Open in GitSplice' in Explorer folder menu"
LangString CtxText ${LANG_RUSSIAN} "Открыть в GitSplice"
LangString CtxText ${LANG_ENGLISH} "Open in GitSplice"
LangString Running ${LANG_RUSSIAN} "GitSplice запущен. Закройте его и нажмите «Повтор»."
LangString Running ${LANG_ENGLISH} "GitSplice is running. Close it and press Retry."
LangString ScopeTitle ${LANG_RUSSIAN} "Для кого установить GitSplice"
LangString ScopeTitle ${LANG_ENGLISH} "Who should GitSplice be installed for"
LangString ScopeSubtitle ${LANG_RUSSIAN} "От этого зависит папка установки и нужны ли права администратора."
LangString ScopeSubtitle ${LANG_ENGLISH} "This decides the install folder and whether administrator rights are needed."
LangString ScopeCurrentUser ${LANG_RUSSIAN} "Только для меня (рекомендуется)$\r$\nПапка в профиле пользователя, права администратора не нужны, обновления ставятся без запросов."
LangString ScopeCurrentUser ${LANG_ENGLISH} "Just for me (recommended)$\r$\nA folder in your user profile, no administrator rights, updates install without prompts."
LangString ScopeAllUsers ${LANG_RUSSIAN} "Для всех пользователей компьютера$\r$\nПапка Program Files, нужны права администратора, обновления тоже будут их запрашивать."
LangString ScopeAllUsers ${LANG_ENGLISH} "For all users of this computer$\r$\nThe Program Files folder, needs administrator rights, updates will ask for them too."
LangString ElevationFailed ${LANG_RUSSIAN} "Не удалось получить права администратора. Установите GitSplice только для себя или запустите установщик от имени администратора."
LangString ElevationFailed ${LANG_ENGLISH} "Could not get administrator rights. Install GitSplice just for yourself, or run the installer as administrator."
LangString NeedAdminSilent ${LANG_RUSSIAN} "Для установки /ALLUSERS нужны права администратора."
LangString NeedAdminSilent ${LANG_ENGLISH} "/ALLUSERS needs administrator rights."

; ---------------------------------------------------------------- helpers

!macro DetectAdmin
  StrCpy $IsAdmin 0
  UserInfo::GetAccountType
  Pop $0
  ${If} $0 == "Admin"
    StrCpy $IsAdmin 1
  ${EndIf}
!macroend

Function ApplyScope
  ${If} $InstallForAllUsers == 1
    SetShellVarContext all
    ${If} ${RunningX64}
      StrCpy $INSTDIR "$PROGRAMFILES64\${APPNAME}"
    ${Else}
      StrCpy $INSTDIR "$PROGRAMFILES\${APPNAME}"
    ${EndIf}
  ${Else}
    SetShellVarContext current
    StrCpy $INSTDIR "$LOCALAPPDATA\Programs\${APPNAME}"
  ${EndIf}
FunctionEnd

; Starts an elevated copy of this installer for an all-users install and waits for it.
; Returns 1 in $0 when the elevated copy was started.
Function RunElevatedCopy
  StrCpy $1 "/ALLUSERS /LANGID=$LANGUAGE"
  ${If} ${Silent}
    StrCpy $1 "/S $1"
  ${EndIf}
  ${GetParameters} $2
  ${GetOptions} $2 "/RELAUNCH" $3
  ${IfNot} ${Errors}
    StrCpy $1 "$1 /RELAUNCH"
  ${EndIf}
  ClearErrors
  ExecShellWait "runas" "$EXEPATH" "$1"
  ${If} ${Errors}
    StrCpy $0 0
  ${Else}
    StrCpy $0 1
  ${EndIf}
FunctionEnd

; The finish page runs as whoever the installer runs as. After an elevated all-users install
; start the app through Explorer so it gets the normal (non-admin) token of the user.
Function RunAppWithoutElevation
  ${If} $IsAdmin == 1
    Exec '"$WINDIR\explorer.exe" "$INSTDIR\${EXE}"'
  ${Else}
    Exec '"$INSTDIR\${EXE}"'
  ${EndIf}
FunctionEnd

; The elevated copy continues where the first copy stopped, so it skips the welcome page.
Function SkipPageInElevatedCopy
  ${GetParameters} $R0
  ClearErrors
  ${GetOptions} $R0 "/ALLUSERS" $R1
  ${IfNot} ${Errors}
  ${AndIf} $IsAdmin == 1
    Abort
  ${EndIf}
FunctionEnd

; ---------------------------------------------------------------- init

Function .onInit
  ${GetParameters} $R0

  ; Language: the elevated copy receives the language picked by the first copy.
  ClearErrors
  ${GetOptions} $R0 "/LANGID=" $R1
  ${If} ${Errors}
    !insertmacro MUI_LANGDLL_DISPLAY
  ${Else}
    StrCpy $LANGUAGE $R1
  ${EndIf}

  !insertmacro DetectAdmin

  ; Default scope: keep whatever an earlier install used, otherwise current user.
  StrCpy $InstallForAllUsers 0
  ReadRegStr $R2 HKLM "${UNINSTKEY}" "InstallLocation"
  ${If} $R2 != ""
    StrCpy $InstallForAllUsers 1
  ${EndIf}

  ClearErrors
  ${GetOptions} $R0 "/ALLUSERS" $R1
  ${IfNot} ${Errors}
    StrCpy $InstallForAllUsers 1
  ${EndIf}
  ClearErrors
  ${GetOptions} $R0 "/CURRENTUSER" $R1
  ${IfNot} ${Errors}
    StrCpy $InstallForAllUsers 0
  ${EndIf}

  ; /D= sets $INSTDIR before .onInit; keep it.
  StrCpy $R3 $INSTDIR
  Call ApplyScope
  ${If} $R3 != ""
    StrCpy $INSTDIR $R3
  ${EndIf}

  ; A silent all-users install from a non-elevated process: elevate and stop here.
  ${If} ${Silent}
  ${AndIf} $InstallForAllUsers == 1
  ${AndIf} $IsAdmin == 0
    Call RunElevatedCopy
    ${If} $0 == 0
      SetErrorLevel 740 ; ERROR_ELEVATION_REQUIRED
    ${EndIf}
    Quit
  ${EndIf}
FunctionEnd

; ---------------------------------------------------------------- scope page

Function ScopePageCreate
  ; The elevated copy already knows the answer.
  ${If} $IsAdmin == 1
  ${AndIf} $InstallForAllUsers == 1
    ${GetParameters} $R0
    ClearErrors
    ${GetOptions} $R0 "/ALLUSERS" $R1
    ${IfNot} ${Errors}
      Abort
    ${EndIf}
  ${EndIf}

  !insertmacro MUI_HEADER_TEXT "$(ScopeTitle)" "$(ScopeSubtitle)"
  nsDialogs::Create 1018
  Pop $0

  ${NSD_CreateRadioButton} 0 10u 100% 36u "$(ScopeCurrentUser)"
  Pop $ScopeRadioCurrentUser
  ${NSD_AddStyle} $ScopeRadioCurrentUser ${BS_MULTILINE}|${BS_TOP}
  ${NSD_CreateRadioButton} 0 56u 100% 36u "$(ScopeAllUsers)"
  Pop $ScopeRadioAllUsers
  ${NSD_AddStyle} $ScopeRadioAllUsers ${BS_MULTILINE}|${BS_TOP}

  ${If} $InstallForAllUsers == 1
    ${NSD_Check} $ScopeRadioAllUsers
  ${Else}
    ${NSD_Check} $ScopeRadioCurrentUser
  ${EndIf}
  nsDialogs::Show
FunctionEnd

Function ScopePageLeave
  ${NSD_GetState} $ScopeRadioAllUsers $0
  ${If} $0 == ${BST_CHECKED}
    StrCpy $InstallForAllUsers 1
  ${Else}
    StrCpy $InstallForAllUsers 0
  ${EndIf}
  Call ApplyScope

  ${If} $InstallForAllUsers == 1
  ${AndIf} $IsAdmin == 0
    HideWindow
    Call RunElevatedCopy
    ${If} $0 == 1
      Quit
    ${EndIf}
    BringToFront
    MessageBox MB_ICONEXCLAMATION "$(ElevationFailed)"
    Abort
  ${EndIf}
FunctionEnd

; ---------------------------------------------------------------- sections

Section "!$(SecApp)" SEC_APP
  SectionIn RO
  SetOutPath "$INSTDIR"
  ; The updater starts this installer right before GitSplice exits, so give the old
  ; process a few seconds to release GitSplice.exe before asking (or giving up when silent).
  StrCpy $R9 0
retry:
  ClearErrors
  ${If} ${FileExists} "$INSTDIR\${EXE}"
    Delete "$INSTDIR\${EXE}"
    ${If} ${Errors}
      IntOp $R9 $R9 + 1
      ${If} $R9 < 20
        Sleep 500
        Goto retry
      ${EndIf}
      MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "$(Running)" /SD IDCANCEL IDRETRY retry IDCANCEL abort
    ${EndIf}
  ${EndIf}
  File "${SRCDIR}\${EXE}"
  File "..\src\GitSplice.App\Assets\gitsplice.ico"
  WriteUninstaller "$INSTDIR\Uninstall.exe"

  ; The app and the uninstaller read this to know the scope (the updater keeps it).
  FileOpen $0 "$INSTDIR\${SCOPE_FILE}" w
  ${If} $InstallForAllUsers == 1
    FileWrite $0 "allusers"
  ${Else}
    FileWrite $0 "currentuser"
  ${EndIf}
  FileClose $0

  ; SHCTX = HKLM for all users, HKCU for the current user (follows SetShellVarContext).
  WriteRegStr SHCTX "${APPKEY}" "InstallDir" "$INSTDIR"
  WriteRegStr SHCTX "${UNINSTKEY}" "DisplayName" "${APPNAME}"
  WriteRegStr SHCTX "${UNINSTKEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr SHCTX "${UNINSTKEY}" "Publisher" "${PUBLISHER}"
  WriteRegStr SHCTX "${UNINSTKEY}" "DisplayIcon" "$INSTDIR\${EXE}"
  WriteRegStr SHCTX "${UNINSTKEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr SHCTX "${UNINSTKEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr SHCTX "${UNINSTKEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegStr SHCTX "${UNINSTKEY}" "URLInfoAbout" "https://github.com/Speedyjet/GitSplice"
  WriteRegDWORD SHCTX "${UNINSTKEY}" "NoModify" 1
  WriteRegDWORD SHCTX "${UNINSTKEY}" "NoRepair" 1
  ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
  IntFmt $0 "0x%08X" $0
  WriteRegDWORD SHCTX "${UNINSTKEY}" "EstimatedSize" "$0"
  Goto done
abort:
  Abort
done:
SectionEnd

Section "$(SecStart)" SEC_START
  CreateShortcut "$SMPROGRAMS\${APPNAME}.lnk" "$INSTDIR\${EXE}" "" "$INSTDIR\${EXE}" 0
SectionEnd

Section /o "$(SecDesk)" SEC_DESK
  CreateShortcut "$DESKTOP\${APPNAME}.lnk" "$INSTDIR\${EXE}" "" "$INSTDIR\${EXE}" 0
SectionEnd

Section "$(SecCtx)" SEC_CTX
  ; Right-click on a folder
  WriteRegStr SHCTX "Software\Classes\Directory\shell\${APPNAME}" "" "$(CtxText)"
  WriteRegStr SHCTX "Software\Classes\Directory\shell\${APPNAME}" "Icon" '"$INSTDIR\${EXE}",0'
  WriteRegStr SHCTX "Software\Classes\Directory\shell\${APPNAME}\command" "" '"$INSTDIR\${EXE}" "%1"'
  ; Right-click on the empty area inside a folder
  WriteRegStr SHCTX "Software\Classes\Directory\Background\shell\${APPNAME}" "" "$(CtxText)"
  WriteRegStr SHCTX "Software\Classes\Directory\Background\shell\${APPNAME}" "Icon" '"$INSTDIR\${EXE}",0'
  WriteRegStr SHCTX "Software\Classes\Directory\Background\shell\${APPNAME}\command" "" '"$INSTDIR\${EXE}" "%V"'
SectionEnd

Function .onInstSuccess
  ${If} ${Silent}
    ${GetParameters} $R0
    ClearErrors
    ${GetOptions} $R0 "/RELAUNCH" $R1
    ${IfNot} ${Errors}
      Call RunAppWithoutElevation
    ${EndIf}
  ${EndIf}
FunctionEnd

; ---------------------------------------------------------------- uninstall

Function un.onInit
  !insertmacro DetectAdmin
  StrCpy $InstallForAllUsers 0
  ClearErrors
  FileOpen $0 "$INSTDIR\${SCOPE_FILE}" r
  ${IfNot} ${Errors}
    FileRead $0 $1
    FileClose $0
    ${If} $1 == "allusers"
      StrCpy $InstallForAllUsers 1
    ${EndIf}
  ${EndIf}

  ${If} $InstallForAllUsers == 1
    SetShellVarContext all
    ${If} $IsAdmin == 0
      ; Start the real uninstaller elevated; this temporary copy just exits.
      ${If} ${Silent}
        ExecShell "runas" "$INSTDIR\Uninstall.exe" "/S"
      ${Else}
        ExecShell "runas" "$INSTDIR\Uninstall.exe"
      ${EndIf}
      Quit
    ${EndIf}
  ${Else}
    SetShellVarContext current
  ${EndIf}
FunctionEnd

Section "Uninstall"
  ; GitSplice.exe cannot be deleted while GitSplice is running. Do this first and stop
  ; before touching anything else, so a cancelled uninstall leaves a working install.
  StrCpy $R9 0
uninstall_retry:
  ClearErrors
  ${If} ${FileExists} "$INSTDIR\${EXE}"
    Delete "$INSTDIR\${EXE}"
    ${If} ${Errors}
      IntOp $R9 $R9 + 1
      ${If} $R9 < 10
        Sleep 500
        Goto uninstall_retry
      ${EndIf}
      MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "$(Running)" /SD IDCANCEL IDRETRY uninstall_retry
      ; Cancel (or silent): nothing was removed yet.
      SetErrorLevel 2
      Abort "$(Running)"
    ${EndIf}
  ${EndIf}
  Delete "$INSTDIR\gitsplice.ico"
  Delete "$INSTDIR\${SCOPE_FILE}"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
  Delete "$SMPROGRAMS\${APPNAME}.lnk"
  Delete "$DESKTOP\${APPNAME}.lnk"
  DeleteRegKey SHCTX "Software\Classes\Directory\shell\${APPNAME}"
  DeleteRegKey SHCTX "Software\Classes\Directory\Background\shell\${APPNAME}"
  DeleteRegKey SHCTX "${UNINSTKEY}"
  DeleteRegKey SHCTX "${APPKEY}"
  ; Settings in %APPDATA%\GitSplice are kept on purpose.
SectionEnd
