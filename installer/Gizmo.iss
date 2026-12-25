; Builds "Gizmo Setup.exe". Run build.ps1 instead of this file.
[Setup]
AppId={{6E0B6C0E-9C1B-4C55-9D1B-4B8E6B0F6A21}
AppName=Gizmo
AppVersion={#AppVersion}
AppVerName=Gizmo {#AppVersion}
AppPublisher=Gizmo
DefaultDirName={autopf}\Gizmo
DefaultGroupName=Gizmo
DisableProgramGroupPage=yes
DisableDirPage=no
DisableWelcomePage=no
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputDir={#OutDir}
OutputBaseFilename=Gizmo-Setup
SetupIconFile=..\src\Gizmo\Assets\gizmo.ico
UninstallDisplayIcon={app}\Gizmo.exe
UninstallDisplayName=Gizmo
WizardStyle=modern dynamic
WizardImageFile={#Art}\side.png
WizardSmallImageFile={#Art}\small.png
Compression=lzma2/ultra64
SolidCompression=yes
CloseApplications=no
VersionInfoVersion={#AppVersion}
VersionInfoDescription=Gizmo Setup

[Messages]
WelcomeLabel1=Welcome to Gizmo
WelcomeLabel2=Your sounds and music, straight into your mic.%n%nThis installs Gizmo {#AppVersion}. If you already have Gizmo, it is updated and keeps your sounds and settings.
FinishedHeadingLabel=Gizmo is ready
ClickFinish=Click Finish to close Setup.

[Tasks]
Name: "desktopicon"; Description: "Put Gizmo on the desktop"
Name: "autostart"; Description: "Start Gizmo when my PC starts"; Flags: unchecked

[InstallDelete]
Type: filesandordirs; Name: "{app}\Assets"
Type: files; Name: "{app}\*.dll"
Type: files; Name: "{app}\createdump.exe"

[Files]
Source: "{#AppDir}\*"; DestDir: "{app}"; Excludes: "*.pdb,*.xml,Microsoft.Web.WebView2.WinForms.dll"; Flags: ignoreversion recursesubdirs
; Gizmo runs on .NET. PCs without it get it from Microsoft; the checksum makes sure it is the real one.
Source: "https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/10.0.16/windowsdesktop-runtime-10.0.16-win-x64.exe"; DestDir: "{tmp}"; DestName: "dotnet.exe"; ExternalSize: 60025416; Hash: "cb64d47d25e65b95d9a33acacabc8742bf432db2cc687e0642765566fc3a3fd3"; Flags: external download ignoreversion deleteafterinstall; Check: NeedsDotNet
Source: "THIRD-PARTY-NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Gizmo"; Filename: "{app}\Gizmo.exe"
Name: "{autodesktop}\Gizmo"; Filename: "{app}\Gizmo.exe"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Gizmo"; ValueData: """{app}\Gizmo.exe"" --tray"; Tasks: autostart
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "Gizmo"; Flags: dontcreatekey uninsdeletevalue

[Run]
Filename: "{tmp}\dotnet.exe"; Parameters: "/install /quiet /norestart"; StatusMsg: "Installing .NET from Microsoft. Windows may ask for permission..."; Flags: shellexec waituntilterminated; Check: NeedsDotNet
Filename: "{app}\Gizmo.exe"; Parameters: "--fetch-tools"; StatusMsg: "Getting the link downloader..."; Flags: runasoriginaluser skipifsilent
Filename: "{app}\Gizmo.exe"; Description: "Open Gizmo"; Flags: nowait postinstall skipifsilent runasoriginaluser

[UninstallRun]
Filename: "{app}\Gizmo.exe"; Parameters: "--quit"; RunOnceId: "QuitGizmo"

[UninstallDelete]
Type: filesandordirs; Name: "{localappdata}\Gizmo"

[Code]
var
  DotNetKnown, DotNetMissing: Boolean;

{ True if this PC has no .NET Desktop Runtime 8 or newer. Looked up once, before anything is installed. }
function NeedsDotNet: Boolean;
var
  Found: TFindRec;
begin
  if not DotNetKnown then begin
    DotNetKnown := True;
    DotNetMissing := True;
    if FindFirst(ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App\*'), Found) then begin
      repeat
        if StrToIntDef(Copy(Found.Name, 1, Pos('.', Found.Name) - 1), 0) >= 8 then DotNetMissing := False;
      until not FindNext(Found);
      FindClose(Found);
    end;
  end;
  Result := DotNetMissing;
end;

{ A running Gizmo is asked to close itself, so its files can be replaced. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  if FileExists(ExpandConstant('{app}\Gizmo.exe')) then
    Exec(ExpandConstant('{app}\Gizmo.exe'), '--quit', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Result := '';
end;
