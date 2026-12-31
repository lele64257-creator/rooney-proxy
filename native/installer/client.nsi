Unicode true
!include "MUI2.nsh"
!include "LogicLib.nsh"
!ifndef VERSION
!define VERSION "4.9.0-rust.2"
!endif
Name "Rooney's Proxy Native"
OutFile "..\..\dist\RooneyProxyNative-Setup-${VERSION}.exe"
InstallDir "$LOCALAPPDATA\Programs\RooneyProxyNative"
InstallDirRegKey HKCU "Software\RooneyProxyNative" "InstallDir"
RequestExecutionLevel user
!define MUI_ABORTWARNING
!define MUI_ICON "..\assets\Rooney.ico"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\RooneyProxyNative.exe"
!define MUI_FINISHPAGE_RUN_TEXT "安装完成后打开客户端"
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"
!insertmacro MUI_LANGUAGE "English"
Function .onInit
  System::Call 'kernel32::OpenMutexW(i 0x100000, i 0, w "Local\RooneyProxyUI") p .r0'
  ${If} $0 != 0
    System::Call 'kernel32::CloseHandle(p r0)'
    MessageBox MB_OK|MB_ICONEXCLAMATION "请先从系统托盘退出 Rooney's Proxy，再运行安装程序。"
    Abort
  ${EndIf}
FunctionEnd
Section "客户端（必选）" Main
  SectionIn RO
  SetOutPath "$INSTDIR"
  File "..\package\RooneyProxyNative.exe"
  File "..\package\Rooney.ico"
  File "..\package\Mihomo.zip"
  File "..\package\Mihomo-source.zip"
  File "..\package\Mihomo-LICENSE.txt"
  File "..\package\Slint-LICENSE.md"
  File "..\package\NotoSansSC-OFL.txt"
  File "..\package\THIRD-PARTY-NOTICES.txt"
  File "..\package\LICENSE.txt"
  File "..\package\README.txt"
  WriteRegStr HKCU "Software\RooneyProxyNative" "InstallDir" "$INSTDIR"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\RooneyProxyNative" "DisplayName" "Rooney's Proxy Native"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\RooneyProxyNative" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\RooneyProxyNative" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\RooneyProxyNative" "DisplayIcon" "$INSTDIR\RooneyProxyNative.exe"
  CreateDirectory "$SMPROGRAMS\Rooney's Proxy Native"
  CreateShortcut "$SMPROGRAMS\Rooney's Proxy Native\Rooney's Proxy.lnk" "$INSTDIR\RooneyProxyNative.exe"
SectionEnd
Section "创建桌面快捷方式" Desktop
  CreateShortcut "$DESKTOP\Rooney's Proxy Native.lnk" "$INSTDIR\RooneyProxyNative.exe"
SectionEnd
Function un.onInit
  System::Call 'kernel32::OpenMutexW(i 0x100000, i 0, w "Local\RooneyProxyUI") p .r0'
  ${If} $0 != 0
    System::Call 'kernel32::CloseHandle(p r0)'
    MessageBox MB_OK|MB_ICONEXCLAMATION "请先退出客户端并断开代理，再卸载。"
    Abort
  ${EndIf}
FunctionEnd
Section "Uninstall"
  Delete "$DESKTOP\Rooney's Proxy Native.lnk"
  RMDir /r "$SMPROGRAMS\Rooney's Proxy Native"
  DeleteRegValue HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "RooneyProxyNative"
  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\RooneyProxyNative"
  DeleteRegKey HKCU "Software\RooneyProxyNative"
  RMDir /r "$INSTDIR"
SectionEnd
