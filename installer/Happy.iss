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
SetupMutex=Global\Happy.Setup.x64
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
en.ExitEditor=Exit Happy from the tray in every Windows session before continuing. Your VPN can stay connected.
ru.ExitEditor=Выйдите из Happy через значок в трее во всех сеансах Windows. Отключать VPN не нужно.
en.RuntimeFailed=Microsoft .NET 10 Desktop Runtime could not be installed. Install it for Windows x64 and run Happy Setup again.
ru.RuntimeFailed=Не удалось установить Microsoft .NET 10 Desktop Runtime. Установите эту среду для Windows x64 и повторите установку Happy.
en.RuntimeRestart=Restart Windows to finish installing .NET, then run Happy Setup again.
ru.RuntimeRestart=Перезагрузите Windows для завершения установки .NET и повторите установку Happy.
en.RuntimeNote=Setup includes Microsoft .NET 10 Desktop Runtime and will install it if needed.
ru.RuntimeNote=При необходимости будет установлена среда Microsoft .NET 10 Desktop Runtime из комплекта поставки.
en.BackupFailed=Setup could not back up your Happy settings. Check disk space and folder permissions, then try again.
ru.BackupFailed=Не удалось создать резервную копию настроек Happy. Проверьте свободное место и права доступа к папке, затем повторите попытку.
en.Controller=Allow this Windows account to control Happy for everyone on this PC?%n%nController%n%1%n%nAdministrator approving Setup%n%2%n%nThis account and any software running as it can redirect traffic, turn protection off, change servers, rules and Zapret, and install verified Happy and router updates without another administrator prompt. This replaces any previous limited switch access.
ru.Controller=Разрешить этой учётной записи Windows управлять Happy для всех пользователей компьютера?%n%nУправляющая учётная запись%n%1%n%nАдминистратор, разрешивший установку%n%2%n%nЭта учётная запись и любые запущенные от её имени программы смогут перенаправлять трафик, отключать защиту, менять серверы, правила и Zapret, а также устанавливать проверенные обновления Happy и маршрутизатора без повторных запросов прав администратора. Новое разрешение заменит прежний ограниченный доступ.
en.Import=Import the previous shared routes, credentials and subscriptions as a draft?%n%nOther Windows users could change these settings. Review them in Happy before applying them. Setup will leave the running connection unchanged.
ru.Import=Импортировать прежние общие маршруты, данные доступа и подписки как черновик?%n%nДругие пользователи Windows могли менять эти настройки. Проверьте их в Happy перед применением. Установка не изменит текущее подключение.
en.KeepController=The current controller will keep access to Happy on this PC.%n%1%n%nAdministrator approving Setup%n%2
ru.KeepController=Текущая управляющая учётная запись сохранит доступ к Happy на этом компьютере.%n%1%n%nАдминистратор, разрешивший установку%n%2
en.EnrollFailed=Sign in as the account that will control Happy and start Setup normally from that desktop. Confirm the account and any import when prompted.
ru.EnrollFailed=Войдите в учётную запись, которая будет управлять Happy, и запустите установку обычным способом с её рабочего стола. Подтвердите учётную запись и импорт, если появится запрос.
en.RoutingFailed=Setup could not prepare protected routing settings for this account. Use the account that originally set up Happy and check folder permissions.
ru.RoutingFailed=Не удалось подготовить защищённые настройки для этой учётной записи. Войдите в учётную запись, с которой впервые установили Happy, и проверьте права доступа к папке.
en.BrokerFailed=Setup could not update the Happy control service. Finish any pending operations, then run Setup again to repair it.
ru.BrokerFailed=Не удалось обновить службу управления Happy. Дождитесь завершения текущих операций и повторите установку для восстановления службы.
en.UnsafeFolder=Happy requires a protected installation folder in Program Files without redirected paths or write access for other users.
ru.UnsafeFolder=Для установки Happy нужна защищённая папка в Program Files без перенаправлений и без прав записи для других пользователей.
en.UnlockFirst=Turn protection off and exit Happy before uninstalling. If Happy is unavailable, run Happy Emergency Unlock from Start.
ru.UnlockFirst=Перед удалением отключите защиту и выйдите из Happy. Если Happy недоступен, запустите аварийную разблокировку Happy из меню «Пуск».
en.Unlock=Happy Emergency Unlock
ru.Unlock=Happy — Аварийная разблокировка

[Files]
Source: "{#Enrollment}"; Flags: dontcopy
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

#ifndef FixtureDir
[Registry]
Root: HKLM64; Subkey: "Software\Happy"; ValueType: none; AfterInstall: InstallBroker

[Run]
Filename: "{app}\Happy.exe"; Parameters: "--migrate-install"; WorkingDir: "{app}"; Flags: runasoriginaluser runhidden waituntilterminated; Check: InteractiveInstall; BeforeInstall: RecordAppUpdate
Filename: "{app}\Happy.exe"; Description: "{cm:LaunchProgram,Happy}"; WorkingDir: "{app}"; Flags: runasoriginaluser nowait postinstall skipifsilent

Filename: "{app}\Happy.exe"; WorkingDir: "{app}"; Flags: runasoriginaluser nowait skipifnotsilent; Check: RestartEditor
Filename: "{app}\Happy.exe"; Parameters: "--updated-in-tray"; WorkingDir: "{app}"; Flags: runasoriginaluser nowait skipifnotsilent; Check: RestartInTray

#endif

[Code]
var
  EditorGate, LegacyGate: THandle;
  MachineUpdate: Boolean;

#ifndef FixtureDir
#define EditorDigest GetSHA256OfFile(AddBackslash(Payload) + "Happy.dll")
#define GuardDigest GetSHA256OfFile(AddBackslash(Payload) + "Guard.exe")
var
  PreviousVersion, PreviousDigest: String;
  ClearReceipt: Boolean;

procedure GetSystemTimeAsFileTime(var Ticks: Int64);
  external 'GetSystemTimeAsFileTime@kernel32.dll stdcall setuponly';
#endif

function InteractiveInstall: Boolean;
begin
  Result := not MachineUpdate;
end;

function RestartEditor: Boolean;
begin
  Result := InteractiveInstall and (ExpandConstant('{param:HAPPYUPDATE|}') = 'restart');
end;

function RestartInTray: Boolean;
begin
  Result := InteractiveInstall and (ExpandConstant('{param:HAPPYUPDATE|}') = 'tray');
end;

function OpenProcess(Access: Cardinal; InheritHandle: Boolean; ProcessId: Cardinal): THandle;
  external 'OpenProcess@kernel32.dll stdcall';
function WaitForSingleObject(Handle: THandle; Timeout: Cardinal): Cardinal;
  external 'WaitForSingleObject@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';
function GateFile(Name: String; Access, Sharing: Cardinal; Security: THandle;
  Disposition, Flags: Cardinal; Template: THandle): THandle;
  external 'CreateFileW@kernel32.dll stdcall';
function OpenEvent(Access: Cardinal; Inherit: Boolean; Name: String): THandle;
  external 'OpenEventW@kernel32.dll stdcall setuponly';
function SignalEvent(Handle: THandle): Boolean;
  external 'SetEvent@kernel32.dll stdcall setuponly';

function EditorFolder: String;
begin
#ifdef FixtureDir
  Result := ExpandConstant('{#FixtureDir}');
#else
  Result := ExpandConstant('{commonpf64}\Happy Controller Routing');
#endif
end;

procedure ReleaseEditorGate;
begin
  if EditorGate <> 0 then
    CloseHandle(EditorGate);
  EditorGate := 0;
  if LegacyGate <> 0 then
    CloseHandle(LegacyGate);
  LegacyGate := 0;
end;

function ValidTicket(const Ticket: String): Boolean;
var
  I: Integer;
begin
  Result := False;
  if Length(Ticket) <> 32 then
    Exit;
  for I := 1 to Length(Ticket) do
    if Pos(Ticket[I], '0123456789abcdef') = 0 then
      Exit;
  Result := True;
end;

function AcknowledgeEditor(Confirm: Boolean; var Approved: THandle): Boolean;
var
  Ticket: String;
  Ready: THandle;
begin
  Ticket := ExpandConstant('{param:HAPPYHANDOFF|}');
  Result := (Ticket = '') and not Confirm;
  if not ValidTicket(Ticket) then
    Exit;
  Ready := OpenEvent(2, False, 'Local\Happy.Update.' + Ticket);
  if Ready = 0 then
    Exit;
  try
    if Confirm then
    begin
      { Keep a reference before the editor can approve and release its handle. }
      Approved := OpenEvent($100000, False, 'Local\Happy.Update.' + Ticket + '.Approved');
      if Approved = 0 then
        Exit;
    end;
    Result := SignalEvent(Ready);
  finally
    CloseHandle(Ready);
  end;
end;

{ The editor closes itself and flushes session data. Never terminate it or the router. }
function EditorExited: Boolean;
var
  Id: Integer;
  Editor, Approved: THandle;
  Protocol: String;
begin
  { 1.2.1 did not supply a ticket. Development builds also used a one-way
    ticket. Only the legacy flow accepts a process that already exited. }
  Protocol := ExpandConstant('{param:HAPPYCONFIRM|}');
  Result := Protocol = '';
  Id := StrToIntDef(ExpandConstant('{param:HAPPYPID|0}'), 0);
  if (Id <= 0) or not WizardSilent or ((Protocol <> '') and (Protocol <> '1')) then
    Exit;
  Editor := OpenProcess($100000, False, Id);
  if (Editor = 0) and (Protocol = '1') then
    Exit;
  Approved := 0;
  try
    Result := AcknowledgeEditor(Protocol = '1', Approved);
    if Result and (Editor <> 0) then
      Result := WaitForSingleObject(Editor, 15000) = 0;
    { An unrelated exit after a cancelled update is not consent. }
    if Result and (Protocol = '1') then
      Result := (Approved <> 0) and (WaitForSingleObject(Approved, 0) = 0);
  finally
    if Approved <> 0 then
      CloseHandle(Approved);
    if Editor <> 0 then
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

{ Existing or new interactive editors need write sharing to register. Keep this
  read gate until the installed binary set and update receipt are complete. }
function ReserveGate(const Folder: String; var Handle: THandle): Boolean;
var
  Gate: String;
begin
  Result := True;
  if (Handle <> 0) or not DirExists(Folder) then
    Exit;
  Gate := Folder + '\editor-update.lock';
  Result := False;
  if Redirected(Folder) or Redirected(Gate) then
    Exit;
  Handle := GateFile(Gate, $80000000, 1, 0, 4, $00200000, 0);
  if Handle = THandle(-1) then
    Handle := 0;
  Result := Handle <> 0;
end;

function ReserveEditorGate: Boolean;
begin
  Result := ReserveGate(EditorFolder, EditorGate);
#ifndef FixtureDir
  if Result and not DirExists(EditorFolder) then
    Result := ReserveGate(ExpandConstant('{commonpf64}\Happy Routing'), LegacyGate);
#endif
end;

#include "Broker.iss"

#ifndef FixtureDir
procedure RecordAppUpdate; forward;

{ Only inspect the protected, shared editor. Capture its identity before replacement. }
procedure CurStepChanged(CurStep: TSetupStep);
var
  Editor: String;
  MS, LS: Cardinal;
  Incoming: Int64;
begin
  if (CurStep = ssPostInstall) and MachineUpdate then
    RecordAppUpdate;
  if CurStep = ssDone then
    InstallComplete := True;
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
procedure WriteReceipt;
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

procedure RecordAppUpdate;
begin
  try
    WriteReceipt;
  finally
    ReleaseEditorGate;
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
function EditorRegistered: Boolean;
var
  Find: TFindRec;
begin
  Result := FindFirst(EditorFolder + '\editor-*-*.lock', Find);
#ifndef FixtureDir
  if not Result and (LegacyGate <> 0) then
    Result := FindFirst(ExpandConstant('{commonpf64}\Happy Routing\editor-*-*.lock'), Find);
#endif
  if Result then
    FindClose(Find);
end;

function EditorOpen: Boolean;
var
  App: String;
  Image: THandle;
begin
  Result := EditorRegistered;
  if Result then
    Exit;
  { An older editor in another session has no marker. A mapped executable
    cannot be opened for writing. This check never writes or truncates it. }
  App := ExpandConstant('{app}\Happy.exe');
  if FileExists(App) then
  begin
    Image := GateFile(App, $40000000, 7, 0, 3, $00200000, 0);
    Result := Image = THandle(-1);
    if Result then
      Exit;
    CloseHandle(Image);
  end;
#ifndef FixtureDir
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
var
  Sid, Controller, Admin: String;
begin
  Result := CustomMessage('Ready') + NewLine + NewLine +
    ExpandConstant('{app}') + NewLine + NewLine + CustomMessage('FirstRun');
#ifndef FixtureDir
  if not WizardSilent and RegQueryStringValue(HKLM64, HappyKey, OwnerValue, Sid) and (Sid <> '') then
  begin
    SetLength(Controller, 1024);
    SetLength(Admin, 1024);
    if ExistingAccounts(Sid, Controller, Admin, 1024) then
    begin
      SetLength(Controller, Pos(#0, Controller) - 1);
      SetLength(Admin, Pos(#0, Admin) - 1);
    end
    else
    begin
      Controller := Sid;
      Admin := GetUserNameString;
    end;
    Result := Result + NewLine + NewLine + FmtMessage(CustomMessage('KeepController'), [Controller, Admin]);
  end;
#endif
  if not RuntimeReady then
    Result := Result + NewLine + NewLine + CustomMessage('RuntimeNote');
end;

#ifndef FixtureDir
function ConfirmController(const Stage: String): Boolean;
var
  User, Admin: String;
  Code, I: Integer;
begin
  Result := False;
  ExistingSid := '';
  ControllerKnown := RegValueExists(HKLM64, HappyKey, OwnerValue);
  if ControllerKnown and not RegQueryStringValue(HKLM64, HappyKey, OwnerValue, ExistingSid) then
    Exit;
  if ExistingSid <> '' then
  begin
    { Never replace an existing controller with the administrator or updater. }
    if Copy(ExistingSid, 1, 4) <> 'S-1-' then
      Exit;
    for I := 5 to Length(ExistingSid) do
      if Pos(ExistingSid[I], '-0123456789') = 0 then
        Exit;
    ControllerSid := ExistingSid;
    Result := DirExists(EditorFolder);
    Exit;
  end;

  { A revoked grant remains revoked on unattended updates. Older interactive
    editors used /VERYSILENT, so their first upgrade still needs a visible prompt. }
  if MachineUpdate or (WizardSilent and (ExpandConstant('{param:HAPPYENROLL|}') <> 'ask') and
      (StrToIntDef(ExpandConstant('{param:HAPPYPID|0}'), 0) <= 0)) then
    Exit;
  SetLength(ControllerSid, 128);
  SetLength(User, 1024);
  SetLength(Admin, 1024);
  if not SetupAccounts(ControllerSid, 128, User, Admin, 1024) then
    Exit;
  SetLength(ControllerSid, Pos(#0, ControllerSid) - 1);
  SetLength(User, Pos(#0, User) - 1);
  SetLength(Admin, Pos(#0, Admin) - 1);
  if not ExecAsOriginalUser(Stage + '\Happy.exe', '--verify-user ' + ControllerSid,
      Stage, SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
    Exit;
  Result := MsgBox(FmtMessage(CustomMessage('Controller'), [User, Admin]), mbConfirmation,
    MB_YESNO or MB_DEFBUTTON2) = IDYES;
end;

function PrepareRouting(const Stage: String): String;
var
  Shared, Pending, Helper, Legacy: String;
  Code: Integer;
begin
  Shared := EditorFolder;
  Legacy := ExpandConstant('{commonpf64}\Happy Routing');
  Pending := Stage + '\Routing';
  Helper := Stage + '\Happy.exe';
  Result := CustomMessage('UnsafeFolder');
  if Redirected(Shared) or FileExists(Shared) then
    Exit;
  Result := CustomMessage('EnrollFailed');
  if not ConfirmController(Stage) then
    Exit;
  if not MachineUpdate then
  begin
    Result := CustomMessage('BackupFailed');
    if not ExecAsOriginalUser(Helper, '--backup-before-install',
        Stage, SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
      Exit;
  end;
  Result := CustomMessage('RoutingFailed');
  if not DirExists(Shared) then
  begin
    if MachineUpdate or Redirected(Legacy) or FileExists(Legacy) then
      Exit;
    if DirExists(Legacy) and (MsgBox(CustomMessage('Import'), mbConfirmation,
        MB_YESNO or MB_DEFBUTTON2) <> IDYES) then
      Exit;
    { Only the controller and administrators can access the imported draft.
      Leave the old shared directory out of future updates and activations. }
    if not Exec(Helper, '--prepare-routing ' + ControllerSid, Stage, SW_HIDE, ewWaitUntilTerminated, Code)
        or (Code <> 0) then
      Exit;
    if not ExecAsOriginalUser(Helper, '--import-routing', Stage, SW_HIDE, ewWaitUntilTerminated, Code)
        or (Code <> 0) then
      Exit;
    if Redirected(Pending) or not FileExists(Pending + '\policy.bin')
        or Redirected(Pending + '\policy.bin') or not FileExists(Pending + '\installation.bin')
        or Redirected(Pending + '\installation.bin') or not RenameFile(Pending, Shared) then
      Exit;
  end;
  if Exec(Helper, '--verify-routing ' + ControllerSid, Stage, SW_HIDE, ewWaitUntilTerminated, Code)
      and (Code = 0) and ReserveEditorGate then
    Result := '';
end;
#endif

{ The original user may not have access to an administrator's temp directory.
  Stage the incoming helper in a fresh machine-protected folder, then run it
  under the original account. Never launch a previous user-writable copy. }
function BackupSettings: String;
#ifndef FixtureDir
var
  I: Integer;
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
    if ProtectedPayload(Stage) then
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
     not ProtectedEntry(ExtractFileDir(App)) or (DirExists(App) and not ProtectedPayload(App)) or
     Redirected(ExpandConstant('{commonprograms}\Happy')) then
#endif
    Result := CustomMessage('UnsafeFolder')
  else if (not ReserveEditorGate) or (not EditorExited) or EditorRegistered then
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
#ifndef FixtureDir
  if Result = '' then
  begin
    if not StopBroker then
      Result := CustomMessage('BrokerFailed')
    else if not SameController then
    begin
      Log('Happy: controller changed during setup');
      Result := CustomMessage('BrokerFailed');
    end;
  end;
#endif
  if (Result = '') and EditorOpen then
    Result := CustomMessage('ExitEditor');
  if Result <> '' then
  begin
#ifndef FixtureDir
    Log('Happy: preparation failed - ' + Result);
    ResumeBroker;
#endif
    ReleaseEditorGate;
  end;
end;

function InitializeUninstall: Boolean;
begin
  Result := ReserveEditorGate and not EditorRegistered and not RouterActive;
  if not Result then
    SuppressibleMsgBox(CustomMessage('UnlockFirst'), mbError, MB_OK, IDOK);
end;

#ifndef FixtureDir
function SafeToUninstall: Boolean;
var
  Guard: String;
  Code: Integer;
begin
  Result := False;
  Guard := ExpandConstant('{commonpf64}\Happy\Guard.exe');
  if Redirected(ExtractFileDir(Guard)) or Redirected(Guard) or not FileExists(Guard) then
    Exit;
  { A stale or missing status file cannot prove the persistent filters are gone. }
  Result := SameText(GetSHA256OfFile(Guard), '{#GuardDigest}') and
    Exec(Guard, 'uninstall-check', ExtractFileDir(Guard), SW_HIDE, ewWaitUntilTerminated, Code)
    and (Code = 0);
end;

procedure UninstallBroker;
var
  Staging: String;
begin
  if not StopBroker or EditorOpen or not SafeToUninstall then
  begin
    SuppressibleMsgBox(CustomMessage('UnlockFirst'), mbError, MB_OK, IDOK);
    Abort;
  end;
  if not RemoveService(OldSwitch) or not RemoveService(BrokerName) or
     (RegValueExists(HKLM64, HappyKey, OwnerValue) and not RegDeleteValue(HKLM64, HappyKey, OwnerValue)) then
  begin
    SuppressibleMsgBox(CustomMessage('BrokerFailed'), mbError, MB_OK, IDOK);
    Abort;
  end;
  RestoreBroker := False;
  Staging := ExpandConstant('{commonpf64}\Happy Update');
  if DirExists(Staging) and not Redirected(Staging) then
  begin
    if not Redirected(Staging + '\pending.bin') then
      DeleteFile(Staging + '\pending.bin');
    if not Redirected(Staging + '\Happy-Setup.exe') then
      DeleteFile(Staging + '\Happy-Setup.exe');
    RemoveDir(Staging);
  end;
end;
#endif

procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  Entry, Key, OldCommand: String;
begin
#ifndef FixtureDir
  if Step = usUninstall then
    UninstallBroker;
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
