; Deep Translation installer script (Inno Setup 6)
; Build: ISCC.exe setup.iss   (or run ..\build.ps1 -Installer)
; 이 파일은 UTF-8 BOM으로 저장해야 한다 (한국어 문구가 들어 있다).

#define MyAppName "Deep Translation"
#ifndef MyAppVersion
#error MyAppVersion must be supplied by build.ps1
#endif
#define MyAppPublisher "DeepTranslation"
#define MyAppExeName "DeepTranslation.exe"

; 한국어 메시지 파일(Korean.isl)은 Inno Setup 6.3.0부터 기본 포함이다.
; 없는 환경(오래된 Inno Setup)에서는 한국어를 빼고 영어 설치 프로그램만 만든다 — 컴파일은 실패하지 않는다.
#define HaveKorean FileExists(CompilerPath + "Languages\Korean.isl")
#if !HaveKorean
  #pragma warning "Korean.isl not found: building an English-only installer."
#endif

[Setup]
AppId={{B7E19F3C-9C64-4C1A-A3D2-4F0E2A7C9D11}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={userpf}\Deep Translation
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir=..\dist
OutputBaseFilename=DeepTranslation-Setup-{#MyAppVersion}
SetupIconFile=..\DeepTranslation\Assets\app.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; 설치 중 라이선스(Apache-2.0)를 보여 준다
LicenseFile=..\LICENSE
; Windows 표시 언어가 영어·한국어면 묻지 않고 그 언어로, 그 밖이면 언어 선택 창을 띄운다
ShowLanguageDialog=auto

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
#if HaveKorean
Name: "korean"; MessagesFile: "compiler:Languages\Korean.isl"
#endif

[CustomMessages]
english.TaskGroup=Additional tasks:
english.TaskDesktopIcon=Create a desktop shortcut
english.TaskAutostart=Start automatically with Windows
english.AppRunningUninstall=Deep Translation is running.%n%nQuit it first: right-click its icon near the clock (tray) and choose Exit (the menu item may be shown as 종료). Then choose Retry.%n%nChoose Cancel to stop uninstalling.
english.UninstallDataLeft=These folders could not be deleted completely, probably because a file is still in use:%n%1%nDelete them yourself later if you do not need them.
english.UninstallDataPrompt=Also delete your settings and the downloaded model and engine files?%n%nThese folders will be deleted:%n%1%n%2%n%nYour own GGUF files outside these folders are not deleted.%n%nChoose No to keep them (for example, if you plan to reinstall).
#if HaveKorean
korean.TaskGroup=추가 작업:
korean.TaskDesktopIcon=바탕 화면에 바로 가기 만들기
korean.TaskAutostart=Windows 시작 시 자동 실행
korean.AppRunningUninstall=Deep Translation이 실행 중입니다.%n%n먼저 종료하세요: 시계 옆 트레이의 아이콘을 우클릭해 '종료'를 누른 뒤 '다시 시도'를 선택하세요.%n%n'취소'를 선택하면 제거하지 않습니다.
korean.UninstallDataLeft=다음 폴더를 완전히 삭제하지 못했습니다. 사용 중인 파일이 남아 있을 수 있습니다:%n%1%n필요 없으면 나중에 직접 삭제하세요.
korean.UninstallDataPrompt=설정과 내려받은 모델·엔진 파일도 삭제할까요?%n%n다음 폴더가 삭제됩니다:%n%1%n%2%n%n직접 지정한 GGUF 파일이 이 폴더 밖에 있으면 삭제되지 않습니다.%n%n다시 설치할 계획이면 '아니요'를 선택해 유지하세요.
#endif

[Tasks]
Name: "desktopicon"; Description: "{cm:TaskDesktopIcon}"; GroupDescription: "{cm:TaskGroup}"
Name: "autostart"; Description: "{cm:TaskAutostart}"; GroupDescription: "{cm:TaskGroup}"; Flags: unchecked

[Files]
Source: "..\dist\DeepTranslation.exe"; DestDir: "{app}"; Flags: ignoreversion
; 라이선스 문서도 설치 폴더에 둔다 (탐색기에서 바로 열 수 있게 LICENSE와 NOTICE는 .txt를 붙인다)
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
Source: "..\NOTICE"; DestDir: "{app}"; DestName: "NOTICE.txt"; Flags: ignoreversion
Source: "..\THIRD-PARTY-NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\Deep Translation"; Filename: "{app}\{#MyAppExeName}"
Name: "{userdesktop}\Deep Translation"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; \
    ValueName: "DeepTranslation"; ValueData: """{app}\{#MyAppExeName}"" --autostart"; \
    Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#MyAppName}}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; 설치 폴더만 지운다. 사용자 설정(%APPDATA%\DeepTranslation)과 내려받은 모델·엔진(%LOCALAPPDATA%\DeepTranslation)은
; 아래 [Code]가 제거 중에 묻고, 기본은 유지한다 — 재설치 시 그대로 쓸 수 있다.
Type: filesandordirs; Name: "{app}"

[Code]
const
  RunKeyPath = 'Software\Microsoft\Windows\CurrentVersion\Run';
  RunValueName = 'DeepTranslation';
  DataFolderName = 'DeepTranslation';
  // 앱의 단일 실행 뮤텍스 (App.xaml.cs OnStartup이 이 이름으로 만든다). CheckForMutexes는 이름을 그대로 OpenMutex에 넘긴다.
  AppMutexName = 'Local\DeepTranslation_SingleInstance';

// 제거 프로그램은 Restart Manager를 쓰지 않아 CloseApplications가 적용되지 않는다. 트레이에 상주하는 앱이 실행 중이면
// exe와 엔진·로그 파일이 잠기고, 실행 중인 앱이 settings.json을 다시 만들 수 있으므로 제거를 막는다.
// [Setup] AppMutex는 설치에도 적용되어 업데이트 때 불필요한 안내가 뜨므로 쓰지 않는다.
function InitializeUninstall(): Boolean;
begin
  Result := True;
  while CheckForMutexes(AppMutexName) do
  begin
    // 조용한 제거에서는 물을 수 없으므로 그대로 중단한다
    if UninstallSilent then
    begin
      Result := False;
      Exit;
    end;
    if SuppressibleMsgBox(CustomMessage('AppRunningUninstall'), mbError, MB_RETRYCANCEL, IDCANCEL) <> IDRETRY then
    begin
      Result := False;
      Exit;
    end;
  end;
end;

// 사용자 데이터 폴더를 지운다. 폴더 이름이 정확히 DeepTranslation일 때만 지운다 (잘못된 경로 방어).
// 지우지 못한 파일이 남았으면 False.
function DeleteDataFolder(const Dir: String): Boolean;
begin
  Result := True;
  if (Dir <> '') and (CompareText(ExtractFileName(Dir), DataFolderName) = 0) and DirExists(Dir) then
    Result := DelTree(Dir, True, True, True) and not DirExists(Dir);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  RoamingDir, LocalDir, Left: String;
begin
  if CurUninstallStep <> usPostUninstall then
    Exit;

  // 설치 때 '자동 시작'을 고르지 않았어도 앱 안에서 켠 시작 프로그램 항목이 남지 않도록 항상 지운다
  RegDeleteValue(HKCU, RunKeyPath, RunValueName);

  // 조용한 제거(/SILENT, /VERYSILENT)에서는 묻지 않고 유지한다
  if UninstallSilent then
    Exit;

  // 삭제 대상은 현재 사용자의 아래 두 폴더뿐이다. 사용자가 직접 지정한 외부 GGUF 파일은 이 폴더 밖이라 건드리지 않는다.
  RoamingDir := ExpandConstant('{userappdata}\' + DataFolderName);
  LocalDir := ExpandConstant('{localappdata}\' + DataFolderName);
  if not (DirExists(RoamingDir) or DirExists(LocalDir)) then
    Exit;

  // 기본 선택은 '아니요'(유지). /SUPPRESSMSGBOXES이면 '아니요'로 처리된다.
  if SuppressibleMsgBox(FmtMessage(CustomMessage('UninstallDataPrompt'), [RoamingDir, LocalDir]),
       mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) <> IDYES then
    Exit;

  Left := '';
  if not DeleteDataFolder(RoamingDir) then
    Left := Left + RoamingDir + #13#10;
  if not DeleteDataFolder(LocalDir) then
    Left := Left + LocalDir + #13#10;
  // 지우지 못한 폴더가 있으면 알린다 (사용 중인 파일은 조용히 남지 않게)
  if Left <> '' then
    SuppressibleMsgBox(FmtMessage(CustomMessage('UninstallDataLeft'), [Left]), mbInformation, MB_OK, IDOK);
end;
