; VoiceBalabolka Inno Setup Script
; publish-release.ps1 연동 또는 Inno Setup IDE에서 직접 컴파일 가능
#ifndef VersionTag
  #define VersionTag "V100"
#endif
#ifndef AppVer
  #define AppVer "1.0.0"
#endif

[Setup]
; ⚠️ AppId는 버전이 올라가도 절대 변경하지 마세요 (기존 설치 덮어쓰기 업데이트 유지용)
AppId={{9A4D2F81-6E3B-4C7A-8B15-3F9E2D4C1A08}
AppName=VoiceBalabolka
AppVersion={#AppVer}
AppVerName=VoiceBalabolka {#VersionTag}
AppPublisher=VoiceBalabolka
DefaultDirName={localappdata}\Programs\VoiceBalabolka
DefaultGroupName=VoiceBalabolka
AllowNoIcons=yes
OutputDir=.\release
OutputBaseFilename=VoiceBalabolkaSetup_{#VersionTag}
UninstallDisplayIcon={app}\VoiceBalabolka.exe
Compression=none
SolidCompression=no
WizardStyle=modern
PrivilegesRequired=lowest
CloseApplications=yes
CloseApplicationsFilter=VoiceBalabolka.exe
RestartApplications=no
DisableProgramGroupPage=yes
UsePreviousAppDir=yes
VersionInfoVersion={#AppVer}.0
VersionInfoCompany=VoiceBalabolka
VersionInfoDescription=VoiceBalabolka Setup

[Languages]
Name: "korean"; MessagesFile: "compiler:Languages\Korean.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
; publish-release.ps1이 생성한 stage 폴더의 모든 배포 파일을 설치 경로로 복사 (기존 Config\ 폴더는 보존됨)
Source: ".\release\stage_{#VersionTag}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\VoiceBalabolka"; Filename: "{app}\VoiceBalabolka.exe"
Name: "{group}\{cm:UninstallProgram,VoiceBalabolka}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\VoiceBalabolka"; Filename: "{app}\VoiceBalabolka.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\VoiceBalabolka.exe"; Description: "{cm:LaunchProgram,VoiceBalabolka}"; Flags: nowait postinstall skipifsilent
