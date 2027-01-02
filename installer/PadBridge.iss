; Instalador do PadBridge (Inno Setup 6). Gerado pelo GitHub Actions:
;   iscc /DAppVersion=0.4.0 /DSourceExe=publish\fd\PadBridge.exe installer\PadBridge.iss
; Instala o app, baixa o .NET Desktop Runtime 10 se faltar e, ao desinstalar, devolve o controle e remove a inicialização.
; ViGEmBus e HidHide são oferecidos pelo próprio app na primeira vez (tela Atualizações, com download conferido).

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceExe
  #define SourceExe "..\publish\fd\PadBridge.exe"
#endif

[Setup]
AppId={{6F1D3A52-9C3E-4B0E-9A77-2B8C1E5D0F41}
AppName=PadBridge
AppVersion={#AppVersion}
AppVerName=PadBridge {#AppVersion}
AppPublisher=PadBridge contributors
AppPublisherURL=https://github.com/MatheusLobo/PadBridge
AppSupportURL=https://github.com/MatheusLobo/PadBridge/issues
AppUpdatesURL=https://github.com/MatheusLobo/PadBridge/releases
DefaultDirName={autopf}\PadBridge
DefaultGroupName=PadBridge
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
OutputDir=..\dist
OutputBaseFilename=PadBridge-Setup
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
UninstallDisplayIcon={app}\PadBridge.exe
UninstallDisplayName=PadBridge
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "ptbr"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceExe}"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\PadBridge"; Filename: "{app}\PadBridge.exe"
Name: "{autodesktop}\PadBridge"; Filename: "{app}\PadBridge.exe"; Tasks: desktopicon

[Run]
Filename: "{tmp}\windowsdesktop-runtime-win-x64.exe"; Parameters: "/install /quiet /norestart"; \
  StatusMsg: "Instalando o .NET Desktop Runtime 10..."; Check: NeedsDotNet; Flags: waituntilterminated
; Sem "skipifsilent": na atualização pelo próprio app (modo silencioso) o PadBridge também reabre.
Filename: "{app}\PadBridge.exe"; Description: "{cm:LaunchProgram,PadBridge}"; Flags: nowait postinstall

[UninstallRun]
Filename: "{app}\PadBridge.exe"; Parameters: "--uninstall"; RunOnceId: "PadBridgeUninstall"; Flags: runhidden waituntilterminated

[Code]
var
  DownloadPage: TDownloadWizardPage;
  DotNetDownloaded: Boolean;

function DotNetPresent: Boolean;
var
  FindRec: TFindRec;
begin
  Result := FindFirst(ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App\10.*'), FindRec);
  if Result then FindClose(FindRec);
end;

function NeedsDotNet: Boolean;
begin
  Result := DotNetDownloaded and FileExists(ExpandConstant('{tmp}\windowsdesktop-runtime-win-x64.exe'));
end;

// Espera o PadBridge que pediu a atualização fechar (até 15 s).
function InitializeSetup: Boolean;
var
  I: Integer;
begin
  I := 0;
  while CheckForMutexes('Local\PadBridge.Instance') and (I < 30) do
  begin
    Sleep(500);
    I := I + 1;
  end;
  Result := True;
end;

procedure InitializeWizard;
begin
  DownloadPage := CreateDownloadPage(SetupMessage(msgWizardPreparing), SetupMessage(msgPreparingDesc), nil);
end;

// Baixa o .NET Desktop Runtime 10 (link oficial da Microsoft) só se ainda não estiver instalado.
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  DotNetDownloaded := False;
  if DotNetPresent then Exit;
  DownloadPage.Clear;
  DownloadPage.Add('https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe', 'windowsdesktop-runtime-win-x64.exe', '');
  DownloadPage.Show;
  try
    try
      DownloadPage.Download;
      DotNetDownloaded := True;
    except
      // (uma linha não pode começar com "#": o pré-processador do Inno acha que é um comando)
      Result := 'Não foi possível baixar o .NET Desktop Runtime 10: ' + GetExceptionMessage + #13#10 +
        'Instale manualmente em https://dotnet.microsoft.com/download/dotnet/10.0 e rode o instalador de novo.';
    end;
  finally
    DownloadPage.Hide;
  end;
end;
