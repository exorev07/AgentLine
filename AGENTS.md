# AGENTS.md

Guidance for coding agents (Claude Code, Codex, Gemini CLI, Antigravity, ...) and people
working on AgentLine. Codex and Antigravity read this file directly, CLAUDE.md only imports
it, and `.gemini/settings.json` points Gemini CLI at it. The other docs:

- README.md: the short front page (what it does, how to install it).
- docs/guide.md (Windows) and docs/linux.md: everything users need.
- hooks/README.md: the state file format and each agent's events.
- CONTRIBUTING.md: issues and pull requests (an issue first for anything bigger than a small fix).

## What this is

A Windows 11 taskbar widget that shows the live state of coding agent sessions: working /
needs you / idle, the current action, project, model and elapsed time. C# / WPF on .NET 10.
Claude Code, Codex and the Antigravity CLI are supported; other coding agents (Gemini CLI, ...)
are planned, each through the hook writing the same state files. Keep the app agent-neutral:
anything specific to one tool belongs in the hook, not the app. The app knows only each
agent's name, logos and (Linux) working colour (`Agents.cs`).

**Where things are:** `src/AgentLine` (the Windows app; `App.xaml.cs` starts everything: one
widget per taskbar, the tray icon, the session store, notifications, the update check),
`src/AgentLine.Linux`, `hooks/` (the hook, its tests and the agents' hook snippets),
`installer/` (Inno Setup script and hook-setup tests), `docs/`. Files the sections below don't
name: `Notifier.cs` (notifications), `TrayIcon.cs`, `AppMenu.cs` (the right-click menu),
`StartAtLogin.cs` (the Run key in the registry, not settings.json), `ErrorLog.cs`,
`SmoothScroll.cs` / `SmoothExpander.cs` (the settings window's motion).

## Architecture

- **Data:** the agents' hooks run `agentline-hook.exe` (Codex with `--agent codex`, Antigravity
  with `--agent antigravity --event <Event>`), which writes
  `%LOCALAPPDATA%\AgentLine\state\<session_id>.json` (Codex: `codex-<session_id>.json`,
  Antigravity: `antigravity-<conversationId>.json`); the app watches that folder
  (`SessionStore.cs`). That folder is the only thing the hook and the app share. `HookSetup.cs`
  adds the entries to `~/.claude/settings.json` and, when installed, Codex's
  `~/.codex/hooks.json` and Antigravity's `~/.gemini/config/hooks.json` (its own group,
  `agentline`). It recognises its own entries by their command, so **never change any agent's
  hook command, matcher or timeout**: Codex asks the user to trust each entry again whenever it
  changes, and existing installs keep the old command until they reinstall.
- **Hooks used, Claude Code:** SessionStart, UserPromptSubmit, PreToolUse, PermissionRequest,
  Notification, Stop, StopFailure, Interrupt, PostModelSwitch, SessionEnd. Interrupt (Esc or a
  denied permission prompt) needs Claude Code 2.1.335+; no hook fires on approving a prompt or
  on a crash, which is why a session goes "quiet" after a while without updates.
- **Hooks used, Codex:** SessionStart, UserPromptSubmit, PreToolUse, PermissionRequest,
  PostToolUse, PreModelRequest, PostModelRequest, Stop, Interrupt, SessionEnd. Codex runs hook
  commands with PowerShell, in a shared background daemon, not in the session's terminal, so the hook finds the terminal's
  `codex.exe` by elimination (`FindCodexProcess`; hooks/README.md). Test with real processes,
  not only fake state files: fakes have no process tree.
- **Hooks used, Antigravity (CLI `agy`):** SessionStart, PreInvocation, PreToolUse, PostToolUse,
  Stop (it loads only these and PostInvocation). Its hooks run through cmd.exe, so the command
  starts with `call`; it wants JSON on stdout from every hook, printed first thing. No
  permission, Esc or session-end event; subagents are folded into the session's file. Details
  in hooks/README.md. The app and IDE are untested.
- **Widget:** a borderless window made a child of the taskbar (`Shell_TrayWnd`), placed just
  left of the tray (`MainWindow.xaml.cs`, `Taskbar.cs`, `TaskbarRoom.cs`). Windows 11 has no
  deskband API, so this is the only way.
  - **Keep the UI thread light:** as a cross-process child it shares the taskbar's input queue,
    so slow work (UI Automation) goes off it.
  - Its place is re-checked every second, moved only when something changed, and brought to the
    front only past Explorer's own taskbar windows (`CoveredByTaskbarWindow`: other apps' taskbar
    children are left in front, or the widget flickers).
  - Other screens' taskbars (`Shell_SecondaryTrayWnd`) can get one too, just left of their clock,
    found with UI Automation (`TaskbarRoom`). Setting `widget_taskbar` = main, all or a screen's
    id (`Displays.cs`); App keeps one box per wanted taskbar (`SyncBoxes`, every 2 s) and never
    moves a box between taskbars: it makes a new one.
  - On a crowded taskbar the box narrows, then shows only the logo, then hides
    (`MainWindow.ChoosePlace`; `widget_size` = `logo_only` asks for the logo always, which isn't
    crowded). `MainWindow.Room` reports the last two: a one-time notification (`CheckRoomTip`,
    remembered by a `room-tip-shown` file) and a banner in the settings while it lasts.
    Where the app buttons end comes from `TaskbarRoom` (UI Automation, every 2 s, off the UI thread),
    paused while the box is hidden (`TaskbarRoom.Active`): it keeps its last result, checks again as
    soon as the box shows, and its `Changed` event re-places the box at once.
  - Windows refuses the attach while the taskbar is the foreground window or Start/Search is
    open; the app retries every 2 s and logs that once per run of refusals.
- **Sessions:**
  - **Order and display:** `SessionState.Ordered` (needs you > working > the rest); the widget
    shows the first. The hover panel (`FlyoutWindow`) lists every session as a row (`FlyoutRow`)
    under group headings (needs you, working, done = unseen per `DoneSeen`, idle), in start order
    within a group so rows don't trade places; a row opens to the full details (`SessionDetails`)
    on hover. While open, the window only grows, never shrinks (a see-through window flickers
    when resized).
    A finished turn's action says what it did (`SessionState.ActionWithSummary`), from the turn's
    files and tool count only. The widget and the rows are the same `SessionRow`; the widget turns
    on its extras in `MainWindow`'s constructor; line 2 is JetBrains Mono (`MonospaceLineTwo`).
  - **Click to focus:** `TerminalWindow.cs` brings up the session's window and, in Windows
    Terminal, selects the one tab named after the session's console title (UI Automation, off the
    UI thread). herdr (`Herdr.cs`) and Orca (`Orca.cs`, `TerminalWindow.OrcaWindow`) are asked
    through their own command lines, off the UI thread; each file's header explains how. Other
    programs' tools run through `ExternalTool.RunJson`. Act only on a single match.
  - **Notifications and the green tile** (`Notifier.cs`, `DoneSeen` in `done-seen.txt`) skip a
    session whose window is in front (`TerminalWindow.IsInFront`, off the UI thread); in Windows
    Terminal and herdr (`Herdr.IsShowing`) only while the session's tab is showing.
  - **The flyout** stays open after a click on an entry, closes on a click on the widget, and
    stays open while the mouse is over the widget, the flyout or the gap between them
    (`OverBoxOrFlyout`). Its animations run on `FrameClock`, like the settings window's.
- **Update check:** `UpdateCheck.cs`, the app's only network call. 3 min after start, then
  whenever the last successful check is a day old (hourly wake), GETs GitHub's
  `releases/latest` for `AppMenu.RepositoryUrl` and notifies once per newer version
  (`update-check.json` in AgentLine's folder remembers it). Failures are silent and retried an
  hour later. `Settings.CheckForUpdates` (on by default) and Check now are About's first card.
  `AGENTLINE_UPDATE_URL` points it at a stand-in for testing (e.g. a local web server serving a
  made-up release JSON). It reads the version from the release's tag, so tags keep the form
  `v1.2.3`.
- **See-through widget:** the `widget_background` setting (Follow Windows = Windows'
  Transparency effects, `EnableTransparency`). `Theme.cs` points `WidgetBrush`/`WidgetTileBrush`/
  `WidgetEdgeBrush` at the palette's solid or `SeeThrough...` keys and, while see-through, swaps
  the panel/menu/text greys for their `Neutral...` copies. A child window can't get Windows'
  acrylic, so see-through is a faint wash over the taskbar's own material. It stays solid
  while Theme is forced against the taskbar's mode (its text would vanish otherwise).
- **Settings window:** WPF-UI, merged into that window's own resources only, so its styles
  never reach the widget, flyout or menu. Cards are built in code (`AddToggle`/`AddChoice`/
  `AddCard`); a card's `Note` line holds button results or a fixed (i) hint.

## Linux (experimental)

The hook (`hooks/linux/`), the app (`src/AgentLine.Linux/`) and `install.sh` (issue #1). Each
folder's README has the details for developers; docs/linux.md is the Linux guide for users. Tried on XFCE
on X11 only.

- **App:** `agentline`, on Avalonia (`Gui/`) with Tmds.DBus.Protocol for notifications. Run with
  no arguments it is the app (hover panel, settings, notifications, optional tray icon); with
  arguments it is a command (`Program.cs`: hook setup, `status` for status bars, `panel-widget`).
  One instance, through a Unix socket in `$XDG_RUNTIME_DIR` (`Instance.cs`).
- **Widget:** a Generic Monitor plugin in the XFCE panel (`PanelWidget.cs`) that runs
  `agentline status --genmon` every second and shows the widget as one picture (`Genmon.cs`,
  `WidgetImage.cs`). It runs that often, so it must stay cheap: the running app keeps the answer
  ready in a file and the launcher `install.sh` writes prints that.
- **Shared files:** the Linux projects compile the Windows app's portable files
  (`HookSetup.cs`, `SessionState.cs`, `ProcessCheck.cs`, `Settings.cs`, ...) and
  `hooks/AgentLineHook.cs` from where they are, with `AGENTLINE_LINUX` defined. Linux-only code in
  them goes inside `#if AGENTLINE_LINUX`; with that removed, what Windows compiles stays the same.
  A change to a shared file can break Linux: the Linux workflow builds and tests it.
- **Hook commands:** as on Windows, never change the Linux ones (`HookSetup.LinuxQuoted`).
- **Is the agent still running:** Linux goes by `agent_start_ticks` and `agent_boot_id` when a
  state file has them, as `agent_started_at` there moves when the clock is stepped. The hook
  compares stored processes the same way (`IsStart`).

## Adding an agent

Support for more coding agents is the main plan. First check which hooks or events the tool
really offers (read its docs, and capture real payloads from a live session, with made-up
values only in the repo), then:

- **Hook:** an adapter in `hooks/AgentLineHook.cs` chosen by `--agent <name>`, mapping its
  events to the same state file (`<name>-<session_id>.json`, `agent` field), and finding the
  agent's own process for `agent_pid` (look at how its processes really nest; Codex needed
  elimination). Tests in `hooks/test-hook.ps1`; document the events in `hooks/README.md`.
- **Hook setup:** a target in `HookSetup.cs` (only when the agent is installed), a snippet
  file in `hooks/`, tests in `installer/test-hook-setup.ps1`; the installer's and settings
  window's texts that name the agents (`installer/AgentLine.iss`, `SettingsWindow.xaml.cs`).
- **App:** `Agents.cs` (name, logo keys), the logo in its own colours (a `DrawingImage`, or a
  96 px PNG when WPF can't draw it, as for Antigravity) and as a single-colour geometry (drawn
  grey while quiet) in `Assets/`, merged in `App.xaml`, and its model ids in `ModelName.cs`.
  Linux still tints a single-colour logo: a working colour key in `Agents.cs` and its themes.
- **Docs:** README's supported agents table and trademark note, docs/guide.md and docs/linux.md, the licence
  credit in the settings' About section, and the agent lists in `.github/ISSUE_TEMPLATE/`.

## Hard rules

- **Safe by design:** never read any agent's credentials/OAuth tokens, cookies or transcripts
  (Antigravity's payload names its transcript: don't open it), and make no network calls except
  the update check (`UpdateCheck.cs`: once a day, can be turned off, sends nothing about the user).
- Don't edit a user's real agent settings (`~/.claude/settings.json`, `~/.codex/hooks.json`,
  `~/.gemini/config/hooks.json`) without asking. Hook setup lives in
  `HookSetup.cs` (`--install-hooks` / `--remove-hooks`, and the settings window's Add hooks
  and Remove hooks buttons), which only touches AgentLine's own hooks.
- Commit nothing personal: no usernames, absolute home paths, emails, device names or tokens.
  Use `%LOCALAPPDATA%` / `~`.
- Commit no demo GIFs or videos: git keeps every version for good. Link to a GitHub attachment
  (`github.com/user-attachments/...`) instead, from a comment or issue that was
  really posted: until then only the uploader can open it. The README's Windows demo is in issue #5.
- Before any test that drives the mouse or keyboard, ask the user first and wait for a go-ahead.
  Screenshots and fake state files need no warning.

## Style

- Simple, readable code over clever patterns; explain non-obvious C#/WPF/Win32 choices in
  comments.
- In anything users read (UI text, installer, READMEs, logs) it's "the widget"; "box" is only
  an internal name in code.
- **Palette:** warm greys (neutral while the widget is see-through) with one lavender accent for
  AgentLine itself, each agent's logo in its own colours, crimson only for the settings' "widget
  hidden" alert. No gradients, glow, emoji or icon packs (Segoe Fluent Icons is fine); the
  agents' logos are the one exception, gradients included.
- **State tints** on the logo's tile (`AgentLogo.cs`), both kept subtle: plain while working, a
  faint amber flash for "needs you", a faint green tint for "done" until seen (`DoneSeen`), the
  logo grey while quiet.
- **Where colours live:** only `src/AgentLine/Themes/Dark.xaml` / `Light.xaml`, used by key, never
  as hex in code; logos' colours in their `Assets/` files; Linux in `src/AgentLine.Linux/Themes`.

## Build and test

Needs Windows 11 and the .NET 10 SDK; the installer also needs Inno Setup 6.7 or later. Run
these from the repository root:

```powershell
dotnet build src/AgentLine -c Release                                   # the app
powershell -ExecutionPolicy Bypass -File hooks\build.ps1                # the hook
powershell -ExecutionPolicy Bypass -File hooks\test-hook.ps1            # hook tests
powershell -ExecutionPolicy Bypass -File installer\test-hook-setup.ps1  # settings.json edit tests
powershell -ExecutionPolicy Bypass -File installer\build.ps1            # installer (Inno Setup 6.7+)
```

- The app has no automated tests (only the hook and hook setup do): check app changes by running
  it with `AGENTLINE_STATE_DIR` pointed at a folder of fake state files, and screenshots.
  Starting a second copy takes over from the running one (single instance).
- The hook (`hooks/AgentLineHook.cs`) is built with the C# compiler that ships in Windows
  (`csc.exe`, .NET Framework 4.x), so it needs no SDK. That compiler only supports C# 5: no
  `$"..."`, `?.`, `nameof`, etc. Keep that file plain ASCII.
- The hook runs before every tool call, so speed matters: ~100 ms as an exe vs ~450 ms as a
  PowerShell script (measured). Don't move it back to a script.
- The version is `<Version>` in `src/AgentLine/AgentLine.csproj`; the installer reads it. Keep the
  one in `src/AgentLine.Linux/AgentLine.Linux.csproj` the same.
- Unexpected errors go to `%LOCALAPPDATA%\AgentLine\error.log`.
- GitHub Actions (`.github/workflows/build.yml`) runs both test scripts and `installer\build.ps1`
  on every push to `main` and every pull request (not for doc-only changes), and by hand for
  release builds; the installer is kept on the run's page. `linux.yml` does the same for the Linux
  side (`hooks/linux/test-hook.sh`, `src/AgentLine.Linux/test.sh` and `test-install.sh`).
  `winget.yml` opens the winget-pkgs pull request when a release is published (Komac, pinned by
  version and SHA256; it needs the release asset named `AgentLine-Setup-<version>.exe`).
