; Family Screen Warden: the installer (Inno Setup 6). Built by .github/workflows/windows.yml:
;   iscc /DAppVersion=1.0.12 /DSourceDir=..\out installer\FamilyScreenWarden.iss
; The result is dist\FamilyScreenWarden-Setup.exe (the version is inside the file, not in its name).
;
; - Installs to C:\Program Files\Family Screen Warden (admin only: kids can't change it).
; - A new install ends with the setup wizard (the server address and the code are read from the installer's own file
;   name when it came from a setup link: "FamilyScreenWarden-Setup [app.familyscreenwarden.com ABCD2345].exe"). It lists the PC's Windows
;   accounts; the grown-up picks which one is each kid. "Family Screen Warden setup" in the Start menu opens it again later.
; - Updates run silently (/VERYSILENT /UPDATE=1, started by the app itself): stop the service, swap the files, start it.
; - Uninstall (Settings > Apps, admin password) removes the service, the launcher, the browser settings and the files.

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\out"
#endif

[Setup]
AppId={{B7C2F0A4-5D3E-4E8B-9A61-2C7F4D1E8A35}
AppName=Family Screen Warden
AppVersion={#AppVersion}
AppVerName=Family Screen Warden {#AppVersion}
AppPublisher=Family Screen Warden
AppPublisherURL=https://familyscreenwarden.com
AppSupportURL=https://familyscreenwarden.com
AppCopyright=Family Screen Warden
VersionInfoVersion={#AppVersion}
VersionInfoCompany=Family Screen Warden
VersionInfoDescription=Family Screen Warden setup
VersionInfoProductName=Family Screen Warden
DefaultDirName={autopf}\Family Screen Warden
DisableWelcomePage=no
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\dist
OutputBaseFilename=FamilyScreenWarden-Setup
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; The brand: the green shield on the dashboard's dark blue (made by tools\make-icons.py).
SetupIconFile=..\assets\app.ico
WizardImageFile=..\assets\installer-side.bmp
WizardSmallImageFile=..\assets\installer-small.bmp
UninstallDisplayName=Family Screen Warden
UninstallDisplayIcon={app}\ScreenWardenUi.exe
CloseApplications=no
RestartApplications=no
MinVersion=10.0.17763

[Messages]
WelcomeLabel1=Family Screen Warden
WelcomeLabel2=This puts [name/ver] on this PC.%n%nWhen it finishes, the setup opens: you connect this PC to your Family Screen Warden account with the code from the parent console, and pick which Windows account belongs to each kid.%n%nYou need to be an administrator on this PC.
FinishedHeadingLabel=Family Screen Warden is on this PC
FinishedLabel=Next: set up this PC. You'll need the code from the parent console.
FinishedLabelNoIcons=Next: set up this PC. You'll need the code from the parent console.
ClickFinish=Click Finish to close this window.

[Files]
; Everything the build put in out\: the service (ScreenWarden.exe), the screen program (ScreenWardenUi.exe), the
; launcher/setup pages and fonts, and the remote-desktop helper (ScreenWardenRemoteHelper.exe), which CI builds from
; the pinned Apex RMM agent (windows/REMOTE.md). All land in {app}.
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
; For grown-ups (it asks for an administrator). Kids on the launcher never see the Start menu.
Name: "{autoprograms}\Family Screen Warden setup"; Filename: "{app}\ScreenWardenUi.exe"; Parameters: "--setup"; Comment: "Pick which Windows accounts are kids, and change the PC's Family Screen Warden settings"

[Run]
; A new computer: the setup wizard (as the grown-up who installed it). An update: just start the service again.
Filename: "{app}\ScreenWardenUi.exe"; Parameters: "--setup --from ""{srcexe}"""; Description: "Set up this PC with Family Screen Warden"; Flags: postinstall nowait skipifsilent; Check: not IsConfigured
Filename: "{app}\ScreenWarden.exe"; Parameters: "service-start"; Flags: runhidden waituntilterminated; Check: IsConfigured

[UninstallRun]
Filename: "{app}\ScreenWarden.exe"; Parameters: "uninstall --quiet"; Flags: runhidden waituntilterminated; RunOnceId: "RemoveService"

[UninstallDelete]
Type: filesandordirs; Name: "{commonappdata}\FamilyScreenWarden"

[Code]
function IsConfigured: Boolean;
begin
  Result := FileExists(ExpandConstant('{commonappdata}\FamilyScreenWarden\config.json'));
end;

// Stop the service and the kid's screen program so their files can be replaced.
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  Exec(ExpandConstant('{sys}\sc.exe'), 'stop ScreenWarden', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM ScreenWardenUi.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM ScreenWardenRemoteHelper.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Sleep(2500);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM ScreenWarden.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Result := '';
end;
