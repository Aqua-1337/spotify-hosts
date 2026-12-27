#ifndef PayloadDir
  #error PayloadDir must point to the built application
#endif
#ifndef OutputDir
  #error OutputDir must point to the output directory
#endif
#ifndef AppVersion
  #define AppVersion "1.6.0"
#endif

[Setup]
AppId={{D2F00C29-4BBD-4C6D-B174-4859A8C13545}
AppName=Spotify Hosts
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}.0
VersionInfoTextVersion={#AppVersion}
VersionInfoProductVersion={#AppVersion}.0
VersionInfoProductTextVersion={#AppVersion}
VersionInfoDescription=Spotify Hosts Setup
DefaultDirName={autopf}\Spotify Hosts Tray
UsePreviousAppDir=no
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=admin
MinVersion=10.0
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir={#OutputDir}
OutputBaseFilename=SpotifyHosts-{#AppVersion}-Setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
SetupIconFile={#PayloadDir}\app.ico
WizardSmallImageFile={#PayloadDir}\wizard-small.png
WizardImageFile={#PayloadDir}\wizard-side.png
UninstallDisplayIcon={app}\SpotifyHosts.exe,-32512
UninstallFilesDir={app}
CloseApplications=yes
RestartApplications=no
LicenseFile=..\LICENSE

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Files]
Source: "{#PayloadDir}\SpotifyHosts.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PayloadDir}\SpotifyHosts.config"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion

[Run]
Filename: "{app}\SpotifyHosts.exe"; Parameters: "--settings"; Description: "Открыть Spotify Hosts"; Flags: nowait postinstall skipifsilent runasoriginaluser

[UninstallRun]
Filename: "{app}\SpotifyHosts.exe"; Parameters: "--request-exit"; Flags: runhidden waituntilterminated; RunOnceId: "RequestExit"
Filename: "{app}\SpotifyHosts.exe"; Parameters: "--uninstall-current-user"; Flags: runhidden waituntilterminated; RunOnceId: "RemoveWorker"

[Code]
function InitializeSetup(): Boolean;
var Release: Cardinal;
begin
  Result := RegQueryDWordValue(HKLM, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', Release) and (Release >= 528040);
  if not Result then
    MsgBox('Установите .NET Framework 4.8 или новее, затем снова запустите установщик Spotify Hosts.', mbError, MB_OK);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ExitCode: Integer;
  StateText: AnsiString;
  Probe, StateFile: String;
  Attempt: Integer;
begin
  Result := '';
  ExtractTemporaryFile('SpotifyHosts.exe');
  ExtractTemporaryFile('SpotifyHosts.config');
  ExtractTemporaryFile('LICENSE');
  Probe := ExpandConstant('{tmp}\SpotifyHosts.exe');
  StateFile := ExpandConstant('{tmp}\installer-state.txt');
  if not Exec(Probe, '--installer-state "' + StateFile + '"', ExpandConstant('{tmp}'), SW_HIDE, ewWaitUntilTerminated, ExitCode) or (ExitCode <> 0) then
  begin
    Result := 'Не удалось проверить, запущен ли Spotify Hosts. Закройте программу и повторите установку.';
    Exit;
  end;
  if not LoadStringFromFile(StateFile, StateText) or (Pos('InteractiveUser=True', String(StateText)) = 0) then
  begin
    Result := 'Войдите в Windows под учётной записью администратора и снова запустите установщик.';
    Exit;
  end;
  if Pos('Running=True', String(StateText)) <> 0 then
  begin
    Exec(Probe, '--request-exit', ExpandConstant('{tmp}'), SW_HIDE, ewWaitUntilTerminated, ExitCode);
    for Attempt := 1 to 10 do
    begin
      Sleep(500);
      if Exec(Probe, '--installer-state "' + StateFile + '"', ExpandConstant('{tmp}'), SW_HIDE, ewWaitUntilTerminated, ExitCode) and (ExitCode = 0) then
        if LoadStringFromFile(StateFile, StateText) and (Pos('Running=False', String(StateText)) <> 0) then
          Exit;
    end;
    Result := 'Щёлкните правой кнопкой по значку Spotify Hosts рядом с часами, выберите «Выход» и повторите установку.';
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var ExitCode: Integer;
begin
  if CurStep = ssPostInstall then
    if not Exec(ExpandConstant('{app}\SpotifyHosts.exe'), '--install-current-user', ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, ExitCode) or (ExitCode <> 0) then
      RaiseException('Не удалось настроить помощника. Войдите в Windows под учётной записью администратора и повторите установку.');
  if CurStep = ssDone then
    if not Exec(ExpandConstant('{app}\SpotifyHosts.exe'), '--cleanup-legacy-uninstaller', ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, ExitCode) or (ExitCode <> 0) then
      MsgBox('Spotify Hosts установлен. Часть файлов старой версии осталась в папке uninstall. Подробности есть на вкладке «Журнал».', mbInformation, MB_OK);
end;
