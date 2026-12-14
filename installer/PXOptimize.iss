; Instalador do PX Optimize (Inno Setup 6).
; Compilar via scripts\publish.ps1, que passa /DSourceDir e /DArch.

#ifndef SourceDir
  #define SourceDir "..\artifacts\win-x64"
#endif
#ifndef Arch
  #define Arch "win-x64"
#endif
#define AppName "PX Optimize"
#define AppVersion "0.3.0"
#define AppExe "PXOptimize.exe"

[Setup]
AppId={{6F1B7B52-5C1E-4B8C-9D2A-0B7E3C9A2F11}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=PX Optimize contributors
LicenseFile=..\LICENSE
DefaultDirName={autopf}\PX Optimize
DefaultGroupName=PX Optimize
UninstallDisplayIcon={app}\{#AppExe}
SetupIconFile=..\assets\Icons\pxoptimize.ico
OutputDir=..\artifacts\installer
OutputBaseFilename=PXOptimize-Setup-{#AppVersion}-{#Arch}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
MinVersion=10.0.19041
#if Arch == "win-arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif
; Assinatura: configure SignTool no Inno Setup (Tools > Configure Sign Tools) e descomente:
; SignTool=pxsign
; SignedUninstaller=yes

[Languages]
Name: "brazilianportuguese"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[Tasks]
Name: "desktopicon"; Description: "Criar atalho na área de trabalho"; GroupDescription: "Atalhos:"
Name: "startup"; Description: "Iniciar o PX Optimize com o Windows (minimizado na bandeja)"; GroupDescription: "Opções:"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\PX Optimize"; Filename: "{app}\{#AppExe}"
Name: "{group}\Desinstalar PX Optimize"; Filename: "{uninstallexe}"
Name: "{autodesktop}\PX Optimize"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "PXOptimize"; ValueData: """{app}\{#AppExe}"" --minimized"; Tasks: startup; Flags: uninsdeletevalue

[Run]
Filename: "{app}\{#AppExe}"; Description: "Abrir o PX Optimize"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; Remove as tarefas de manutenção agendada criadas pelo aplicativo (se existirem).
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /F /TN ""\PX Optimize - Analise rapida"""; Flags: runhidden; RunOnceId: "DelTask1"
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /F /TN ""\PX Optimize - Limpeza autorizada"""; Flags: runhidden; RunOnceId: "DelTask2"
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /F /TN ""\PX Optimize - Relatorio"""; Flags: runhidden; RunOnceId: "DelTask3"

[UninstallDelete]
Type: filesandordirs; Name: "{commonappdata}\PXOptimize\audit"

[Code]
// Respeita a escolha do usuário sobre manter relatórios e configurações ao desinstalar.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: string;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'PXOptimize');
    DataDir := ExpandConstant('{localappdata}\PXOptimize');
    if DirExists(DataDir) then
      if MsgBox('Deseja também apagar configurações, histórico e relatórios do PX Optimize?' #13#10 + DataDir,
                mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        DelTree(DataDir, True, True, True);
  end;
end;
