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
#ifdef FixtureDir
PrivilegesRequired=lowest
#else
PrivilegesRequired=admin
#endif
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
DefaultDirName={commonpf64}\Happy
#endif

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"

[CustomMessages]
en.Ready=Setup installs Happy for all users of this computer and adds Happy Emergency Unlock to the Start menu.
ru.Ready=Программа установит Happy для всех пользователей этого компьютера и добавит в меню «Пуск» ярлык аварийной разблокировки.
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
en.ShareRouting=Share this account’s Happy routes and rules with everyone on this PC?%n%nAll current and future Windows users on this PC will be able to view and change the shared rules, VPN credentials and subscription links. Other accounts’ old settings will not be merged.
ru.ShareRouting=Сделать маршруты и правила Happy этой учётной записи общими для всех на этом компьютере?%n%nВсе нынешние и будущие пользователи Windows на этом компьютере смогут просматривать и изменять общие правила, данные доступа к VPN и ссылки на подписки. Старые настройки других учётных записей не будут объединены.
en.SharingRequired=Setup needs permission to share routing settings and VPN credentials. Run Happy Setup interactively from the account that owns the routing settings.
ru.SharingRequired=Для установки нужно разрешить общий доступ к настройкам маршрутизации и данным доступа к VPN. Запустите установку Happy вручную из учётной записи, в которой сохранены нужные настройки.
en.RoutingFailed=Setup could not prepare the shared routing settings. If Happy is connected, run Setup from the Windows account whose saved settings match the active connection. Check disk space and folder permissions before retrying.
ru.RoutingFailed=Не удалось подготовить общие настройки маршрутизации. Если Happy подключён, запустите установку из учётной записи Windows, в которой сохранены настройки активного подключения. Проверьте свободное место и права доступа к папке.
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
Name: "{commonprograms}\Happy\Happy"; Filename: "{app}\Happy.exe"; WorkingDir: "{app}"
Name: "{commonprograms}\Happy\{cm:Unlock}"; Filename: "{app}\Guard.exe"; IconFilename: "{app}\Happy.exe"; WorkingDir: "{app}"
#endif

[Run]
#ifndef FixtureDir
Filename: "{app}\Happy.exe"; Parameters: "--migrate-install"; WorkingDir: "{app}"; Flags: runasoriginaluser runhidden waituntilterminated; BeforeInstall: RecordAppUpdate
Filename: "{app}\Happy.exe"; Description: "{cm:LaunchProgram,Happy}"; WorkingDir: "{app}"; Flags: runasoriginaluser nowait postinstall skipifsilent

Filename: "{app}\Happy.exe"; WorkingDir: "{app}"; Flags: runasoriginaluser nowait skipifnotsilent; Check: RestartEditor
Filename: "{app}\Happy.exe"; Parameters: "--updated-in-tray"; WorkingDir: "{app}"; Flags: runasoriginaluser nowait skipifnotsilent; Check: RestartInTray

#endif

[Code]
#ifndef FixtureDir
#define EditorDigest GetSHA256OfFile(AddBackslash(Payload) + "Happy.dll")
var
  PreviousVersion, PreviousDigest: String;
  ClearReceipt: Boolean;

procedure GetSystemTimeAsFileTime(var Ticks: Int64);
  external 'GetSystemTimeAsFileTime@kernel32.dll stdcall setuponly';
#endif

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

#ifndef FixtureDir
{ Only inspect the protected, shared editor. Capture its identity before replacement. }
procedure CurStepChanged(CurStep: TSetupStep);
var
  Editor: String;
  MS, LS: Cardinal;
  Incoming: Int64;
begin
  if CurStep <> ssInstall then
    Exit;
  Editor := ExpandConstant('{app}\Happy.dll');
  if Redirected(Editor) then
    Exit;
  ClearReceipt := not FileExists(Editor);
  if ClearReceipt or not GetVersionNumbers(Editor, MS, LS) or
     not StrToVersion('{#HappyVersion}.0', Incoming) then
    Exit;
  ClearReceipt := ComparePackedVersion(PackVersionNumbers(MS, LS and $FFFF0000), Incoming) > 0;
  PreviousVersion := IntToStr(MS shr 16) + '.' + IntToStr(MS and $FFFF) + '.' +
    IntToStr(LS shr 16);
  if PreviousVersion = '{#HappyVersion}' then
  try
    PreviousDigest := GetSHA256OfFile(Editor);
  except
    Log('Could not identify the previous Happy build.');
  end;
end;

{ The first [Run] entry follows a successful install. Silent restarts already
  run before ssPostInstall, so publish the receipt here, before any editor starts. }
procedure RecordAppUpdate;
var
  Editor, Receipt: String;
  Ticks: Int64;
begin
  try
    Editor := ExpandConstant('{app}\Happy.dll');
    if Redirected(Editor) or (CompareText(GetSHA256OfFile(Editor), '{#EditorDigest}') <> 0) then
      Exit;
    if ClearReceipt then
    begin
      RegDeleteValue(HKLM64, 'Software\Happy', 'AppUpdate');
      Exit;
    end;
    if PreviousVersion = '' then
      Exit;
    if (PreviousVersion = '{#HappyVersion}') and
       ((PreviousDigest = '') or (CompareText(PreviousDigest, '{#EditorDigest}') = 0)) then
      Exit;
    GetSystemTimeAsFileTime(Ticks);
    Receipt := IntToStr(Ticks) + '|' + PreviousVersion + '|{#HappyVersion}';
    if not RegWriteStringValue(HKLM64, 'Software\Happy', 'AppUpdate', Receipt) then
      Log('Could not write the Happy update receipt.');
  except
    Log('Could not record the Happy update.');
  end;
end;
#endif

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

{ Setup only replaces the shared editor and the payload for future provisioning.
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

#ifndef FixtureDir
function PrepareRouting(const Stage: String): String;
var
  Shared, Pending, Helper, Consent: String;
  Code: Integer;
begin
  Shared := ExpandConstant('{commonpf64}\Happy Routing');
  Pending := Stage + '\Routing';
  Helper := Stage + '\Happy.exe';
  Result := CustomMessage('UnsafeFolder');
  if Redirected(Shared) or FileExists(Shared) then
    Exit;
  if DirExists(Shared) then
  begin
    Result := '';
    Exit;
  end;

  Result := CustomMessage('SharingRequired');
  Consent := ExpandConstant('{param:SHAREROUTING|}');
  if not (WizardSilent and (CompareText(Consent, 'yes') = 0)) then
  begin
    { Older editors pass /VERYSILENT /SUPPRESSMSGBOXES with their PID.
      Keep this one-time decision visible. An unattended install without an
      editor or explicit request for a prompt must fail closed. }
    if WizardSilent and (CompareText(Consent, 'ask') <> 0) and
        (StrToIntDef(ExpandConstant('{param:HAPPYPID|0}'), 0) <= 0) then
      Exit;
    if MsgBox(CustomMessage('ShareRouting'), mbConfirmation,
        MB_YESNO or MB_DEFBUTTON2) <> IDYES then
      Exit;
  end;

  { Create the ACL as administrator, then read the original user's encrypted
    settings as that user. Publish the whole directory once, without merging. }
  Result := CustomMessage('RoutingFailed');
  if not Exec(Helper, '--prepare-routing', Stage, SW_HIDE, ewWaitUntilTerminated, Code)
      or (Code <> 0) then
    Exit;
  if not ExecAsOriginalUser(Helper, '--import-routing', Stage, SW_HIDE, ewWaitUntilTerminated, Code)
      or (Code <> 0) then
    Exit;
  if Redirected(Pending) or not FileExists(Pending + '\policy.bin')
      or Redirected(Pending + '\policy.bin') or not FileExists(Pending + '\installation.bin')
      or Redirected(Pending + '\installation.bin') then
    Exit;
  if RenameFile(Pending, Shared) then
    Result := '';
end;
#endif

{ The original user may not have access to an administrator's temp directory.
  Stage the incoming helper in a fresh machine-protected folder, then run it
  under the original account. Never launch a previous user-writable copy. }
function BackupSettings: String;
#ifndef FixtureDir
var
  Code, I: Integer;
  Stage: String;
  Files: TArrayOfString;
#endif
begin
#ifdef FixtureDir
  Result := '';
#else
  Result := CustomMessage('BackupFailed');
  Stage := ExpandConstant('{commonpf64}\Happy-Setup-') + IntToStr(Random(1000000000));
  if not CreateDir(Stage) then
    Exit;
  try
    SetArrayLength(Files, 6);
    Files[0] := 'Happy.exe';
    Files[1] := 'Happy.dll';
    Files[2] := 'Happy.Core.dll';
    Files[3] := 'Happy.Windows.dll';
    Files[4] := 'Happy.deps.json';
    Files[5] := 'Happy.runtimeconfig.json';
    for I := 0 to GetArrayLength(Files) - 1 do
    begin
      ExtractTemporaryFile(Files[I]);
      if not CopyFile(ExpandConstant('{tmp}\') + Files[I], Stage + '\' + Files[I], True) then
        Exit;
    end;
    if ExecAsOriginalUser(Stage + '\Happy.exe', '--backup-before-install',
        Stage, SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0) then
      Result := PrepareRouting(Stage);
  finally
    for I := 0 to GetArrayLength(Files) - 1 do
      DeleteFile(Stage + '\' + Files[I]);
    RemoveDir(Stage);
  end;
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
#ifdef FixtureDir
     (CompareText(App, ExpandConstant('{#FixtureDir}\app')) <> 0) then
#else
     (CompareText(App, ExpandConstant('{commonpf64}\Happy')) <> 0) or
     Redirected(ExpandConstant('{commonprograms}\Happy')) then
#endif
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
    Result := BackupSettings;
end;

function InitializeUninstall: Boolean;
begin
  Result := not EditorOpen and not RouterActive;
  if not Result then
    SuppressibleMsgBox(CustomMessage('CloseHappy'), mbError, MB_OK, IDOK);
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  Entry, Key, OldCommand: String;
begin
#ifndef FixtureDir
  if Step = usPostUninstall then
  begin
    RegDeleteValue(HKLM64, 'Software\Happy', 'EarlyUpdates');
    RegDeleteValue(HKLM64, 'Software\Happy', 'AppUpdate');
  end;
  Key := 'Software\Microsoft\Windows\CurrentVersion\Run';
  OldCommand := '"' + ExpandConstant('{app}\Happy.exe') + '"';
  if (Step = usUninstall) and RegQueryStringValue(HKCU, Key, 'Happy', Entry) and
     ((CompareText(Entry, OldCommand) = 0) or (CompareText(Entry, OldCommand + ' --sign-in') = 0)) then
    RegDeleteValue(HKCU, Key, 'Happy');
#endif
end;
