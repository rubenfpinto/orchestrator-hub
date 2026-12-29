; Installer of the runner. Compile it with build.ps1, which defines AppVersion, AppName, AppGuid and SourceDir.
; Installs for the current user only: the runner must run in the session that has the agent logins.
; Silent installation: /VERYSILENT /DATAROOT=<folder> /HUB=<address> /CODE=<pairing code>

#define Exe "Orchestrator.Runner.exe"

[Setup]
AppId={{{#AppGuid}}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=Orchestrator
DefaultDirName={localappdata}\Programs\{#AppName}
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputBaseFilename=OrchestratorRunner-{#AppVersion}-setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=no
UninstallDisplayName={#AppName}

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "pt"; MessagesFile: "compiler:Languages\Portuguese.isl"

[CustomMessages]
en.DataTitle=Orchestrator folder
pt.DataTitle=Pasta do Orchestrator
en.DataDescription=Where are the projects and the instructions for the agents kept on this PC?
pt.DataDescription=Onde ficam, neste PC, os projetos registados e as instruções para os agentes?
en.DataText=If this PC already has the Orchestrator, choose its folder (the one with agents.json). Otherwise keep this one: the files are created from templates. Existing files are never changed.
pt.DataText=Se este PC já tem o Orchestrator, escolha a pasta dele (a que tem o agents.json). Senão, mantenha esta: os ficheiros são criados a partir de modelos. Os que já existem nunca são alterados.
en.PairTitle=Connect to the hub
pt.PairTitle=Ligar ao hub
en.PairDescription=In the hub, choose "Add PC" to see the address and the code.
pt.PairDescription=No hub, escolha "Adicionar PC" para ver o endereço e o código.
en.PairText=The code works once and expires in a few minutes. To connect later, leave both fields empty and run this installer again when you have a code.
pt.PairText=O código serve uma vez e expira dentro de minutos. Para ligar mais tarde, deixe os dois campos vazios e volte a executar este instalador quando tiver um código.
en.HubAddress=Hub address:
pt.HubAddress=Endereço do hub:
en.PairCode=Code:
pt.PairCode=Código:
en.PairMissing=Fill in the address and the code, or leave both empty.
pt.PairMissing=Preencha o endereço e o código, ou deixe os dois vazios.
en.PairFailed=This PC was not connected.
pt.PairFailed=Este PC não ficou ligado.
en.StopFailed=The running version could not be stopped.
pt.StopFailed=Não foi possível parar a versão em execução.
en.SetupFailed=The Orchestrator folder could not be prepared.
pt.SetupFailed=Não foi possível preparar a pasta do Orchestrator.
en.StartFailed=The runner was installed but could not be started.
pt.StartFailed=O runner ficou instalado, mas não foi possível arrancá-lo.
en.UninstallAgents=Agents that are running on this PC will be stopped. Continue?
pt.UninstallAgents=Os agentes a trabalhar neste PC vão ser parados. Continuar?
en.UninstallState=Also delete the session history, the logs and the connection to the hub?%n%nThe Orchestrator folder and the projects are always kept.
pt.UninstallState=Apagar também o histórico de sessões, os registos e a ligação ao hub?%n%nA pasta do Orchestrator e os projetos são sempre mantidos.

[InstallDelete]
; An update must not leave files of the previous version behind.
Type: filesandordirs; Name: "{app}\bin"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}\bin"; Flags: recursesubdirs ignoreversion

[Code]
const
  SilentFailureCode = 10;

var
  DataPage: TInputDirWizardPage;
  PairPage: TInputQueryWizardPage;
  Failed: Boolean;

{ The same folder as RunnerOptions.ResolvedStateDir. }
function StateDir: String;
begin
  Result := GetEnv('Runner__StateDir');
  if Result = '' then
    Result := ExpandConstant('{localappdata}\Orchestrator\Runner');
end;

function IsConfigured: Boolean;
begin
  Result := FileExists(StateDir + '\settings.json');
end;

function IsPaired: Boolean;
begin
  Result := FileExists(StateDir + '\pairing.bin');
end;

{ A backslash before the closing quote would escape it. }
function Quoted(Value: String): String;
begin
  Result := Trim(Value);
  StringChangeEx(Result, '"', '', True);
  if (Result <> '') and (Result[Length(Result)] = '\') then
    Result := Result + '\';
  Result := '"' + Result + '"';
end;

{ Runs a command of the runner. Message receives what it wrote. }
function RunRunner(Params: String; var Message: String): Boolean;
var
  Code, I: Integer;
  Output: TExecOutput;
begin
  Message := '';
  Result := False;
  try
    Result := ExecAndCaptureOutput(ExpandConstant('{app}\bin\{#Exe}'), Params, '', SW_HIDE, ewWaitUntilTerminated, Code, Output) and (Code = 0);
    for I := 0 to GetArrayLength(Output.StdErr) - 1 do
      Message := Message + Output.StdErr[I] + #13#10;
  except
    Message := GetExceptionMessage;
  end;
  if not Result then
    Log('Runner command failed: ' + Message);
end;

procedure ReportFailure(Title, Detail: String);
begin
  Failed := True;
  SuppressibleMsgBox(Title + #13#10#13#10 + Detail, mbError, MB_OK, IDOK);
end;

procedure StartRunner;
var
  Message: String;
begin
  if not RunRunner('autostart on', Message) then
    ReportFailure(CustomMessage('StartFailed'), Message);
end;

function Pair(Address, Code: String): Boolean;
var
  Message: String;
begin
  Result := RunRunner('pair ' + Quoted(Address) + ' ' + Quoted(Code), Message);
  if not Result then
    SuppressibleMsgBox(CustomMessage('PairFailed') + #13#10#13#10 + Message, mbError, MB_OK, IDOK);
end;

procedure InitializeWizard;
begin
  DataPage := CreateInputDirPage(wpWelcome, CustomMessage('DataTitle'), CustomMessage('DataDescription'), CustomMessage('DataText'), False, '');
  DataPage.Add('');
  DataPage.Values[0] := ExpandConstant('{param:DATAROOT|{localappdata}\Orchestrator\Data}');

  { After the installation, because it is the installed runner that connects. }
  PairPage := CreateInputQueryPage(wpInstalling, CustomMessage('PairTitle'), CustomMessage('PairDescription'), CustomMessage('PairText'));
  PairPage.Add(CustomMessage('HubAddress'), False);
  PairPage.Add(CustomMessage('PairCode'), False);
  PairPage.Values[0] := ExpandConstant('{param:HUB}');
  PairPage.Values[1] := ExpandConstant('{param:CODE}');
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := ((PageID = DataPage.ID) and IsConfigured) or ((PageID = PairPage.ID) and (IsPaired or WizardSilent));
end;

{ The task is removed before the runner is stopped: otherwise Windows could start it while the files are replaced.
  The agents keep running, because they use a copy of the program. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Message: String;
begin
  Result := '';
  if FileExists(ExpandConstant('{app}\bin\{#Exe}')) and not RunRunner('autostart off', Message) then
    Result := CustomMessage('StopFailed') + #13#10 + Message;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Message: String;
begin
  if CurStep <> ssPostInstall then
    Exit;
  if (not IsConfigured) or (ExpandConstant('{param:DATAROOT}') <> '') then
    if not RunRunner('setup ' + Quoted(DataPage.Values[0]), Message) then
      ReportFailure(CustomMessage('SetupFailed'), Message);
  if WizardSilent and (not IsPaired) and (PairPage.Values[0] <> '') then
    if not Pair(PairPage.Values[0], PairPage.Values[1]) then
      Failed := True;
  if IsPaired then
    StartRunner;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = PairPage.ID then
    WizardForm.BackButton.Visible := False;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Address, Code: String;
begin
  Result := True;
  if (CurPageID <> PairPage.ID) or WizardSilent then
    Exit;
  Address := Trim(PairPage.Values[0]);
  Code := Trim(PairPage.Values[1]);
  if (Address = '') and (Code = '') then
    Exit;
  if (Address = '') or (Code = '') then
  begin
    MsgBox(CustomMessage('PairMissing'), mbError, MB_OK);
    Result := False;
    Exit;
  end;
  Result := Pair(Address, Code);
  if Result then
    StartRunner;
end;

{ A silent installation has nobody to read the messages. }
function GetCustomSetupExitCode: Integer;
begin
  Result := 0;
  if Failed and WizardSilent then
    Result := SilentFailureCode;
end;

function InitializeUninstall: Boolean;
begin
  Result := SuppressibleMsgBox(CustomMessage('UninstallAgents'), mbConfirmation, MB_YESNO, IDYES) = IDYES;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Message: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    if not RunRunner('autostart off', Message) then
      SuppressibleMsgBox(CustomMessage('StopFailed') + #13#10 + Message, mbError, MB_OK, IDOK);
    RunRunner('stop-agents', Message);
  end;
  if CurUninstallStep = usPostUninstall then
  begin
    { The copies of the program from which the agents ran. }
    DelTree(StateDir + '\program', True, True, True);
    if SuppressibleMsgBox(CustomMessage('UninstallState'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES then
      DelTree(StateDir, True, True, True);
  end;
end;
