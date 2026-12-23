; Установщик VISIT Project Pro (Inno Setup 7). Сначала выполните публикацию: scripts\build.ps1
#define AppName "VISIT Project Pro"
#define Source "..\artifacts\publish\win-x64"
#define AppVersion GetVersionNumbersString(Source + "\VisitProjectPro.exe")

[Setup]
AppId={{6B1E3C52-7E0B-4C1B-9E57-2B7B0B6E51A4}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=VISIT SERVICE
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ChangesAssociations=yes
CloseApplications=yes
OutputDir=..\artifacts\installer
OutputBaseFilename=VISIT_Project_Pro_Setup_x64
SetupIconFile=..\src\Visit.Desktop\app.ico
UninstallDisplayIcon={app}\VisitProjectPro.exe
UninstallDisplayName={#AppName}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern

[Languages]
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "kk"; MessagesFile: "compiler:Languages\Russian.isl,Kazakh.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
ru.ProjectFile=Проект {#AppName}
kk.ProjectFile={#AppName} жобасы
en.ProjectFile={#AppName} project

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[InstallDelete]
; При обновлении убираются библиотеки прежней версии. Проекты и данные пользователя лежат вне {app}.
Type: files; Name: "{app}\*.dll"
; Библиотеки распознавания речи версий 0.9–1.0: помощника в программе больше нет.
Type: filesandordirs; Name: "{app}\runtimes"

[Files]
Source: "{#Source}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs
; Только нейтральные образцы: проекты проверок с тестовыми ценами лежат в архиве выпуска, но не устанавливаются.
Source: "..\samples\installer\*.visit"; DestDir: "{app}\samples"; Flags: ignoreversion
Source: "..\docs\USER_GUIDE.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\docs\THIRD_PARTY_NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\VisitProjectPro.exe"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\VisitProjectPro.exe"; Tasks: desktopicon

[Registry]
Root: HKA; Subkey: "Software\Classes\.visit"; ValueType: string; ValueData: "VisitProjectPro.Project"; Flags: uninsdeletevalue
Root: HKA; Subkey: "Software\Classes\VisitProjectPro.Project"; ValueType: string; ValueData: "{cm:ProjectFile}"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\VisitProjectPro.Project\DefaultIcon"; ValueType: string; ValueData: "{app}\VisitProjectPro.exe,0"
Root: HKA; Subkey: "Software\Classes\VisitProjectPro.Project\shell\open\command"; ValueType: string; ValueData: """{app}\VisitProjectPro.exe"" ""%1"""

[Run]
Filename: "{app}\VisitProjectPro.exe"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
