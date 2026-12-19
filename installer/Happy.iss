; Build with scripts/Release.ps1. The package directory contains allowlisted files only.
[Setup]
AppId=Happy.Windows.x64
AppName=Happy
AppVersion={#HappyVersion}
AppPublisher=Happy contributors
VersionInfoVersion={#HappyVersion}.0
VersionInfoDescription=Happy Setup
SetupIconFile=..\src\Happy.Desktop\Branding\Happy.ico
SetupArchitecture=x64
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.17763
PrivilegesRequired=lowest
DefaultGroupName=Happy
DisableProgramGroupPage=yes
DisableDirPage=yes
DisableReadyPage=no
UsePreviousAppDir=no
UsePreviousGroup=no
UsePreviousTasks=no
UsePreviousSetupType=no
CloseApplications=no
RestartApplications=no
UninstallDisplayIcon={app}\Happy.exe
WizardStyle=modern dark
Compression=lzma2/normal
SolidCompression=yes
OutputBaseFilename=Happy-Setup-{#HappyVersion}-x64
#ifdef FixtureDir
DefaultDirName={#FixtureDir}\app
CreateUninstallRegKey=no
#else
DefaultDirName={localappdata}\Programs\RouteLock
#endif

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"

[CustomMessages]
en.Ready=Setup installs Happy for your Windows account and adds Happy Emergency Unlock to the Start menu.
ru.Ready=Программа установит Happy для вашей учётной записи Windows и добавит в меню «Пуск» ярлык аварийной разблокировки.
en.FirstRun=On first launch, add a subscription or a single server. You choose when to connect.
ru.FirstRun=При первом запуске добавьте подписку или отдельный сервер. Подключение включается вручную.
en.ExitEditor=Exit Happy from the tray before continuing. Your VPN can stay connected.
ru.ExitEditor=Выйдите из Happy через значок в трее. Отключать VPN не нужно.
en.CloseHappy=Turn off the connection in Happy, then exit Happy from the tray before continuing.
ru.CloseHappy=Отключите соединение в Happy и выйдите из программы через значок в области уведомлений.
en.RuntimeFailed=Microsoft .NET 10 Desktop Runtime could not be installed. Install it for Windows x64 and run Happy Setup again.
ru.RuntimeFailed=Не удалось установить Microsoft .NET 10 Desktop Runtime. Установите эту среду для Windows x64 и повторите установку Happy.
en.RuntimeRestart=Restart Windows to finish installing .NET, then run Happy Setup again.
ru.RuntimeRestart=Перезагрузите Windows для завершения установки .NET и повторите установку Happy.
en.RuntimeNote=Setup includes Microsoft .NET 10 Desktop Runtime and will install it if needed.
ru.RuntimeNote=При необходимости будет установлена среда Microsoft .NET 10 Desktop Runtime из комплекта поставки.
en.BackupFailed=Setup could not back up your Happy settings. Check disk space and folder permissions, then try again.
ru.BackupFailed=Не удалось создать резервную копию настроек Happy. Проверьте свободное место и права доступа к папке, затем повторите попытку.
en.UnsafeFolder=Choose a regular installation folder without redirected paths.
ru.UnsafeFolder=Выберите обычную папку без перенаправления.
en.Unlock=Happy Emergency Unlock
ru.Unlock=Happy — Аварийная разблокировка

[Files]
Source: "{#Runtime}"; DestName: "windowsdesktop-runtime.exe"; Flags: dontcopy nocompression
Source: "{#Payload}\*"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
#ifdef FixtureDir
Name: "{#FixtureDir}\menu\Happy"; Filename: "{app}\Happy.exe"; WorkingDir: "{app}"
Name: "{#FixtureDir}\menu\{cm:Unlock}"; Filename: "{app}\Guard.exe"; IconFilename: "{app}\Happy.exe"; WorkingDir: "{app}"
#else
Name: "{userprograms}\Happy\Happy"; Filename: "{app}\Happy.exe"; WorkingDir: "{app}"
Name: "{userprograms}\Happy\{cm:Unlock}"; Filename: "{app}\Guard.exe"; IconFilename: "{app}\Happy.exe"; WorkingDir: "{app}"
#endif

[Run]
Filename: "{app}\Happy.exe"; Description: "{cm:LaunchProgram,Happy}"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent

Filename: "{app}\Happy.exe"; WorkingDir: "{app}"; Flags: nowait skipifnotsilent; Check: RestartEditor
Filename: "{app}\Happy.exe"; Parameters: "--updated-in-tray"; WorkingDir: "{app}"; Flags: nowait skipifnotsilent; Check: RestartInTray

[Code]
function RestartEditor: Boolean;
begin
  Result := ExpandConstant('{param:HAPPYUPDATE|}') = 'restart';
end;

function RestartInTray: Boolean;
begin
  Result := ExpandConstant('{param:HAPPYUPDATE|}') = 'tray';
end;

function OpenProcess(Access: Cardinal; InheritHandle: Boolean; ProcessId: Cardinal): THandle;
  external 'OpenProcess@kernel32.dll stdcall';
function WaitForSingleObject(Handle: THandle; Timeout: Cardinal): Cardinal;
  external 'WaitForSingleObject@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

{ The editor closes itself and flushes session data. Never terminate it or the router. }
function EditorExited: Boolean;
var
  Id: Integer;
  Editor: THandle;
begin
  Result := True;
  Id := StrToIntDef(ExpandConstant('{param:HAPPYPID|0}'), 0);
  if (Id <= 0) or not WizardSilent then
    Exit;
  Editor := OpenProcess($100000, False, Id);
  if Editor = 0 then
    Exit;
  try
    Result := WaitForSingleObject(Editor, 15000) = 0;
  finally
    CloseHandle(Editor);
  end;
end;

function Attributes(Name: String): Cardinal;
  external 'GetFileAttributesW@kernel32.dll stdcall';

function Redirected(const Path: String): Boolean;
var
  Flags: Cardinal;
begin
  Flags := Attributes(Path);
  Result := (Flags <> $FFFFFFFF) and ((Flags and $400) <> 0);
end;

function RuntimeReady: Boolean;
var
  Root: String;
  Find: TFindRec;
  Version: Int64;
begin
  Result := False;
  Root := ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App\');
  if FindFirst(Root + '10.0.*', Find) then
  try
    repeat
      if StrToVersion(Find.Name, Version) and
         FileExists(Root + Find.Name + '\PresentationFramework.dll') then
      begin
        Result := True;
        Exit;
      end;
    until not FindNext(Find);
  finally
    FindClose(Find);
  end;
end;

{ Setup only replaces the per-user editor and the payload for future provisioning.
  The active router runs from Program Files. Keep its recovery shortcut until disconnect. }
function EditorOpen: Boolean;
begin
#ifdef FixtureDir
  Result := False;
#else
  Result := FindWindowByWindowName('Happy') <> 0;
#endif
end;

function RouterActive: Boolean;
var
  StatusFile: String;
  Status: AnsiString;
begin
#ifdef FixtureDir
  Result := False;
#else
  StatusFile := ExpandConstant('{commonpf64}\RouteLock\status.txt');
  Result := FileExists(StatusFile) and
    ((not LoadStringFromFile(StatusFile, Status)) or (Trim(String(Status)) <> 'OFF'));
#endif
end;

function UpdateReadyMemo(Space, NewLine, User, Dir, Kind, Items, Group, Tasks: String): String;
begin
  Result := CustomMessage('Ready') + NewLine + NewLine +
    ExpandConstant('{app}') + NewLine + NewLine + CustomMessage('FirstRun');
  if not RuntimeReady then
    Result := Result + NewLine + NewLine + CustomMessage('RuntimeNote');
end;

{ Use the incoming build even when upgrading an editor that predates backups.
  The helper always runs as the installing user and accepts no destination. }
function BackupSettings: Boolean;
var
  Code: Integer;
begin
  ExtractTemporaryFile('Happy.exe');
  ExtractTemporaryFile('Happy.dll');
  ExtractTemporaryFile('Happy.Core.dll');
  ExtractTemporaryFile('Happy.Windows.dll');
  ExtractTemporaryFile('Happy.deps.json');
  ExtractTemporaryFile('Happy.runtimeconfig.json');
#ifdef FixtureDir
  { Local package tests must never touch the developer's live settings. }
  Result := True;
#else
  Result := Exec(ExpandConstant('{tmp}\Happy.exe'), '--backup-before-install',
    ExpandConstant('{tmp}'), SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
#endif
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
  App: String;
begin
  Result := '';
  App := ExpandConstant('{app}');
  if Redirected(App) or Redirected(ExtractFileDir(App)) or
     Redirected(ExpandConstant('{userprograms}\Happy')) then
    Result := CustomMessage('UnsafeFolder')
  else if (not EditorExited) or EditorOpen then
    Result := CustomMessage('ExitEditor')
  else if not RuntimeReady then
  begin
    Result := CustomMessage('RuntimeFailed');
    ExtractTemporaryFile('windowsdesktop-runtime.exe');
    if not Exec(ExpandConstant('{tmp}\windowsdesktop-runtime.exe'), '/install /passive /norestart',
        ExpandConstant('{tmp}'), SW_SHOW, ewWaitUntilTerminated, Code) then
      Exit;
    if (Code = 3010) or (Code = 1641) then
    begin
      NeedsRestart := True;
      Result := CustomMessage('RuntimeRestart');
    end
    else if ((Code = 0) or (Code = 1638)) and RuntimeReady then
      Result := '';
  end;
  if Result = '' then
    if not BackupSettings then
      Result := CustomMessage('BackupFailed');
end;

function InitializeUninstall: Boolean;
begin
  Result := not EditorOpen and not RouterActive;
  if not Result then
    SuppressibleMsgBox(CustomMessage('CloseHappy'), mbError, MB_OK, IDOK);
end;

procedure CurStepChanged(Step: TSetupStep);
var
  Entry, Key, OldCommand: String;
begin
#ifndef FixtureDir
  Key := 'Software\Microsoft\Windows\CurrentVersion\Run';
  OldCommand := '"' + ExpandConstant('{app}\Happy.exe') + '"';
  if (Step = ssPostInstall) and RegQueryStringValue(HKCU, Key, 'Happy', Entry) and
     (CompareText(Entry, OldCommand) = 0) and (Length(OldCommand + ' --sign-in') <= 260) then
    RegWriteStringValue(HKCU, Key, 'Happy', OldCommand + ' --sign-in');
#endif
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  Entry, Key, OldCommand: String;
begin
#ifndef FixtureDir
  Key := 'Software\Microsoft\Windows\CurrentVersion\Run';
  OldCommand := '"' + ExpandConstant('{app}\Happy.exe') + '"';
  if (Step = usUninstall) and RegQueryStringValue(HKCU, Key, 'Happy', Entry) and
     ((CompareText(Entry, OldCommand) = 0) or (CompareText(Entry, OldCommand + ' --sign-in') = 0)) then
    RegDeleteValue(HKCU, Key, 'Happy');
#endif
end;
