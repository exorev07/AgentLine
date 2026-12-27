; Inno Setup script for AgentLine's installer (https://jrsoftware.org/inno-setup).
; Build it with installer\build.ps1, which publishes the app and the hook first and passes
; their folders and the version in. It installs for the current user only (no admin prompt):
;
;   the app (self-contained, so no .NET install needed) -> %LOCALAPPDATA%\Programs\AgentLine
;   the hook program -> %LOCALAPPDATA%\AgentLine\agentline-hook.exe (where the hooks point)
;   the Claude Code hooks -> ~/.claude/settings.json, the Codex hooks -> ~/.codex/hooks.json
;   when Codex is installed, and the Antigravity hooks -> ~/.gemini/config/hooks.json when
;   Antigravity is installed, via AgentLine.exe --install-hooks (src\AgentLine\HookSetup.cs)
;   a login entry (HKCU Run, "--startup"; an option turns it on or off) and a Start menu shortcut
;
; Uninstalling (Settings > Apps) removes all of that, the hooks included, plus the whole
; %LOCALAPPDATA%\AgentLine folder (settings, logs and session state), as install.ps1 -Uninstall does.
; The settings window's Uninstall button starts {app}\unins000.exe (and is hidden without it),
; so keep the uninstaller there under Inno's default name.

#ifndef AppVersion
  #error Build with installer\build.ps1 (it defines AppVersion, AppDir, HookExe, OutDir and the wizard images).
#endif

[Setup]
; Identifies AgentLine to Windows across versions, so a newer installer updates it in place.
; Never change it. (install.ps1 checks for it too.)
AppId={{76E77382-D094-4AF7-81BB-D016A6E2C392}
AppName=AgentLine
AppVersion={#AppVersion}
AppVerName=AgentLine {#AppVersion}
AppPublisher=AgentLine
AppComments=Shows what Claude Code, Codex and Antigravity are doing on the Windows taskbar
VersionInfoVersion={#AppVersion}
VersionInfoDescription=AgentLine installer

; Per-user install: no admin rights, and the app goes where per-user apps live.
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\AgentLine
DisableDirPage=yes
DisableProgramGroupPage=yes
; A welcome page first, so a new user learns what AgentLine is before any choice.
DisableWelcomePage=no

; 64-bit Windows 11 only (the taskbar code relies on it; Windows 11 is 22000 and up).
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22000

; Windows 11 look, light or dark following Windows.
WizardStyle=modern dynamic windows11
; The app icon with a lavender cube (a package) in the corner (make-icons.ps1), for the setup
; file and its taskbar button, so they don't look like the app itself. Inno gives the
; uninstaller the same icon; Settings > Apps shows the app icon (UninstallDisplayIcon).
SetupIconFile=..\src\AgentLine\Assets\Icons\Setup.ico
; AgentLine's logo instead of Inno's stock picture, at every scale's exact size (build.ps1 draws
; it; [Code] moves it to the inner pages' bottom-right corner).
WizardSmallImageFile={#WizardImages}
WizardSmallImageFileDynamicDark={#WizardImages}
; The Welcome and Finished pages' side panel: the logo on the widget's background colour
; (build.ps1 draws it).
WizardImageFile={#PanelLight}
WizardImageFileDynamicDark={#PanelDark}
UninstallDisplayIcon={app}\AgentLine.exe
UninstallDisplayName=AgentLine

; AgentLine is closed by the [Code] below (it keeps no unsaved data), so Setup doesn't need
; the Restart Manager's "close these apps" page.
CloseApplications=no

Compression=lzma2/ultra64
SolidCompression=yes
OutputDir={#OutDir}
OutputBaseFilename=AgentLine-Setup-{#AppVersion}

; Inno remembers ticked options per install; AgentLine reads the current start-at-login state
; instead ([Code]), since it can also be changed in the app or Task Manager.
UsePreviousTasks=no

[Messages]
; Sessions already open keep the hooks they started with and call the deleted hook program
; until they restart (install.ps1 and install.sh say the same).
UninstalledAll=%1 was removed from your computer.%n%nRestart any Claude Code, Codex or Antigravity sessions that are still open: until then they keep calling AgentLine's hook, which is gone.
WelcomeLabel2=This will install [name/ver] on this computer (for your Windows account only, so no admin rights are needed).%n%nAgentLine is a small widget that sits on your taskbar and shows what Claude Code, Codex and Antigravity are doing: working, waiting for you, or done. Keep an eye on your sessions from any app, and click the widget to jump back to the session's window.
; There is one option, so the page asks about it directly. What happens without it is
; explained under the box ([Code], InitializeWizard).
WizardSelectTasks=Start at login
SelectTasksDesc=When should AgentLine start?
SelectTasksLabel2=AgentLine can only show your coding agent sessions while it is running. Starting it when you sign in means it's always ready: it waits in the tray, and the widget appears on the taskbar only while a session is open.

[Tasks]
Name: "startatlogin"; Description: "Start AgentLine when I sign in to Windows (recommended)"

[Files]
Source: "{#AppDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
; The hooks in settings.json point here, outside the app folder, as install.ps1 has always put it.
Source: "{#HookExe}"; DestDir: "{localappdata}\AgentLine"; Flags: ignoreversion

[InstallDelete]
; A copy installed from source with install.ps1 lived here; the installer's copy replaces it.
Type: filesandordirs; Name: "{localappdata}\AgentLine\app"
; .NET's debugging helper has the runtime's version in its name, so an update would leave the old
; one behind. This runs before the files are copied, so the new one is put in after it.
Type: files; Name: "{app}\mscordaccore_*.dll"

[Registry]
; The login entry is always written, so it points at this copy; whether it runs is Task
; Manager's on/off flag (StartupApproved), which the "startatlogin" option sets via the app
; ([Code]), as the app's own menu does. --startup makes the app wait a little at login.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "AgentLine"; ValueData: """{app}\AgentLine.exe"" --startup"; Flags: uninsdeletevalue
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"; ValueType: none; ValueName: "AgentLine"; Flags: uninsdeletevalue dontcreatekey

[Icons]
Name: "{autoprograms}\AgentLine"; Filename: "{app}\AgentLine.exe"; Comment: "Shows what Claude Code, Codex and Antigravity are doing on the taskbar"

[Run]
Filename: "{app}\AgentLine.exe"; Description: "Start AgentLine now"; Flags: postinstall nowait

[UninstallDelete]
; Settings, error logs, session state and the hook program.
Type: filesandordirs; Name: "{localappdata}\AgentLine"

[Code]
const
  AntigravityHooks = '~\.gemini\config\hooks.json';
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  ApprovedKey = 'Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run';

var
  LoginNote, LoginNoteIcon: TNewStaticText;   // under the option, on the Start at login page
  CodexNote, CodexNoteIcon, HappyLabel: TNewStaticText;   // on the Finished page
  LogoHolder: TPanel;   // holds the logo in the inner pages' bottom-right corner
  // Set when AgentLine was installed before (it has a login entry): whether it starts at
  // login now. The option starts from that rather than ticked, so an update keeps the choice.
  HadLoginEntry, WasStartingAtLogin: Boolean;
  TasksPageSeen: Boolean;

// Codex is installed when its folder exists (CODEX_HOME, else ~\.codex): then the app adds
// its hooks there too (HookSetup.cs uses the same rule).
function HasCodex: Boolean;
var
  Home: String;
begin
  Home := GetEnv('CODEX_HOME');
  if Home = '' then
    Home := ExpandConstant('{%USERPROFILE}\.codex');
  Result := DirExists(Home);
end;

// Antigravity is installed when one of its own folders in ~\.gemini exists (not ~\.gemini
// alone, which Gemini CLI uses too): then the app adds its hooks too (same rule as HookSetup.cs).
function HasAntigravity: Boolean;
var
  Home: String;
begin
  Home := ExpandConstant('{%USERPROFILE}\.gemini\');
  Result := DirExists(Home + 'antigravity') or DirExists(Home + 'antigravity-cli')
    or DirExists(Home + 'antigravity-ide');
end;

// The hook files the installer changes, for messages: settings.json, and each other agent's.
// A path in the user's folder written from ~, as the Ready page writes the others.
function Tilde(Path: String): String;
var
  Home: String;
begin
  Home := AddBackslash(ExpandConstant('{%USERPROFILE}'));
  if Pos(Lowercase(Home), Lowercase(Path)) = 1 then
    Result := '~\' + Copy(Path, Length(Home) + 1, Length(Path))
  else
    Result := Path;
end;

// The files the app edits, as the Ready page and messages name them: CLAUDE_CONFIG_DIR and
// CODEX_HOME move them, as in HookSetup.cs.
function ClaudeSettings: String;
begin
  if GetEnv('CLAUDE_CONFIG_DIR') <> '' then
    Result := Tilde(AddBackslash(GetEnv('CLAUDE_CONFIG_DIR')) + 'settings.json')
  else
    Result := '~\.claude\settings.json';
end;

function CodexHooks: String;
begin
  if GetEnv('CODEX_HOME') <> '' then
    Result := Tilde(AddBackslash(GetEnv('CODEX_HOME')) + 'hooks.json')
  else
    Result := '~\.codex\hooks.json';
end;

function HookFiles: String;
begin
  Result := ClaudeSettings;
  if HasCodex and HasAntigravity then
    Result := Result + ', ' + CodexHooks + ' and ' + AntigravityHooks
  else if HasCodex then
    Result := Result + ' and ' + CodexHooks
  else if HasAntigravity then
    Result := Result + ' and ' + AntigravityHooks;
end;

// The installed agents by name, for messages: "Claude Code, Codex and Antigravity".
function AgentNames(LastJoin: String): String;
begin
  Result := 'Claude Code';
  if HasCodex and HasAntigravity then
    Result := Result + ', Codex ' + LastJoin + ' Antigravity'
  else if HasCodex then
    Result := Result + ' ' + LastJoin + ' Codex'
  else if HasAntigravity then
    Result := Result + ' ' + LastJoin + ' Antigravity';
end;

function InitializeSetup: Boolean;
var
  Flags: AnsiString;
begin
  HadLoginEntry := RegValueExists(HKCU, RunKey, 'AgentLine');
  // Same rule as StartAtLogin.IsOn: a missing flag or an even first byte means enabled.
  WasStartingAtLogin := HadLoginEntry and
    not (RegQueryBinaryValue(HKCU, ApprovedKey, 'AgentLine', Flags) and (Length(Flags) > 0)
         and (Ord(Flags[1]) mod 2 = 1));
  Result := True;
end;

// The wizard follows Windows' app mode (WizardStyle dynamic); so does the accent colour here.
function IsDarkMode: Boolean;
var
  Light: Cardinal;
begin
  Result := RegQueryDWordValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Themes\Personalize',
    'AppsUseLightTheme', Light) and (Light = 0);
end;

// An (i) in the accent colour (Segoe Fluent Icons' Info glyph), as in the app's settings window.
function MakeInfoIcon(Parent: TWinControl): TNewStaticText;
begin
  Result := TNewStaticText.Create(WizardForm);
  Result.Parent := Parent;
  Result.Font.Name := 'Segoe Fluent Icons';
  Result.Font.Size := 11;
  if IsDarkMode then
    Result.Font.Color := $F2A4B3   // #b3a4f2, AgentLine's lavender (Pascal colours are BGR)
  else
    Result.Font.Color := $C95066;  // #6650c9
  Result.Caption := #$E946;
  Result.StyleElements := [];   // or the wizard's style paints it in the text colour
end;

// A wrapping text the width of the Finished page's own text, indented by Indent.
function MakeFinishedText(Indent: Integer; Caption: String): TNewStaticText;
begin
  Result := TNewStaticText.Create(WizardForm);
  Result.Parent := WizardForm.FinishedPage;
  Result.Font.Assign(WizardForm.FinishedLabel.Font);
  Result.Left := WizardForm.FinishedLabel.Left + Indent;
  Result.Width := WizardForm.FinishedLabel.Width - Indent;
  Result.AutoSize := False;
  Result.WordWrap := True;
  Result.Caption := Caption;
end;

procedure InitializeWizard;
var
  Logo: TBitmapImage;
  Gap: Integer;
begin
  // The option list is made tall enough for many options; with one, make it fit that and
  // put a note under it on what turning it off means, marked with an (i) in the accent
  // colour (Segoe Fluent Icons' Info glyph, as in the app's settings window).
  WizardForm.TasksList.Height := ScaleY(28);
  LoginNoteIcon := MakeInfoIcon(WizardForm.SelectTasksPage);
  LoginNoteIcon.Left := WizardForm.TasksList.Left + ScaleX(2);
  LoginNoteIcon.Top := WizardForm.TasksList.Top + WizardForm.TasksList.Height + ScaleY(14);

  LoginNote := TNewStaticText.Create(WizardForm);
  LoginNote.Parent := WizardForm.SelectTasksPage;
  LoginNote.Left := WizardForm.TasksList.Left + ScaleX(26);
  LoginNote.Top := WizardForm.TasksList.Top + WizardForm.TasksList.Height + ScaleY(12);
  LoginNote.Width := WizardForm.SelectTasksLabel.Width - ScaleX(26);
  LoginNote.AutoSize := False;
  LoginNote.WordWrap := True;
  LoginNote.Caption := 'If you turn this off, start AgentLine from the Start menu whenever you ' +
    'want it, before or after opening your coding agents. You can change this later in AgentLine''s ' +
    'settings (Start at login) or in Task Manager > Startup apps.';
  WizardForm.AdjustLabelHeight(LoginNote);

  // The logo goes in the bottom-right corner of the inner pages rather than squeezed into
  // the header's top corner: its right edge lines up with the Cancel
  // button's, with the same gap below it as Cancel has to the window's edge. A picture can't
  // be drawn above the page area (which stops short of that corner), so it sits on a small
  // borderless panel of its own, which can.
  Logo := WizardForm.WizardSmallBitmapImage;
  LogoHolder := TPanel.Create(WizardForm);
  LogoHolder.Parent := WizardForm.InnerPage;
  LogoHolder.BevelOuter := bvNone;
  LogoHolder.Width := Logo.Width;
  LogoHolder.Height := Logo.Height;
  Gap := WizardForm.ClientWidth - (WizardForm.CancelButton.Left + WizardForm.CancelButton.Width);
  LogoHolder.Left := WizardForm.CancelButton.Left + WizardForm.CancelButton.Width - Logo.Width - WizardForm.InnerPage.Left;
  LogoHolder.Top := WizardForm.InnerPage.ClientHeight - Logo.Height - Gap;
  Logo.Parent := LogoHolder;
  Logo.Left := 0;
  Logo.Top := 0;
  LogoHolder.BringToFront;
  LogoHolder.Visible := False;
end;

// Shows the logo on the inner pages, except the Ready page, whose summary box fills it.
procedure PlaceLogo(CurPageID: Integer);
begin
  LogoHolder.Visible := (CurPageID = wpSelectTasks) or (CurPageID = wpPreparing) or
    (CurPageID = wpInstalling);
end;

// Cancel before Install changes nothing, so it closes at once instead of asking "Exit Setup?".
// Once installing has started, Inno's own confirmation stays.
procedure CancelButtonClick(CurPageID: Integer; var Cancel, Confirm: Boolean);
begin
  if CurPageID <= wpReady then
    Confirm := False;
end;

function StartsAtLogin: Boolean;
begin
  // A silent update keeps the current state; otherwise the option decides.
  if WizardSilent and HadLoginEntry then
    Result := WasStartingAtLogin
  else
    Result := WizardIsTaskSelected('startatlogin');
end;

// Closes every running AgentLine: it holds its files open, and only one copy may run.
procedure CloseAgentLine;
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM AgentLine.exe', '', SW_HIDE,
    ewWaitUntilTerminated, ResultCode);
  // Windows can keep a killed app's files locked for a moment (seen with install.ps1).
  Sleep(500);
end;

// Runs AgentLine.exe with the given arguments, hidden; true if it exits with 0.
function RunApp(Args: String): Boolean;
var
  ResultCode: Integer;
begin
  Result := Exec(ExpandConstant('{app}\AgentLine.exe'), Args, '', SW_HIDE,
    ewWaitUntilTerminated, ResultCode) and (ResultCode = 0);
end;

// --install-hooks / --remove-hooks (src\AgentLine\HookSetup.cs).
function RunHookSetup(Mode: String): Boolean;
begin
  Result := RunApp('--' + Mode + '-hooks');
end;

procedure CurPageChanged(CurPageID: Integer);
var
  Text: String;
  LineGap, Bottom: Integer;
begin
  PlaceLogo(CurPageID);

  // Updating: start the option from the current state (once, so Back doesn't reset it).
  if (CurPageID = wpSelectTasks) and not TasksPageSeen then
  begin
    TasksPageSeen := True;
    if HadLoginEntry and not WasStartingAtLogin then
      WizardSelectTasks('!startatlogin');
  end;

  if CurPageID = wpFinished then
  begin
    if StartsAtLogin then
      Text := 'AgentLine is installed and will start when you sign in to Windows.'
    else
      Text := 'AgentLine is installed. It won''t start when you sign in; you can turn ' +
        'that on in its settings.';
    WizardForm.FinishedLabel.Caption := Text + #13#10 +
      'Restart any open ' + AgentNames('or') + ' sessions so AgentLine can see them.';
    // The label has a fixed height made for Inno's own shorter text: fit it to this one.
    WizardForm.AdjustLabelHeight(WizardForm.FinishedLabel);
    // Below it, a blank line apart: the Codex note with an (i) (Codex runs a new hook only
    // once the user has trusted it), then "Happy coding!", then the "Start AgentLine now" box.
    // LineGap is one blank line of this text.
    LineGap := ScaleY(15);
    Bottom := WizardForm.FinishedLabel.Top + WizardForm.FinishedLabel.Height;
    if HasCodex then
    begin
      if CodexNote = nil then
      begin
        CodexNoteIcon := MakeInfoIcon(WizardForm.FinishedPage);
        CodexNote := MakeFinishedText(ScaleX(24),
          'When Codex asks about AgentLine''s hooks, choose Trust all.');
      end;
      CodexNote.Top := Bottom + LineGap;
      WizardForm.AdjustLabelHeight(CodexNote);
      CodexNoteIcon.Left := WizardForm.FinishedLabel.Left;
      CodexNoteIcon.Top := CodexNote.Top + ScaleY(2);
      Bottom := CodexNote.Top + CodexNote.Height;
    end;
    if HappyLabel = nil then
      HappyLabel := MakeFinishedText(0, 'Happy coding!');
    HappyLabel.Top := Bottom + LineGap;
    WizardForm.AdjustLabelHeight(HappyLabel);
    WizardForm.RunList.Top := HappyLabel.Top + HappyLabel.Height + ScaleY(16);
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  CloseAgentLine;
  Result := '';
end;

// Says on the "Ready to install" page what will be changed outside the app folder.
function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo,
  MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: String): String;
var
  Login, Codex: String;
begin
  // One section for all agents, so the memo still fits without scrolling.
  if HasCodex or HasAntigravity then
    Codex :=
      'Connect to ' + AgentNames('and') + ', so AgentLine can see what they''re doing:' + NewLine +
      Space + 'Adds AgentLine''s hooks to ' + ClaudeSettings + NewLine
  else
    Codex :=
      'Connect to Claude Code, so AgentLine can see what Claude Code is doing:' + NewLine +
      Space + 'Adds AgentLine''s hooks to ' + ClaudeSettings + NewLine;
  // The trust note on a line of its own after a path of the user's choosing, which may be long.
  if HasCodex and (CodexHooks = '~\.codex\hooks.json') then
    Codex := Codex + Space + 'and to ' + CodexHooks + ' (Codex asks you once to trust them)' + NewLine
  else if HasCodex then
    Codex := Codex + Space + 'and to ' + CodexHooks + NewLine +
      Space + '(Codex asks you once to trust them)' + NewLine;
  if HasAntigravity then
    Codex := Codex + Space + 'and to ' + AntigravityHooks + NewLine;
  if WizardIsTaskSelected('startatlogin') then
    Login := 'Starts when you sign in to Windows (can be turned off in its settings)'
  else
    Login := 'Doesn''t start when you sign in (can be turned on in its settings)';
  Result :=
    'Install to:' + NewLine +
    Space + '%LOCALAPPDATA%\Programs\AgentLine' + NewLine + NewLine +
    Codex +
    Space + '(backed up first; your other settings and hooks are kept)' + NewLine +
    Space + 'Hook program: %LOCALAPPDATA%\AgentLine\agentline-hook.exe' + NewLine + NewLine +
    'Also:' + NewLine +
    Space + Login + NewLine +
    Space + 'Adds AgentLine to the Start menu' + NewLine + NewLine +
    'AgentLine never reads your agents'' logins or chats, and goes online only to check for updates.';
end;

// The hook program an agent runs at every tool call. It may be running while Setup copies
// the new one, and Windows won't overwrite a running program, which would stop Setup with a
// Retry/Abort box (one a silent update, as winget runs, can't answer). Windows does let a
// running program be renamed, so the old one is moved aside first and deleted afterwards, or
// at the next update or the uninstall if it's still running then.
function HookProgram: String;
begin
  Result := ExpandConstant('{localappdata}\AgentLine\agentline-hook.exe');
end;

procedure MoveOldHookAside;
begin
  if not FileExists(HookProgram) then
    Exit;
  DeleteFile(HookProgram + '.old');   // left by an earlier update, if any
  if not RenameFile(HookProgram, HookProgram + '.old') then
    Log('Could not move the old hook program aside; copying over it.');
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssInstall then
    MoveOldHookAside;
  if CurStep <> ssPostInstall then
    Exit;
  DeleteFile(HookProgram + '.old');   // fails harmlessly while an agent still runs it
  // Sets Task Manager's flag for the login entry, the same switch the app's menu uses.
  if StartsAtLogin then
    RunApp('--start-at-login on')
  else
    RunApp('--start-at-login off');
  if not RunHookSetup('install') then
    SuppressibleMsgBox('AgentLine is installed, but its hooks could not be added to ' +
      HookFiles + ', so the widget may not show your sessions. The reason is in ' +
      ExpandConstant('{localappdata}\AgentLine\error.log') +
      '. Fix the file (it may not be valid JSON) and run this installer again.',
      mbError, MB_OK, IDOK);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    CloseAgentLine;
    // Before the files go: the app removes its own hooks, leaving the user's.
    if not RunHookSetup('remove') then
      SuppressibleMsgBox('AgentLine''s hooks could not be removed from ' + HookFiles +
        '. Delete the hook entries that name agentline-hook there, or ' + AgentNames('and') + ' ' +
        'will report a missing hook program.', mbError, MB_OK, IDOK);
  end;
end;
