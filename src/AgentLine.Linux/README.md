# AgentLine on Linux: developer notes

**Want to install or use it? Read the [Linux guide](../../docs/linux.md).** This page is for people
working on the code.

The Linux side of AgentLine: the same hooks and state files as on Windows, and an app that shows
them. It is built from the Windows app's portable files (linked from `../AgentLine`, compiled with
`AGENTLINE_LINUX`) plus a window side made with [Avalonia](https://avaloniaui.net) (MIT). It reads
the state files the hook writes, in `~/.local/share/AgentLine/state/` (`$XDG_DATA_HOME/AgentLine/state/`;
`AGENTLINE_STATE_DIR` overrides it), and only reads them, apart from clearing away the files of
sessions whose agent has gone. The hook has [its own notes](../../hooks/linux/README.md).

## How it runs

- **Install.** `install.sh` publishes the app for the machine's architecture only (24 MB) into
  `~/.local/share/AgentLine/app/`. The hook is a native program and needs nothing. The app runs on
  the .NET 10 runtime that comes with the SDK that built it; the launcher in `~/.local/bin` points
  at it (`DOTNET_ROOT`). A new install takes over from a running AgentLine.
- **The panel widget** is a Generic Monitor plugin (`PanelWidget.cs`). Its settings are written both
  to its `genmon-N.rc` file (Generic Monitor up to 4.1) and to xfconf (4.2 and later).
  The plugin runs `agentline status --genmon` every second, which draws the widget as one picture
  (the plugin would give text and a picture a button each) in `~/.cache/AgentLine`, drawn again
  only when something in it changes. While AgentLine runs it keeps the answer ready in
  `$XDG_RUNTIME_DIR/agentline/genmon.txt`, and the launcher just prints that, so it costs almost
  nothing. While AgentLine isn't running the widget shows nothing, and no .NET is started.
- **The tray icon** is off by default: XFCE's tray has no overflow to tuck it into, as the Windows
  taskbar has, and the widget does its job.
- **Bringing up a window** (`Focus.cs`) is X11 only. A terminal with several windows in one process
  (xfce4-terminal) gets the window whose title names the project, else the one nearest the front.
- **Start at login** is `~/.config/autostart/agentline.desktop`; off marks it `Hidden=true`.
- **Settings** are stored under the same names as on Windows, in `~/.local/share/AgentLine/settings.json`.

## Where things are

- `Program.cs`: the commands below, and starting the app. `Instance.cs`: one AgentLine per user.
- `Sessions.cs`: watching the state folder. `PanelWidget.cs`, `Genmon.cs`, `WidgetImage.cs`: the panel
  widget. `Focus.cs`, `Display.cs`: bringing up a window. `Autostart.cs`: start at login.
  `DesktopNotifications.cs`: notifications over D-Bus.
- `Gui/`: the Avalonia side: session list, settings, and when to notify (`Notifier.cs`). `Themes/`, `Palette.cs`,
  `Logos.cs`: colours and logos.
- Shared with Windows, compiled from `../AgentLine` and `../../hooks`: `HookSetup.cs`, `SessionState.cs`,
  `Settings.cs`, `ProcessCheck.cs` and others (the project file lists them); Linux-only code in them is
  inside `#if AGENTLINE_LINUX`.

## Commands

| Command | What it does |
|---|---|
| `agentline` | Runs AgentLine (one per user: a second start takes over). |
| `agentline --install-hooks` / `--remove-hooks` | Adds or removes the hook entries in `~/.claude/settings.json`, when Codex is installed (`CODEX_HOME` or `~/.codex` exists) `~/.codex/hooks.json`, and when Antigravity is installed (`antigravity`, `antigravity-cli` or `antigravity-ide` in `~/.gemini`) `~/.gemini/config/hooks.json`, in AgentLine's own `agentline` group. As on Windows: backed up first (`<file>.agentline-backup-<time>`), other settings and hooks kept, a file that isn't valid JSON left alone, a second run changes nothing. A settings file that is a symlink stays one: the file it points to is edited and backed up next to it. |
| `agentline status` | The first session as one line. |
| `agentline status --json` | Every session in the widget's order with what the widget shows, as an object a Waybar custom module reads as it is (`text`, `tooltip`, `class`, `alt`), plus `sessions`. `class` is `working`, `needs_you`, `idle`, `quiet` or `none`. |
| `agentline status --genmon` | The panel widget, for the Generic Monitor plugin: the widget as one picture, its click and its tooltip. Through the launcher the plugin only gets the running app's answer (nothing when it isn't running); in a terminal the command always works it out. |
| `agentline flyout` / `settings` / `--exit` | Opens or closes the session list, shows the settings (starting AgentLine if it isn't running), quits the running AgentLine. |
| `agentline --app-menu-entry on` / `off` | The applications menu's entry. |
| `agentline panel-widget add` / `remove` | Puts the widget in the XFCE panel, or takes it out. |
| `agentline --start-at-login on` / `off` | The login entry. |
| `agentline focus <pid> [--dry-run]` | Brings up the window of that process, or the nearest one above it with a window. For tests. |

## The hook commands

On Linux every agent gets the hook's path in single quotes, with each `'` in it written as `'\''`:

- Claude Code: `'/home/you/.local/share/AgentLine/agentline-hook'`
- Codex: `'/home/you/.local/share/AgentLine/agentline-hook' --agent codex`
- Antigravity: `'/home/you/.local/share/AgentLine/agentline-hook' --agent antigravity --event <Event>`
  (run through `sh`; not yet tried on Linux)

Claude Code runs a hook command through `/bin/sh -c`; Codex splits it into arguments itself, the
way a shell would, and runs it without a shell. Inside single quotes nothing is special to
either, so a path with spaces, `$`, `` ` `` or `'` stays one exact argument. Checked live with
such a path. These strings must never change: existing installs would hold two entries, and Codex
would ask to trust its hooks again.

## Build and test

Needs the .NET 10 SDK, clang (or gcc) with the zlib headers for the hook, and python3 for the tests.

```sh
export AVALONIA_TELEMETRY_OPTOUT=1   # Avalonia's build step sends usage data otherwise
dotnet build src/AgentLine.Linux -c Release -o src/AgentLine.Linux/bin/out
src/AgentLine.Linux/test.sh          # builds the app and the hook, then tests (needs python3)
src/AgentLine.Linux/test-install.sh  # install.sh end to end, in a temporary HOME
```

`install.sh`, the test scripts and the GitHub workflow set `AVALONIA_TELEMETRY_OPTOUT` themselves.
`install.sh` publishes the app (`dotnet publish -r <rid> --self-contained false`) rather than building
it: `test-install.sh` is what checks that path.

To try a build without installing it, run `src/AgentLine.Linux/bin/out/agentline` (set `DOTNET_ROOT` if
`dotnet` isn't on your `PATH`). It takes over from an installed AgentLine. To try it without real
sessions, point `AGENTLINE_STATE_DIR` at a folder of made-up state files.

The tests give every run a temporary `HOME` (and their own XDG folders and runtime folder), so
they never touch the real `~/.claude`, `~/.codex`, settings or running AgentLine. Nothing in them
needs a display: bringing a window up is tested against a made-up window list
(`AGENTLINE_FAKE_WINDOWS`), and the panel widget against stand-ins for `xfconf-query`
(`test-xfconf-query.py`) and the panel itself (`test-panel.sh`, run under its own name through
`AGENTLINE_PANEL_PROGRAM`, so a real panel is never restarted). The window side was tried by hand
on XFCE.
