; © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
;
; The installer of WG-Frog for Inno Setup 7. Its program is built with -p:ForInstaller=true (see the project file); build.bat does both.
;   ISCC setup.iss                        takes the program from output\installer-program
;   ISCC /DPackage=folder /O<out> setup.iss    takes it from another folder
;
; The program goes to its own folder, because Program Files\WG-Frog belongs to the service and WG-Frog-okno to the copy started after sign-in.
; Both are created and removed by the program itself. The tunnels stay in %LOCALAPPDATA%\WG-Frog and Setup never touches them.

#ifndef Package
  #define Package "..\output\installer-program"
#endif
#define FullVersion GetVersionNumbersString(Package + "\WG-Frog.exe")
#define Version Copy(FullVersion, 1, RPos(".", FullVersion) - 1)

[Setup]
; Never change AppId: an update recognizes the installed program by it.
AppId={{37793D37-F79A-4AB1-A5AE-F59C64B3B390}
AppName=WG-Frog
AppVersion={#Version}
AppVerName=WG-Frog {#Version}
AppPublisher=Dominik Żabiński
AppPublisherURL=https://github.com/zaba44/WG-Frog
AppSupportURL=https://github.com/zaba44/WG-Frog/issues
AppUpdatesURL=https://github.com/zaba44/WG-Frog/releases
AppCopyright=© 2026 Dominik Żabiński
VersionInfoVersion={#FullVersion}
; The program checks this path itself (Service\InstalledProgram.cs), so it cannot be chosen.
DefaultDirName={autopf}\WG-Frog-app
DisableDirPage=yes
UsePreviousAppDir=no
DisableProgramGroupPage=yes
PrivilegesRequired=admin
SetupArchitecture=x64
; The drivers must match Windows itself, so an emulated x64 is not enough.
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0
; Every window holds this mutex, whichever folder it runs from, also in the versions from before the installer.
AppMutex=Global\FrogVXLAN
SetupMutex=Global\WG-Frog-setup
CloseApplications=no
WizardStyle=modern dynamic
WizardSmallImageFile=..\Graphics\frog.png
SetupIconFile=..\app.ico
UninstallDisplayIcon={app}\WG-Frog.exe
UninstallDisplayName=WG-Frog
Compression=lzma2/max
SolidCompression=yes
OutputDir=..\output\installer
OutputBaseFilename=WG-Frog-Setup-{#Version}-x64

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "pl"; MessagesFile: "compiler:Languages\Polish.isl"

[Messages]
en.SetupAppRunningError=WG-Frog is running, and its files cannot be replaced now.%n%nRight-click the WG-Frog icon near the clock and choose “Quit”. Then click OK. The tunnels will disconnect until the program starts again.
pl.SetupAppRunningError=WG-Frog działa i nie można teraz podmienić jego plików.%n%nKliknij prawym przyciskiem ikonę WG-Frog przy zegarze i wybierz „Zakończ”. Potem kliknij OK. Tunele rozłączą się do ponownego uruchomienia programu.
en.UninstallAppRunningError=WG-Frog is running.%n%nRight-click the WG-Frog icon near the clock and choose “Quit”. Then click OK.
pl.UninstallAppRunningError=WG-Frog działa.%n%nKliknij prawym przyciskiem ikonę WG-Frog przy zegarze i wybierz „Zakończ”. Potem kliknij OK.
en.ConfirmUninstall=Remove %1 from this computer? Its tunnels will disconnect, also those connected before sign-in.
pl.ConfirmUninstall=Usunąć %1 z tego komputera? Jego tunele się rozłączą, także te łączone przed zalogowaniem.

[CustomMessages]
en.Newer=A newer version of WG-Frog (%1) is installed. Replace it with version %2?
pl.Newer=Na tym komputerze jest nowszy WG-Frog (%1). Zastąpić go wersją %2?
en.WrongFolder=WG-Frog can be installed only in %1. Run Setup without the DIR parameter.
pl.WrongFolder=WG-Frog można zainstalować tylko w %1. Uruchom instalator bez parametru DIR.
en.DeleteTunnels=Delete the tunnels and settings of the account %1 too?%n%nFolder: %2%n%nThis cannot be undone. If you choose “No”, they will be waiting for you after you install WG-Frog again.
pl.DeleteTunnels=Usunąć też tunele i ustawienia konta %1?%n%nFolder: %2%n%nTego nie da się cofnąć. Jeśli wybierzesz „Nie”, będą czekały, gdy znowu zainstalujesz WG-Frog.
en.CleanupFailed=WG-Frog could not remove its service and settings from Windows (code %1). Its files may be damaged. It is best to install WG-Frog again and then uninstall it.%n%nDelete only the program files anyway? Its service and starting after sign-in may stay in Windows.
pl.CleanupFailed=WG-Frog nie zdołał usunąć swojej usługi i ustawień z Windows (kod %1). Jego pliki mogą być uszkodzone. Najlepiej zainstaluj WG-Frog jeszcze raz i wtedy go odinstaluj.%n%nUsunąć mimo to same pliki programu? Usługa i uruchamianie po zalogowaniu mogą zostać w Windows.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[InstallDelete]
; Libraries unpacked from the previous exe. The program unpacks its own again.
Type: filesandordirs; Name: "{app}\biblioteki"

[Dirs]
Name: "{app}\biblioteki"
Name: "{app}\temp"

[Files]
; Listed one by one: people run the program from its output folder, and a wildcard would put their tunnels into the installer.
Source: "{#Package}\WG-Frog.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\Autostart\WG-Frog-start.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\driver\*"; DestDir: "{app}\driver"; Flags: ignoreversion recursesubdirs
Source: "..\Help\help.*.md"; DestDir: "{app}\Help"; Flags: ignoreversion
Source: "..\docs\main*.png"; DestDir: "{app}\docs"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\NOTICE.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.pl.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Package}\licenses\dotnet\*"; DestDir: "{app}\licenses\dotnet"; Flags: ignoreversion skipifsourcedoesntexist

[Icons]
Name: "{autoprograms}\WG-Frog"; Filename: "{app}\WG-Frog-start.exe"; IconFilename: "{app}\WG-Frog.exe"
Name: "{autodesktop}\WG-Frog"; Filename: "{app}\WG-Frog-start.exe"; IconFilename: "{app}\WG-Frog.exe"; Tasks: desktopicon

[Run]
; With the rights of Setup, so that Windows does not ask for consent a second time.
Filename: "{app}\WG-Frog-start.exe"; Description: "{cm:LaunchProgram,WG-Frog}"; Flags: postinstall nowait skipifsilent runascurrentuser

[UninstallDelete]
Type: filesandordirs; Name: "{app}\biblioteki"
Type: filesandordirs; Name: "{app}\temp"
Type: files; Name: "{app}\WG-Frog-blad.txt"

[Code]
function InitializeSetup: Boolean;
var
  Present, Mine: Int64;
  Text: String;
begin
  Result := True;
  if not GetPackedVersion(ExpandConstant('{autopf}\WG-Frog-app\WG-Frog.exe'), Present) then exit;
  if not StrToVersion('{#FullVersion}', Mine) then exit;
  if ComparePackedVersion(Present, Mine) <= 0 then exit;
  Text := VersionToStr(Present);
  Result := SuppressibleMsgBox(FmtMessage(CustomMessage('Newer'), [Text, '{#FullVersion}']), mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES;
end;

// The page with the folder is hidden, but the DIR parameter still works, and Program Files\WG-Frog belongs to the service.
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Folder: String;
begin
  Result := '';
  Folder := ExpandConstant('{autopf}\WG-Frog-app');
  if CompareText(RemoveBackslashUnlessRoot(ExpandConstant('{app}')), Folder) <> 0 then
    Result := FmtMessage(CustomMessage('WrongFolder'), [Folder]);
end;

// The program itself takes back the service, the startup task, the adapter and the firewall rules. If it cannot, its files must stay:
// without them nothing could remove the rest.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Arguments, Data: String;
  Code: Integer;
  Started: Boolean;
begin
  if CurUninstallStep <> usUninstall then exit;
  Arguments := '--uninstall-cleanup';
  Data := ExpandConstant('{localappdata}\WG-Frog');
  if UninstallSilent then
    Arguments := Arguments + ' --quiet'
  else if DirExists(Data) and not FileExists(Data + '\WG-Frog.exe') then   // with the program there, it is the folder of a zip copy
    if MsgBox(FmtMessage(CustomMessage('DeleteTunnels'), [GetUserNameString, Data]), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      Arguments := Arguments + ' --delete-data';
  Started := Exec(ExpandConstant('{app}\WG-Frog-start.exe'), Arguments, '', SW_SHOWNORMAL, ewWaitUntilTerminated, Code);
  if Started and (Code = 0) then exit;
  Log('Cleanup failed: ' + IntToStr(Code));
  if not (Started and (Code = 1)) and not UninstallSilent then   // 1 = the program has shown the reason
    if MsgBox(FmtMessage(CustomMessage('CleanupFailed'), [IntToStr(Code)]), mbError, MB_YESNO or MB_DEFBUTTON2) = IDYES then exit;
  Abort;
end;
