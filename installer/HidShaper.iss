#ifndef MyAppVersion
  #define MyAppVersion "1.0.2"
#endif

#define MyAppName "HidShaper"
#define MyAppPublisher "hmnijp"
#define MyAppURL "https://github.com/hmnijp/hidshaper"
#define MyAppExeName "hidshaper.exe"

[Setup]
AppId={{9C2405B8-FEFC-463E-8C7C-8A194A499573}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
AppUpdatesURL={#MyAppURL}
DefaultDirName={autopf}\{#MyAppName}
DisableProgramGroupPage=yes
DisableWelcomePage=yes
LicenseFile=..\LICENSE
OutputDir=..\release
OutputBaseFilename=hidshaper-{#MyAppVersion}-setup
SetupIconFile=..\assets\icon.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
WizardSizePercent=130
MinVersion=10.0
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
VersionInfoCompany={#MyAppPublisher}
VersionInfoDescription={#MyAppName} Setup
VersionInfoProductName={#MyAppName}
VersionInfoProductVersion={#MyAppVersion}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[LangOptions]
DialogFontName=Segoe UI
DialogFontSize=11
WelcomeFontName=Segoe UI
WelcomeFontSize=15

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: checkedonce
Name: "startmenuicon"; Description: "Create a Start Menu shortcut"; GroupDescription: "Additional shortcuts:"; Flags: checkedonce

[Files]
Source: "..\artifacts\release\publish\hidshaper.exe"; DestDir: "{app}"; Flags: ignoreversion

[InstallDelete]
Type: files; Name: "{app}\Uninstall.exe"

[Registry]
Root: HKLM; Subkey: "Software\Microsoft\Windows\CurrentVersion\Uninstall\HidShaper"; Flags: deletekey

[Icons]
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: startmenuicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch {#MyAppName}"; Flags: nowait postinstall skipifsilent

[Code]
var
  CopyNet8Button, CopyUsbIpButton, CopyHidHideButton: TNewButton;
  CommandNet8Edit, CommandUsbIpEdit, CommandHidHideEdit: TNewEdit;
  StatusNet8Label, StatusUsbIpLabel, StatusHidHideLabel: TNewStaticText;
  RecheckButton: TNewButton;
  DependenciesPageID: Integer;

procedure LinkLabelOnLinkClick(Sender: TObject; const Link: string; LinkType: TSysLinkType);
var
  ErrorCode: Integer;
begin
  if LinkType = sltURL then
    ShellExecAsOriginalUser('open', Link, '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
end;

procedure CopyWingetClick(Sender: TObject);
var
  CommandEdit: TNewEdit;
begin
  if Sender = CopyNet8Button then
  begin
    CommandEdit := CommandNet8Edit;
    CopyNet8Button.Caption := 'Copied';
  end
  else if Sender = CopyUsbIpButton then
  begin
    CommandEdit := CommandUsbIpEdit;
    CopyUsbIpButton.Caption := 'Copied';
  end
  else
  begin
    CommandEdit := CommandHidHideEdit;
    CopyHidHideButton.Caption := 'Copied';
  end;
  CommandEdit.SelectAll;
  SendMessage(CommandEdit.Handle, $0301, 0, 0);
end;

function DirHasDotNet8(const Dir: string): Boolean;
var
  FindRec: TFindRec;
begin
  Result := False;
  if not DirExists(Dir) then Exit;
  if FindFirst(AddBackslash(Dir) + '8.*', FindRec) then
  begin
    try
      repeat
        if ((FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0) and
           (FindRec.Name <> '.') and (FindRec.Name <> '..') then
        begin
          Result := True;
          Exit;
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;

function IsDotNet8Installed(): Boolean;
begin
  Result := DirHasDotNet8(ExpandConstant('{commonpf}\dotnet\shared\Microsoft.WindowsDesktop.App')) or
            DirHasDotNet8(ExpandConstant('{commonpf32}\dotnet\shared\Microsoft.WindowsDesktop.App'));
end;

function IsOnPath(const ExeName: string): Boolean;
var
  PathValue, Dir: string;
  I, StartPos: Integer;
begin
  Result := False;
  PathValue := GetEnv('PATH');
  StartPos := 1;
  for I := 1 to Length(PathValue) + 1 do
  begin
    if (I > Length(PathValue)) or ((I <= Length(PathValue)) and (PathValue[I] = ';')) then
    begin
      Dir := Trim(Copy(PathValue, StartPos, I - StartPos));
      if (Dir <> '') and FileExists(AddBackslash(Dir) + ExeName) then
      begin
        Result := True;
        Exit;
      end;
      StartPos := I + 1;
    end;
  end;
end;

function IsUsbIpInstalled(): Boolean;
begin
  Result := FileExists(ExpandConstant('{commonpf}\USBip\usbip.exe')) or
            FileExists(ExpandConstant('{commonpf}\usbip-win2\usbip.exe')) or
            IsOnPath('usbip.exe');
end;

function IsHidHideInstalled(): Boolean;
begin
  Result := RegKeyExists(HKEY_LOCAL_MACHINE, 'SYSTEM\CurrentControlSet\Services\HidHide') or
            RegKeyExists(HKEY_LOCAL_MACHINE, 'SYSTEM\CurrentControlSet\Services\HidHideFilter') or
            FileExists(ExpandConstant('{commonpf}\Nefarius Software Solutions\HidHide\HidHideCLI.exe')) or
            FileExists(ExpandConstant('{commonpf}\Nefarius Software Solutions\HidHide\x64\HidHideCLI.exe')) or
            FileExists(ExpandConstant('{commonpf}\Nefarius Software Solutions\HidHide\x86\HidHideCLI.exe')) or
            IsOnPath('HidHideCLI.exe');
end;

procedure UpdateStatus(StatusLabel: TNewStaticText; Installed: Boolean);
begin
  if Installed then
  begin
    StatusLabel.Caption := 'Installed';
    StatusLabel.Font.Color := clGreen;
  end
  else
  begin
    StatusLabel.Caption := 'Not detected';
    StatusLabel.Font.Color := clRed;
  end;
end;

procedure RefreshDependencyStatuses();
begin
  if StatusNet8Label = nil then Exit;
  UpdateStatus(StatusNet8Label, IsDotNet8Installed());
  UpdateStatus(StatusUsbIpLabel, IsUsbIpInstalled());
  UpdateStatus(StatusHidHideLabel, IsHidHideInstalled());
end;

procedure RecheckClick(Sender: TObject);
begin
  RefreshDependencyStatuses();
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = DependenciesPageID then
    RefreshDependencyStatuses();
end;

function AddDependency(Page: TWizardPage; var Top: Integer; const NameLink, Description, HomepageUrl, DownloadUrl, DownloadName, WingetCommand: string; var OutStatus: TNewStaticText; var OutEdit: TNewEdit): TNewButton;
var
  LinkLabel: TNewLinkLabel;
  StatusLabel: TNewStaticText;
  CaptionLabel: TNewStaticText;
  CommandEdit: TNewEdit;
  CopyBtn: TNewButton;
  Width: Integer;
begin
  Width := Page.SurfaceWidth;

  LinkLabel := TNewLinkLabel.Create(WizardForm);
  LinkLabel.Parent := Page.Surface;
  LinkLabel.Left := 0;
  LinkLabel.Top := Top;
  LinkLabel.AutoSize := False;
  LinkLabel.Width := Width - ScaleX(140);
  LinkLabel.UseVisualStyle := HighContrastActive;
  LinkLabel.OnLinkClick := @LinkLabelOnLinkClick;
  LinkLabel.Caption := '<a href="' + HomepageUrl + '">' + NameLink + '</a> - ' + Description;
  LinkLabel.AdjustHeight;

  StatusLabel := TNewStaticText.Create(WizardForm);
  StatusLabel.Parent := Page.Surface;
  StatusLabel.Left := Width - ScaleX(134);
  StatusLabel.Top := Top + ScaleY(2);
  StatusLabel.AutoSize := False;
  StatusLabel.Width := ScaleX(134);
  StatusLabel.Height := ScaleY(26);
  StatusLabel.Alignment := taRightJustify;
  StatusLabel.WordWrap := False;
  StatusLabel.Font.Style := [fsBold];
  StatusLabel.Caption := '';

  Top := LinkLabel.Top + LinkLabel.Height + ScaleY(3);

  LinkLabel := TNewLinkLabel.Create(WizardForm);
  LinkLabel.Parent := Page.Surface;
  LinkLabel.Left := 0;
  LinkLabel.Top := Top;
  LinkLabel.AutoSize := False;
  LinkLabel.Width := Width;
  LinkLabel.UseVisualStyle := HighContrastActive;
  LinkLabel.OnLinkClick := @LinkLabelOnLinkClick;
  LinkLabel.Caption := 'Download: <a href="' + DownloadUrl + '">' + DownloadName + '</a>';
  LinkLabel.AdjustHeight;
  Top := LinkLabel.Top + LinkLabel.Height + ScaleY(4);

  CaptionLabel := TNewStaticText.Create(WizardForm);
  CaptionLabel.Parent := Page.Surface;
  CaptionLabel.Left := 0;
  CaptionLabel.Top := Top;
  CaptionLabel.AutoSize := True;
  CaptionLabel.Font.Color := clGray;
  CaptionLabel.Caption := 'winget CLI setup:';
  Top := CaptionLabel.Top + CaptionLabel.Height + ScaleY(3);

  CommandEdit := TNewEdit.Create(WizardForm);
  CommandEdit.Parent := Page.Surface;
  CommandEdit.Left := 0;
  CommandEdit.Top := Top;
  CommandEdit.Width := Width - ScaleX(112);
  CommandEdit.Height := ScaleY(32);
  CommandEdit.Text := WingetCommand;
  CommandEdit.ReadOnly := True;
  CommandEdit.TabStop := False;

  CopyBtn := TNewButton.Create(WizardForm);
  CopyBtn.Parent := Page.Surface;
  CopyBtn.Left := CommandEdit.Left + CommandEdit.Width + ScaleX(8);
  CopyBtn.Top := Top;
  CopyBtn.Width := ScaleX(104);
  CopyBtn.Height := CommandEdit.Height;
  CopyBtn.Caption := 'Copy';
  CopyBtn.OnClick := @CopyWingetClick;

  Top := Top + CommandEdit.Height + ScaleY(20);
  OutStatus := StatusLabel;
  OutEdit := CommandEdit;
  Result := CopyBtn;
end;

procedure InitializeWizard();
var
  Page: TWizardPage;
  Top: Integer;
  Net8Command, UsbIpCommand, HidHideCommand: string;
begin
  Net8Command := 'winget install --id Microsoft.DotNet.DesktopRuntime.8 -e --accept-package-agreements --accept-source-agreements';
  UsbIpCommand := 'winget install --id vadimgrn.usbip-win2 -e --accept-package-agreements --accept-source-agreements';
  HidHideCommand := 'winget install --id Nefarius.HidHide -e --accept-package-agreements --accept-source-agreements';

  Page := CreateCustomPage(wpWelcome, 'Dependencies', 'HidShaper needs these external tools. Click a tool name to open its homepage, download the installer directly, or copy a winget CLI setup command.');
  DependenciesPageID := Page.ID;
  Top := ScaleY(6);
  CopyNet8Button := AddDependency(Page, Top,
    '.NET 8 Desktop Runtime',
    'required to run HidShaper',
    'https://dotnet.microsoft.com/download/dotnet/8.0',
    'https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe',
    'windowsdesktop-runtime-8.0-win-x64.exe',
    Net8Command,
    StatusNet8Label,
    CommandNet8Edit);
  CopyUsbIpButton := AddDependency(Page, Top,
    'usbip-win2',
    'required for USB/IP (min 0.9.8.0)',
    'https://github.com/vadimgrn/usbip-win2',
    'https://github.com/vadimgrn/usbip-win2/releases/download/v.0.9.8.1/USBip-0.9.8.1-x64.exe',
    'USBip-0.9.8.1-x64.exe',
    UsbIpCommand,
    StatusUsbIpLabel,
    CommandUsbIpEdit);
  CopyHidHideButton := AddDependency(Page, Top,
    'HidHide',
    'optional (min 1.4.186)',
    'https://github.com/nefarius/HidHide',
    'https://github.com/nefarius/HidHide/releases/download/v1.5.230.0/HidHide_1.5.230_x64.exe',
    'HidHide_1.5.230_x64.exe',
    HidHideCommand,
    StatusHidHideLabel,
    CommandHidHideEdit);

  RecheckButton := TNewButton.Create(WizardForm);
  RecheckButton.Parent := Page.Surface;
  RecheckButton.Width := ScaleX(178);
  RecheckButton.Height := ScaleY(32);
  RecheckButton.Left := Page.SurfaceWidth - RecheckButton.Width;
  RecheckButton.Top := Top - ScaleY(20) + ScaleY(4);
  RecheckButton.Caption := 'Recheck statuses';
  RecheckButton.OnClick := @RecheckClick;

  RefreshDependencyStatuses;
end;
