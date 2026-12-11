; GitSplice installer (NSIS 3, builds on Windows or Linux with makensis)
; makensis -DVERSION=0.2.0 -DSRCDIR=<publish dir> -DOUTFILE=<setup.exe> installer/GitSplice.nsi

Unicode true
!include "MUI2.nsh"
!include "FileFunc.nsh"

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

Name "${APPNAME} ${VERSION}"
OutFile "${OUTFILE}"
InstallDir "$LOCALAPPDATA\Programs\${APPNAME}"
InstallDirRegKey HKCU "Software\${APPNAME}" "InstallDir"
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

!define MUI_ICON "..\src\GitSplice.App\Assets\gitsplice.ico"
!define MUI_UNICON "..\src\GitSplice.App\Assets\gitsplice.ico"
!define MUI_ABORTWARNING
!define MUI_COMPONENTSPAGE_SMALLDESC
!define MUI_FINISHPAGE_RUN "$INSTDIR\${EXE}"

!insertmacro MUI_PAGE_WELCOME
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

Function .onInit
  !insertmacro MUI_LANGDLL_DISPLAY
FunctionEnd

Section "!$(SecApp)" SEC_APP
  SectionIn RO
  SetOutPath "$INSTDIR"
retry:
  ClearErrors
  IfFileExists "$INSTDIR\${EXE}" 0 +3
    Delete "$INSTDIR\${EXE}"
    IfErrors 0 +2
      MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "$(Running)" IDRETRY retry IDCANCEL abort
  File "${SRCDIR}\${EXE}"
  File "..\src\GitSplice.App\Assets\gitsplice.ico"
  WriteUninstaller "$INSTDIR\Uninstall.exe"

  WriteRegStr HKCU "Software\${APPNAME}" "InstallDir" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTKEY}" "DisplayName" "${APPNAME}"
  WriteRegStr HKCU "${UNINSTKEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${UNINSTKEY}" "Publisher" "${PUBLISHER}"
  WriteRegStr HKCU "${UNINSTKEY}" "DisplayIcon" "$INSTDIR\${EXE}"
  WriteRegStr HKCU "${UNINSTKEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTKEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${UNINSTKEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "${UNINSTKEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINSTKEY}" "NoRepair" 1
  ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
  IntFmt $0 "0x%08X" $0
  WriteRegDWORD HKCU "${UNINSTKEY}" "EstimatedSize" "$0"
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
  WriteRegStr HKCU "Software\Classes\Directory\shell\${APPNAME}" "" "$(CtxText)"
  WriteRegStr HKCU "Software\Classes\Directory\shell\${APPNAME}" "Icon" '"$INSTDIR\${EXE}",0'
  WriteRegStr HKCU "Software\Classes\Directory\shell\${APPNAME}\command" "" '"$INSTDIR\${EXE}" "%1"'
  ; Right-click on the empty area inside a folder
  WriteRegStr HKCU "Software\Classes\Directory\Background\shell\${APPNAME}" "" "$(CtxText)"
  WriteRegStr HKCU "Software\Classes\Directory\Background\shell\${APPNAME}" "Icon" '"$INSTDIR\${EXE}",0'
  WriteRegStr HKCU "Software\Classes\Directory\Background\shell\${APPNAME}\command" "" '"$INSTDIR\${EXE}" "%V"'
SectionEnd

Section "Uninstall"
  Delete "$INSTDIR\${EXE}"
  Delete "$INSTDIR\gitsplice.ico"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
  Delete "$SMPROGRAMS\${APPNAME}.lnk"
  Delete "$DESKTOP\${APPNAME}.lnk"
  DeleteRegKey HKCU "Software\Classes\Directory\shell\${APPNAME}"
  DeleteRegKey HKCU "Software\Classes\Directory\Background\shell\${APPNAME}"
  DeleteRegKey HKCU "${UNINSTKEY}"
  DeleteRegKey HKCU "Software\${APPNAME}"
  ; Settings in %APPDATA%\GitSplice are kept on purpose.
SectionEnd
