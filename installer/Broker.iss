{ All service operations use fixed local SCM names. The router is independent
  of this service and must keep running during an editor replacement. }
function ProtectedEntry(Path: String): Boolean;
  external 'ProtectedEntry@files:Enrollment.dll stdcall setuponly';
function MachineInstaller: Boolean;
  external 'MachineInstaller@files:Enrollment.dll stdcall setuponly';
function SetupAccounts(Sid: String; SidSize: Cardinal; Controller, Administrator: String;
  DisplaySize: Cardinal): Boolean;
  external 'SetupAccounts@files:Enrollment.dll stdcall setuponly';
function ExistingAccounts(Sid, Controller, Administrator: String; DisplaySize: Cardinal): Boolean;
  external 'ExistingAccounts@files:Enrollment.dll stdcall setuponly';

#ifndef FixtureDir
const
  HappyKey = 'Software\Happy';
  OwnerValue = 'ControllerSid';
  BrokerName = 'RouteLockBroker';
  OldSwitch = 'RouteLockSwitch';
  ServiceStopped = 1;
  ServiceStarting = 2;
  ServiceStopping = 3;
  ServiceRunning = 4;
  ServiceQuery = 4;
  ServiceStart = $10;
  ServiceStop = $20;
  ServiceDelete = $10000;
  MissingService = 1060;
type
  TServiceState = record
    Kind, State, Controls, ExitCode, ServiceCode, Checkpoint, Hint, Pid, Flags: Cardinal;
  end;
var
  ControllerSid, ExistingSid: String;
  ControllerKnown, RestoreBroker, InstallComplete: Boolean;
  Finished, Success: THandle;

function OpenManager(Machine, Database: THandle; Access: Cardinal): THandle;
  external 'OpenSCManagerW@advapi32.dll stdcall';
function OpenService(Manager: THandle; Name: String; Access: Cardinal): THandle;
  external 'OpenServiceW@advapi32.dll stdcall';
function CreateService(Manager: THandle; Name, Display: String; Access, Kind, Startup, Errors: Cardinal;
  Binary: String; Group, Tag, Dependencies, Account, Password: THandle): THandle;
  external 'CreateServiceW@advapi32.dll stdcall';
function ServiceStatus(Service: THandle; Level: Cardinal; var Status: TServiceState;
  Size: Cardinal; var Needed: Cardinal): Boolean;
  external 'QueryServiceStatusEx@advapi32.dll stdcall';
function ControlService(Service: THandle; Command: Cardinal; var Status: TServiceState): Boolean;
  external 'ControlService@advapi32.dll stdcall';
function StartService(Service: THandle; Count: Cardinal; Args: THandle): Boolean;
  external 'StartServiceW@advapi32.dll stdcall';
function DeleteService(Service: THandle): Boolean;
  external 'DeleteService@advapi32.dll stdcall';
function CloseService(Handle: THandle): Boolean;
  external 'CloseServiceHandle@advapi32.dll stdcall';

function ImagePath(const Name: String): String;
begin
  if Name = BrokerName then
    Result := ExpandConstant('"{commonpf64}\Happy\Happy.exe" --broker-service')
  else
    Result := ExpandConstant('"{commonpf64}\RouteLock\Switch.exe" service');
end;

function KnownService(const Name: String): Boolean;
var
  Key, Path, Account: String;
  Kind, Start: Cardinal;
begin
  Key := 'SYSTEM\CurrentControlSet\Services\' + Name;
  Result := RegQueryStringValue(HKLM64, Key, 'ImagePath', Path) and
    SameText(Path, ImagePath(Name)) and RegQueryStringValue(HKLM64, Key, 'ObjectName', Account) and
    SameText(Account, 'LocalSystem') and RegQueryDWordValue(HKLM64, Key, 'Type', Kind) and
    (Kind = $10) and RegQueryDWordValue(HKLM64, Key, 'Start', Start) and
    (((Name = BrokerName) and (Start = 2)) or ((Name = OldSwitch) and (Start = 3)));
end;

function WaitForState(Service: THandle; Target: Cardinal): Boolean;
var
  Status: TServiceState;
  Needed: Cardinal;
  I: Integer;
begin
  Result := False;
  for I := 0 to 900 do
  begin
    if not ServiceStatus(Service, 0, Status, 36, Needed) then
      Exit;
    if Status.State = Target then
    begin
      Result := True;
      Exit;
    end;
    if (Status.State <> ServiceStarting) and (Status.State <> ServiceStopping) then
      Exit;
    Sleep(100);
  end;
end;

function StopBroker: Boolean;
var
  Manager, Service, Process: THandle;
  Status: TServiceState;
  Needed, Code, Pid: Cardinal;
begin
  Result := False;
  Manager := OpenManager(0, 0, 1);
  if Manager = 0 then
  begin
    Log(Format('Happy: cannot open SCM (%d)', [DLLGetLastError]));
    Exit;
  end;
  try
    Service := OpenService(Manager, BrokerName, ServiceStop or ServiceQuery);
    if Service = 0 then
    begin
      Code := DLLGetLastError;
      Result := (Code = MissingService) and not MachineUpdate;
      if not Result then
        Log(Format('Happy: cannot open broker (%d)', [Code]));
      Exit;
    end;
    Process := 0;
    try
      if not KnownService(BrokerName) then
      begin
        Log('Happy: unexpected broker configuration');
        Exit;
      end;
      if not ServiceStatus(Service, 0, Status, 36, Needed) then
      begin
        Log(Format('Happy: cannot query broker (%d)', [DLLGetLastError]));
        Exit;
      end;
      if Status.State = ServiceStopped then
      begin
        Result := True;
        Exit;
      end;
      if Status.State <> ServiceRunning then
      begin
        Log(Format('Happy: unexpected broker state %d', [Status.State]));
        Exit;
      end;
      Pid := Status.Pid;
      Process := OpenProcess($100000, False, Pid);
      if Process = 0 then
      begin
        Log(Format('Happy: cannot open broker process (%d)', [DLLGetLastError]));
        Exit;
      end;
      if not ControlService(Service, 1, Status) then
      begin
        { A fast shutdown can close the control channel before the reply.
          Only accept a stop independently confirmed by the service manager. }
        Code := DLLGetLastError;
        Log(Format('Happy: stop request returned %d', [Code]));
        if not ServiceStatus(Service, 0, Status, 36, Needed) then
          Exit;
        Log(Format('Happy: broker state after stop request %d', [Status.State]));
        if (Status.State <> ServiceStopped) and
           ((Status.State <> ServiceStopping) or ((Status.Pid <> 0) and (Status.Pid <> Pid))) then
          Exit;
      end;
      RestoreBroker := True;
      { The broker owns its process. Never replace a live image. }
      if WaitForSingleObject(Process, 90000) <> 0 then
      begin
        Log('Happy: timed out waiting for broker exit');
        Exit;
      end;
      Result := WaitForState(Service, ServiceStopped);
      if not Result then
        Log('Happy: broker exited without a stopped service');
    finally
      if Process <> 0 then
        CloseHandle(Process);
      CloseService(Service);
    end;
  finally
    CloseService(Manager);
  end;
end;

function RemoveService(const Name: String): Boolean;
var
  Manager, Service: THandle;
begin
  Result := False;
  Manager := OpenManager(0, 0, 1);
  if Manager = 0 then
    Exit;
  try
    Service := OpenService(Manager, Name, ServiceDelete or ServiceQuery);
    if Service = 0 then
    begin
      Result := DLLGetLastError = MissingService;
      Exit;
    end;
    try
      { Do not terminate an in-flight 1.3.2 switch or rule worker. }
      Result := KnownService(Name) and WaitForState(Service, ServiceStopped) and DeleteService(Service);
    finally
      CloseService(Service);
    end;
  finally
    CloseService(Manager);
  end;
end;

function RunBroker(Install: Boolean): Boolean;
var
  Manager, Service: THandle;
  Created: Boolean;
begin
  Result := False;
  Manager := OpenManager(0, 0, 3);
  if Manager = 0 then
    Exit;
  try
    Service := OpenService(Manager, BrokerName, ServiceStart or ServiceQuery);
    Created := Service = 0;
    if Created then
    begin
      if (DLLGetLastError <> MissingService) or not Install then
        Exit;
      { Own process, automatic startup, normal error handling, LocalSystem.
        Keep the SCM default ACL. The editor never needs service control rights. }
      Service := CreateService(Manager, BrokerName, 'Happy control service',
        ServiceStart or ServiceQuery or ServiceDelete, $10, 2, 1, ImagePath(BrokerName), 0, 0, 0, 0, 0);
      if Service = 0 then
        Exit;
    end;
    try
      Result := KnownService(BrokerName) and StartService(Service, 0, 0) and
        WaitForState(Service, ServiceRunning);
      if Created and not Result then
        DeleteService(Service);
    finally
      CloseService(Service);
    end;
  finally
    CloseService(Manager);
  end;
end;

procedure ResumeBroker;
begin
  if RestoreBroker and RunBroker(False) then
    RestoreBroker := False;
end;

function ProtectedPayload(const Folder: String): Boolean;
var
  Find: TFindRec;
begin
  Result := False;
  if not ProtectedEntry(Folder) then
    Exit;
  if FindFirst(Folder + '\*', Find) then
  try
    repeat
      if (Find.Name <> '.') and (Find.Name <> '..') and
         (((Find.Attributes and $10) <> 0) or not ProtectedEntry(Folder + '\' + Find.Name)) then
        Exit;
    until not FindNext(Find);
  finally
    FindClose(Find);
  end;
  Result := True;
end;

function SameController: Boolean;
var
  Sid: String;
begin
  if ControllerKnown then
    Result := RegQueryStringValue(HKLM64, HappyKey, OwnerValue, Sid) and (ExistingSid = Sid)
  else
    Result := not RegValueExists(HKLM64, HappyKey, OwnerValue);
end;

procedure InstallBroker;
begin
  { [Registry] runs after file replacement, before Setup commits its uninstall log. }
  if not ProtectedPayload(ExpandConstant('{app}')) or not SameController or
     not RemoveService(OldSwitch) then
    RaiseException(CustomMessage('BrokerFailed'));
  if (ControllerSid <> ExistingSid) and
      not RegWriteStringValue(HKLM64, HappyKey, OwnerValue, ControllerSid) then
    RaiseException(CustomMessage('BrokerFailed'));
  if not RunBroker(True) then
  begin
    if ControllerSid <> ExistingSid then
      RegWriteStringValue(HKLM64, HappyKey, OwnerValue, '');
    RaiseException(CustomMessage('BrokerFailed'));
  end;
  RestoreBroker := False;
end;

function StartMachineUpdate(const Ticket: String): Boolean;
var
  Installer, Editor, Name: String;
  Current, Incoming: Int64;
begin
  Result := False;
  if not WizardSilent or not MachineInstaller or not ValidTicket(Ticket) then
    Exit;
  Name := 'Global\Happy.Setup.' + Ticket;
  Finished := OpenEvent(2, False, Name);
  Success := OpenEvent(2, False, Name + '.Success');
  Installer := ExpandConstant('{commonpf64}\Happy Update\Happy-Setup.exe');
  Editor := ExpandConstant('{commonpf64}\Happy\Happy.dll');
  Result := (Finished <> 0) and (Success <> 0) and SameText(ExpandConstant('{srcexe}'), Installer) and
    ProtectedEntry(ExtractFileDir(Installer)) and ProtectedEntry(Installer) and
    (ExpandConstant('{param:HAPPYPID|}') = '') and (ExpandConstant('{param:HAPPYHANDOFF|}') = '') and
    (ExpandConstant('{param:HAPPYCONFIRM|}') = '') and (ExpandConstant('{param:HAPPYUPDATE|}') = '') and
    GetPackedVersion(Editor, Current) and StrToVersion('{#HappyVersion}.0', Incoming) and
    (ComparePackedVersion(Incoming, Current) > 0);
end;
#endif

function InitializeSetup: Boolean;
var
  Mode, Ticket: String;
begin
  Mode := ExpandConstant('{param:HAPPYMACHINE|}');
  Ticket := ExpandConstant('{param:HAPPYDISPATCH|}');
  MachineUpdate := Mode = '1';
  Result := (Mode = '') and (Ticket = '') and not MachineInstaller;
#ifndef FixtureDir
  if MachineUpdate then
    Result := StartMachineUpdate(Ticket);
#endif
end;

procedure DeinitializeSetup;
begin
#ifndef FixtureDir
  ResumeBroker;
#endif
  ReleaseEditorGate;
#ifndef FixtureDir
  if Success <> 0 then
  begin
    if InstallComplete then
      SignalEvent(Success);
    CloseHandle(Success);
  end;
  if Finished <> 0 then
  begin
    SignalEvent(Finished);
    CloseHandle(Finished);
  end;
#endif
end;

procedure DeinitializeUninstall;
begin
#ifndef FixtureDir
  ResumeBroker;
#endif
  ReleaseEditorGate;
end;
