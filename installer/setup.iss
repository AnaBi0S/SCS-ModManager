; Установщик SCS Mod Manager для Inno Setup. Собирает publish.ps1, он передаёт AppVersion.
#ifndef AppVersion
  #error Run publish.ps1, it passes AppVersion
#endif
#define AppName "SCS Mod Manager"
#define Author "AnaBiOS"
#define GitHub "https://github.com/AnaBi0S"

[Setup]
; По AppId Windows узнаёт программу при обновлении, менять его нельзя
AppId={{6E0B7C52-3F0B-4B0C-9C1D-5A7E2B94D1F6}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#Author}
AppPublisherURL={#GitHub}
AppSupportURL={#GitHub}
AppCopyright=Copyright (c) 2026 {#Author}
VersionInfoVersion={#AppVersion}
VersionInfoDescription={#AppName} Setup
DefaultDirName={autopf}\{#AppName}
DisableDirPage=no
DisableProgramGroupPage=yes
; Без прав администратора: ставится для текущего пользователя
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
AppMutex=ScsModManager
SetupIconFile=..\src\ScsModManager.App\app.ico
UninstallDisplayIcon={app}\ScsModManager.exe
UninstallDisplayName={#AppName}
WizardStyle=modern dynamic
; Рисунок на последней странице, его делает side.ps1
WizardImageFile=side-164.png,side-246.png,side-328.png,side-492.png
WizardImageFileDynamicDark=side-164.png,side-246.png,side-328.png,side-492.png
; Иконка в правом верхнем углу, размеры для масштаба экрана 100-300%
WizardSmallImageFile=icon-58.png,icon-87.png,icon-116.png,icon-174.png
WizardSmallImageFileDynamicDark=icon-58.png,icon-87.png,icon-116.png,icon-174.png
Compression=lzma2/max
SolidCompression=yes
OutputDir=..\release
OutputBaseFilename=SCS-Mod-Manager-Setup-{#AppVersion}

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"

[Messages]
en.ConfirmUninstall=Remove %1?%n%nInstalled mods and the changed ground sharpness stay in the game. To undo them, first use "Remove all mods" and the "Ground" tab in the program.%n%nCopies of mods and original game files are kept in %%LOCALAPPDATA%%\ScsModManager.
ru.ConfirmUninstall=Удалить %1?%n%nУстановленные моды и изменённая чёткость земли останутся в игре. Чтобы их убрать, сначала нажмите в программе «Удалить все моды» и верните землю на вкладке «Земля».%n%nКопии модов и оригиналы файлов игры сохранятся в %%LOCALAPPDATA%%\ScsModManager.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"

[InstallDelete]
; При обновлении убрать только прежний .NET, чтобы рядом не лежали две версии
Type: filesandordirs; Name: "{app}\runtime\host\fxr"
Type: filesandordirs; Name: "{app}\runtime\shared\Microsoft.NETCore.App"
Type: filesandordirs; Name: "{app}\runtime\shared\Microsoft.WindowsDesktop.App"

[Files]
Source: "..\dist-portable\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\ScsModManager.exe"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\ScsModManager.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\ScsModManager.exe"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent