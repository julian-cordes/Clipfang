; Setup für Clipfang. Bauen mit installer\build.ps1, das vorher die eigenständige EXE nach publish\ legt.
; Installiert pro Benutzer (keine Adminrechte). Der Datenordner %LOCALAPPDATA%\Clipfang bleibt beim Deinstallieren erhalten.

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif

[Setup]
; Feste AppId, damit spätere Versionen die vorhandene ersetzen statt daneben zu landen. Nie ändern.
AppId={{96F62DB3-CEE9-4C37-81DB-4B8D16DB7B92}
AppName=Clipfang
AppVersion={#AppVersion}
AppVerName=Clipfang {#AppVersion}
DefaultDirName={autopf}\Clipfang
DefaultGroupName=Clipfang
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputDir=..\dist
OutputBaseFilename=Clipfang-Setup-{#AppVersion}
SetupIconFile=..\src\Clipfang.App\app.ico
UninstallDisplayIcon={app}\Clipfang.exe
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes

[Languages]
Name: "de"; MessagesFile: "compiler:Languages\German.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "..\publish\Clipfang.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Clipfang"; Filename: "{app}\Clipfang.exe"
Name: "{autodesktop}\Clipfang"; Filename: "{app}\Clipfang.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Clipfang.exe"; Description: "{cm:LaunchProgram,Clipfang}"; Flags: nowait postinstall skipifsilent

[Code]
function FfmpegInPath(): Boolean;
var
  ResultCode: Integer;
begin
  Result := Exec(ExpandConstant('{cmd}'), '/C where ffmpeg >nul 2>nul && where ffprobe >nul 2>nul', '',
    SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and not WizardSilent() and not FfmpegInPath() then
    MsgBox('Clipfang braucht ffmpeg und ffprobe im PATH, beide wurden nicht gefunden.' + #13#10#13#10 +
      'Installieren zum Beispiel mit:' + #13#10 + 'winget install Gyan.FFmpeg' + #13#10#13#10 +
      'Danach Clipfang neu starten.', mbInformation, MB_OK);
end;
