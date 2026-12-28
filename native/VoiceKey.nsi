Unicode true
RequestExecutionLevel user
!include "MUI2.nsh"
!include "x64.nsh"
!include "FileFunc.nsh"
!define MUI_ICON "VoiceKey.ico"
!define MUI_UNICON "VoiceKey.ico"
!define UNKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\VoiceKeyNative"
Name "VoiceKey"
!ifndef SETUP_OUT
  !define SETUP_OUT "out\VoiceKey-Setup.exe"
!endif
OutFile "${SETUP_OUT}"
InstallDir "$LOCALAPPDATA\Programs\VoiceKey"
InstallDirRegKey HKCU "${UNKEY}" "InstallLocation"
SetCompressor /SOLID lzma
BrandingText "VoiceKey · 0.1.10"
VIProductVersion "0.1.10.0"
VIAddVersionKey "ProductName" "VoiceKey"
VIAddVersionKey "FileDescription" "VoiceKey Setup"
VIAddVersionKey "FileVersion" "0.1.10"
VIAddVersionKey "LegalCopyright" "VoiceKey"
!define MUI_WELCOMEPAGE_TITLE "Установка VoiceKey"
!define MUI_WELCOMEPAGE_TEXT "Голосовой ввод для Windows x64.$\r$\n$\r$\nВыберите модель при первом запуске. VoiceKey загрузит движок с GitHub и модель с Hugging Face. После загрузки для локальной диктовки интернет не нужен."
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\VoiceKey.exe"
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "Russian"
Var UpdatePid

Function .onInit
  ${GetParameters} $0
  ClearErrors
  ${GetOptions} $0 "/UPDATEPID=" $UpdatePid
  ${If} $UpdatePid != ""
    System::Call 'kernel32::OpenProcess(i 0x00100000, i 0, i $UpdatePid) p.r1'
    ${If} $1 != 0
      System::Call 'kernel32::WaitForSingleObject(p r1, i 30000) i.r2'
      System::Call 'kernel32::CloseHandle(p r1)'
      ${If} $2 != 0
        Abort
      ${EndIf}
    ${EndIf}
  ${EndIf}
  ClearErrors
  ${GetOptions} $0 "/EXTRACT" $1
  IfErrors regular
  Return
  regular:
  System::Call 'kernel32::OpenMutexW(i 0x00100000, i 0, w "Local\VoiceKey-Dictation") p.r0'
  ${If} $0 != 0
    System::Call 'kernel32::CloseHandle(p r0)'
    MessageBox MB_ICONSTOP "VoiceKey запущен. Закройте его и повторите установку."
    Abort
  ${EndIf}
  ${IfNot} ${IsNativeAMD64}
    MessageBox MB_ICONSTOP "Нужна Windows x64."
    Abort
  ${EndIf}
  SetRegView 64
  ReadRegDWORD $0 HKLM "SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full" "Release"
  ${If} $0 < 528040
    MessageBox MB_ICONSTOP "Необходим .NET Framework 4.8 или новее."
    Abort
  ${EndIf}
  ${DisableX64FSRedirection}
  IfFileExists "$SYSDIR\vcomp140.dll" 0 missing
  IfFileExists "$SYSDIR\msvcp140.dll" 0 missing
  IfFileExists "$SYSDIR\vcruntime140_1.dll" ready
  missing:
    ${EnableX64FSRedirection}
    MessageBox MB_YESNO "Нужен Microsoft Visual C++ Redistributable x64. Открыть загрузку с сайта Microsoft? После установки повторите запуск VoiceKey Setup." IDNO +2
    ExecShell "open" "https://aka.ms/vs/17/release/vc_redist.x64.exe"
    Abort
  ready:
  ${EnableX64FSRedirection}
FunctionEnd

Section
  SetOutPath "$INSTDIR"
  File "out\VoiceKey.exe"
  File "out\VoiceEngine.exe"
  File "out\GigaEngine.exe"
  File "out\TinyEngine.exe"
  File "out\LICENSE.tinyasr.txt"
  File "out\LICENSE.onnxruntime.txt"
  File /oname=LICENSE.txt "..\LICENSE"
  File /oname=NOTICE.txt "..\NOTICE"
  File /oname=LICENSE.whisper.cpp.txt "LICENSE"
  File /oname=LICENSE.ustno.txt "..\engine\LICENSE.ustno"
  ${GetParameters} $0
  ClearErrors
  ${GetOptions} $0 "/EXTRACT" $1
  IfErrors install
  Goto done
  install:
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  CreateShortcut "$SMPROGRAMS\VoiceKey.lnk" "$INSTDIR\VoiceKey.exe"
  SetRegView 64
  WriteRegStr HKCU "${UNKEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNKEY}" "DisplayName" "VoiceKey"
  WriteRegStr HKCU "${UNKEY}" "DisplayVersion" "0.1.10"
  WriteRegStr HKCU "${UNKEY}" "DisplayIcon" "$INSTDIR\VoiceKey.exe"
  WriteRegStr HKCU "${UNKEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegDWORD HKCU "${UNKEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNKEY}" "NoRepair" 1
  ${If} $UpdatePid != ""
    Exec '"$INSTDIR\VoiceKey.exe"'
  ${EndIf}
  done:
SectionEnd

Section "Uninstall"
  System::Call 'kernel32::OpenMutexW(i 0x00100000, i 0, w "Local\VoiceKey-Dictation") p.r0'
  ${If} $0 != 0
    System::Call 'kernel32::CloseHandle(p r0)'
    MessageBox MB_ICONSTOP "VoiceKey запущен. Закройте его и повторите удаление."
    Abort
  ${EndIf}
  SetRegView 64
  Delete "$SMPROGRAMS\VoiceKey.lnk"
  Delete "$INSTDIR\VoiceKey.exe"
  Delete "$INSTDIR\VoiceEngine.exe"
  Delete "$INSTDIR\GigaEngine.exe"
  Delete "$INSTDIR\TinyEngine.exe"
  Delete "$INSTDIR\LICENSE.tinyasr.txt"
  Delete "$INSTDIR\LICENSE.txt"
  Delete "$INSTDIR\NOTICE.txt"
  Delete "$INSTDIR\LICENSE.whisper.cpp.txt"
  Delete "$INSTDIR\LICENSE.ustno.txt"
  Delete "$INSTDIR\LICENSE.onnxruntime.txt"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
  DeleteRegKey HKCU "${UNKEY}"
  DeleteRegValue HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "VoiceKeyNative"
  IfSilent keepData
  MessageBox MB_YESNO|MB_DEFBUTTON2 "Удалить также скачанные модели, движок, словари и настройки VoiceKey?" /SD IDNO IDYES removeData IDNO keepData
  removeData:
    RMDir /r "$LOCALAPPDATA\VoiceKeyNative"
  keepData:
SectionEnd
