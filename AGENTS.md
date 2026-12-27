# AGENTS.md

Guidance for coding agents (Claude Code, Codex, Gemini CLI, Antigravity, ...) and people
working on AgentLine. Codex and Antigravity read this file directly, CLAUDE.md only imports
it, and `.gemini/settings.json` points Gemini CLI at it. README.md is the short front page (what
it does, how to install it); the details users need go in docs/guide.md (Windows) and
docs/linux.md; hooks/README.md has the state file format; CONTRIBUTING.md has how to
report issues and send pull requests (open an issue first for anything bigger than a small
fix).

## What this is

A Windows 11 taskbar widget that shows the live state of coding agent sessions: working /
needs you / idle, the current action, project, model and elapsed time. C# / WPF on .NET 10.
Claude Code, Codex and the Antigravity CLI are supported; other coding agents (Gemini CLI, ...)
are planned, each through the hook writing the same state files. Keep the app agent-neutral:
anything specific to one tool belongs in the hook, not the app. The app knows only each
agent's name, logos and (Linux) working colour (`Agents.cs`).

## Architecture

- **Data:** the agents' hooks run `agentline-hook.exe` (Codex with `--agent codex`, Antigravity
  with `--agent antigravity --event <Event>`), which writes
  `%LOCALAPPDATA%\AgentLine\state\<session_id>.json` (Codex: `codex-<session_id>.json`,
  Antigravity: `antigravity-<conversationId>.json`); the app watches that folder
  (`SessionStore.cs`). That folder is the only thing the hook and the app share. `HookSetup.cs`
  adds the entries to `~/.claude/settings.json` and, when installed, Codex's
  `~/.codex/hooks.json` and Antigravity's `~/.gemini/config/hooks.json` (its own group,
  `agentline`). It recognises its own entries by their command, so
  never change any agent's hook command: Codex would ask to trust it again (see below),
  and existing installs keep the old command until they reinstall.
- **Hooks used, Claude Code:** SessionStart, UserPromptSubmit, PreToolUse, PermissionRequest,
  Notification, Stop, StopFailure, Interrupt, PostModelSwitch, SessionEnd. Interrupt (Esc or a
  denied permission prompt) needs Claude Code 2.1.335+; no hook fires on approving a prompt or
  on a crash, which is why a session goes "quiet" after a while without updates.
- **Hooks used, Codex:** SessionStart, UserPromptSubmit, PreToolUse, PermissionRequest,
  PostToolUse, PreModelRequest, PostModelRequest, Stop, Interrupt, SessionEnd. Codex runs hook
  commands with PowerShell, and asks the user to trust each hook entry again whenever it
  changes: never change the Codex entries' command, matcher or timeout. Codex runs hooks in a
  shared background daemon, not in the session's terminal, so the hook finds the terminal's
  `codex.exe` by elimination (`FindCodexProcess`; hooks/README.md). Test with real processes,
  not only fake state files: fakes have no process tree.
- **Hooks used, Antigravity (CLI `agy`):** SessionStart, PreInvocation, PreToolUse, PostToolUse,
  Stop (it loads only these and PostInvocation). Its hooks run through cmd.exe, so the command
  starts with `call` (a leading quote can be stripped). It wants JSON on stdout from every hook:
  the hook prints `{"decision":"allow"}` for PreToolUse and `{}` otherwise, first thing, as old
  builds blocked the tool otherwise. No permission, Esc or session-end event; subagents are
  conversations of their own, folded into the session's file (hooks/README.md). The app and
  IDE are untested.
- **Widget:** a borderless window made a child of the taskbar (`Shell_TrayWnd`), placed just
  left of the tray (`MainWindow.xaml.cs`, `Taskbar.cs`, `TaskbarRoom.cs`). Windows 11 has no
  deskband API, so this is the only way. Its place is re-checked every second, but it's moved
  only when something changed, and brought to the front only past Explorer's own taskbar
  windows (`CoveredByTaskbarWindow`): other apps' taskbar children (FluentFlyout's see-through
  window over the whole taskbar raises itself every ~1.5 s) are left in front, or the two swap
  places over and over and the widget flickers (seen on screen, never in a screen capture).
  Other screens' taskbars (`Shell_SecondaryTrayWnd`, only with "Show my taskbar on all
  displays") can get one too, just left of their clock,
  which only UI Automation can locate (`TaskbarRoom`). Setting `widget_taskbar` = main, all,
  or a screen's id (`Displays.cs`); App keeps one box per wanted taskbar (`SyncBoxes`, every
  2 s) and never moves a box between taskbars: it makes a new one. As a cross-process
  child it shares the taskbar's input queue: keep the UI thread light, and do slow work (UI
  Automation) off it.
  On a crowded taskbar the box narrows, then shows only the logo, then hides
  (`MainWindow.ChoosePlace`; the `widget_size` setting `logo_only` asks for the logo always,
  which doesn't count as crowded); `MainWindow.Room` reports the last two, App sends a one-time
  notification about it (`CheckRoomTip`, remembered by a `room-tip-shown` file in AgentLine's
  folder) and the settings window shows a banner while it lasts.
  Windows refuses the attach (SetParent, error 87) while the taskbar is the foreground window
  or Start/Search is open (it sits in another window band then); the app retries every 2 s
  and logs that once per run of refusals.
- **Sessions:** `SessionState.Ordered` picks the order (needs you > working > the rest); the
  widget shows the first, the hover panel (`FlyoutWindow`) shows it in full at the top
  (`SessionDetails`: action on up to two lines, folder, turn stats) and the rest as rows below,
  which open to the same details when the mouse rests on one (`FlyoutRow`). A finished turn's
  action says what it did (`SessionState.ActionWithSummary`: "Done · Edited invoice.py +2",
  else its tool calls), from the turn's files and tool count only. The widget and the rows are
  the same `SessionRow`; the widget turns on its own extras in `MainWindow`'s constructor
  (logo moved into the tile, brief times, model dropped when cramped), and both set line 2 in
  JetBrains Mono (`MonospaceLineTwo`). Clicking focuses the
  session's window (`TerminalWindow.cs`) and, in Windows Terminal, selects its tab: the tab
  whose name is the session's console title, via UI Automation off the UI thread, only when
  exactly one tab matches. In herdr the agent is a child of a windowless herdr process, so
  `Herdr.cs` brings up herdr's own window and, off the UI thread, runs herdr's tools to find
  the pane holding the agent's process and show it: herdr in a terminal (`herdr.exe` server;
  `pane list` + `pane process-info`, then `agent focus`, else `tab focus`) and herdr-app
  (`herdr-core.exe`; `ls` + `get`, then `herdr-app do agent.focus --terminal`, else
  `pane.focus`). Of several herdr-in-a-terminal windows, the ones whose command line names the
  server's session come first (`Herdr.WindowProcesses`; the server's own command line names none, so
  its session is learned from the client that started it or from herdr's answers, and until then a
  click waits for herdr before bringing up a window). Notifications skip a session whose window is in front (`TerminalWindow.IsInFront`,
  off the UI thread), and so does a finished turn's green tile (`DoneSeen`, saved in `done-seen.txt` in
  AgentLine's folder); in Windows Terminal only while it shows the session's tab (by title, as a
  click selects it), for herdr only while herdr shows the session's tab (`Herdr.IsShowing`), as
  one herdr window holds all its sessions. In Orca the agent's parents end at Orca's terminal host,
  which outlives Orca's window, so `TerminalWindow.OrcaWindow` brings up any Orca window and, off the UI
  thread, `Orca.cs` switches Orca to the terminal whose title is the session's console title (Orca's
  CLI gives no process ids), only when exactly one matches. Other programs' tools run through
  `ExternalTool.RunJson`, which gives them their own empty input: after borrowing a console, AgentLine's
  inherited input is a dead handle that Orca's CLI refuses to start with.
  Clicking a flyout entry leaves the flyout open (it's topmost, so
  the window comes up behind it); clicking the widget closes it. The flyout stays open while
  the mouse is over the widget, the flyout or the gap straight between them
  (`OverBoxOrFlyout`); it slides in and fades out frame by frame on `FrameClock`, like the
  settings window's scrolling and cards.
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
folder's README has the details for developers, docs/linux.md the guide for users. Tried on XFCE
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
  (Antigravity's payload names its transcript: don't open it), and make no network calls except the update check (`UpdateCheck.cs`:
  GitHub's latest-release API, once a day, can be turned off; it sends nothing about the user).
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
- Minimal look: greys with one lavender accent for AgentLine itself (icons, menu title,
  settings), each agent's logo in its own colours (Claude Code's mascot, the Codex mark,
  Antigravity's logo), and the state on the logo's square tile (`AgentLogo.cs`): plain while
  working, a faint amber flash for "needs you", a faint green tint for "done" until the user
  has looked at it (`DoneSeen`: window in front or clicked, as herdr does), the logo grey while
  quiet. Keep both tints subtle. Crimson for the settings' "widget hidden" alert. The
  greys are warm, and neutral while the widget is see-through. No gradients, glow, emoji or
  icon packs (Segoe Fluent Icons, Windows' own icon font, is fine); the agents' own logos are
  the one exception and keep their colours, gradients included. Colours live only in
  `src/AgentLine/Themes/Dark.xaml` / `Light.xaml`, used by key, never as hex in code; the
  logos' own colours live in their `Assets/` files. Linux (`src/AgentLine.Linux/Themes`) still
  tints single-colour logos with a working colour per agent (Claude Code coral, Codex
  periwinkle, Antigravity green; `Agents.WorkingBrushKey`).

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

- To try the app without real sessions, set `AGENTLINE_STATE_DIR` to a folder of fake state
  files. Starting a second copy takes over from the running one (single instance).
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
