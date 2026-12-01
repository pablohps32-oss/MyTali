; My Tali — Script do Instalador Windows (Inno Setup 7/6)
; Produz: MyTali_Setup.exe
; Regra 3.0: Instalação limpa sem executar alterações automáticas no registro ou serviços.

#define MyAppExeName "MyTali.exe"
#ifndef MyReleaseCandidate
#define MyReleaseCandidate 0
#endif
#if MyReleaseCandidate
#define MyAppName "My Tali — CANDIDATO DEV — SEM ASSINATURA / NÃO VALIDADO"
#else
#define MyAppName "My Tali - Beta"
#endif
#ifndef MyOutputBaseFilename
#define MyOutputBaseFilename "MyTali_Setup"
#endif
#ifndef MyDistDir
#define MyDistDir "..\dist\win-x64"
#endif

[Setup]
AppId={{8D6B4A1E-301F-49D2-9B61-7C3042C5E931}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher=Pablo H. P. Silva (Sable)
AppCopyright=© 2026 Pablo H. P. Silva. Licenciado sob GNU GPL v3.0. Thalita Azevedo d M é a inspiração do projeto.
SetupIconFile=..\dotnet\src\Thalita.UI\Assets\MyTali.ico
DefaultDirName={autopf}\My Tali
UsePreviousAppDir=yes
DefaultGroupName=My Tali
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22000
PrivilegesRequired=admin
CloseApplications=yes
RestartApplications=no
Uninstallable=yes
OutputDir=..\dist\installer
OutputBaseFilename={#MyOutputBaseFilename}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
LicenseFile=..\LICENSE
InfoBeforeFile=..\BETA_NOTES.txt
UninstallDisplayIcon={app}\{#MyAppExeName}

[Languages]
Name: "portuguesebr"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#MyDistDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\Manual do Usuário"; Filename: "{app}\MANUAL_DO_USUARIO.md"
Name: "{group}\Modelo de Segurança"; Filename: "{app}\SECURITY_MODEL.md"
Name: "{group}\Avisos de Terceiros"; Filename: "{app}\THIRD_PARTY_NOTICES.md"
Name: "{group}\Autoria e Proteção Intelectual"; Filename: "{app}\INTELLECTUAL_PROPERTY.md"
Name: "{group}\Desinstalar {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[Code]
function InitializeSetup(): Boolean;
var
  ExistingVersionText: String;
  ExistingVersion: Int64;
  NewVersion: Int64;
begin
  Result := True;

  if IsArm64 then
  begin
    MsgBox('Esta versão do My Tali requer Windows 11 x64. Windows ARM64 não é suportado por este instalador.', mbError, MB_OK);
    Result := False;
    Exit;
  end;

  if RegQueryStringValue(HKLM64,
    'Software\Microsoft\Windows\CurrentVersion\Uninstall\{8D6B4A1E-301F-49D2-9B61-7C3042C5E931}_is1',
    'DisplayVersion', ExistingVersionText) then
  begin
    if (not StrToVersion(ExistingVersionText, ExistingVersion)) or
       (not StrToVersion('{#MyAppVersion}', NewVersion)) then
    begin
      MsgBox('Não foi possível comparar com segurança a versão já instalada. Para evitar downgrade ou perda de dados, a instalação foi cancelada.', mbError, MB_OK);
      Result := False;
      Exit;
    end;

    if ComparePackedVersion(NewVersion, ExistingVersion) < 0 then
    begin
      MsgBox('A versão instalada (' + ExistingVersionText + ') é mais recente que esta versão (' + '{#MyAppVersion}' + '). O downgrade foi bloqueado.', mbError, MB_OK);
      Result := False;
      Exit;
    end;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  SharedDataPath: String;
begin
  if (CurUninstallStep = usPostUninstall) and not UninstallSilent then
  begin
    SharedDataPath := ExpandConstant('{commonappdata}\ProjectThalita');
    if DirExists(SharedDataPath) and
       (MsgBox('Deseja apagar os dados compartilhados do My Tali em ProgramData? Isso remove diário de alterações, cópias de reversão, quarentena e relatórios e pode impedir a recuperação de ajustes antigos. A opção padrão é manter os dados.', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES) then
    begin
      if not DelTree(SharedDataPath, True, True, True) then
        MsgBox('Alguns dados compartilhados não puderam ser removidos e foram preservados. Confira permissões e links do sistema antes de tentar novamente.', mbError, MB_OK);
    end;
  end;
end;
