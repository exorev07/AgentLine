<h1 align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/images/logo-dark.svg">
    <img src="docs/images/logo-light.svg" width="96" height="96" alt="AgentLine logo">
  </picture>
  <br>
  AgentLine
</h1>

<p align="center">
  <a href="https://github.com/exorev07/AgentLine/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/exorev07/AgentLine?color=b3a4f2&labelColor=262624"></a>
  <a href="https://github.com/exorev07/AgentLine/releases"><img alt="Downloads" src="https://img.shields.io/github/downloads/exorev07/AgentLine/total?color=b3a4f2&labelColor=262624"></a>
  <img alt="Windows 11" src="https://img.shields.io/badge/Windows-11-8f8d87?labelColor=262624">
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-8f8d87?labelColor=262624">
  <a href="#supported-agents"><img alt="Works with Claude Code and Codex" src="https://img.shields.io/badge/works%20with-Claude%20Code%20%7C%20Codex-8f8d87?labelColor=262624"></a>
  <a href="LICENSE"><img alt="MIT License" src="https://img.shields.io/badge/license-MIT-8f8d87?labelColor=262624"></a>
</p>

<h3 align="center">
  Your coding agents' status, live on the Windows 11 taskbar.
</h3>

<p align="center">
  <a href="https://github.com/exorev07/AgentLine/releases/latest"><b>Download for Windows</b></a>
  &nbsp;·&nbsp;
  <a href="src/AgentLine.Linux/README.md">Install on Linux (experimental)</a>
  &nbsp;·&nbsp;
  <a href="#supported-agents">Supported agents</a>
  &nbsp;·&nbsp;
  <a href="#settings">Settings</a>
  &nbsp;·&nbsp;
  <a href="https://github.com/exorev07/AgentLine/issues/new?template=bug_report.yml">Report a bug</a>
</p>

A small widget on the Windows 11 taskbar that shows what your AI coding agents are doing,
so you can see whether they're working, waiting for you or done while you're in another app.
It supports [Claude Code](https://code.claude.com/docs/en/overview) and
[Codex](https://github.com/openai/codex), side by side; more agents are planned (see
[Supported agents](#supported-agents)).

**On Linux (experimental):** there's a version for the XFCE panel, built from source. See
[AgentLine on Linux](src/AgentLine.Linux/README.md).

![A Codex session in Windows Terminal and Claude Code in VS Code work at the same time. The AgentLine widget on the taskbar shows the session that needs attention: amber while Claude Code waits for permission, then the Codex session once Claude Code is done. Hovering opens the panel with every session; clicking a row brings that session's window to the front, switching between Codex and VS Code. Working stretches are sped up](docs/images/demo.gif)

- **Live state at a glance:** working (in the agent's own colour: coral for Claude Code,
  periwinkle for Codex), needs you (amber, pulsing) or idle (grey),
  with the current action (`Editing auth.ts`, `Running npm test`, `Needs permission`).
- **Project, model and time:** which project, which model, and how long the turn has been
  running, or how long the session has been waiting for you.
- **Every session, every agent:** Claude Code and Codex sessions in one list, each with its
  own logo. The widget shows the one that most needs your attention; hover it for
  the full details and the rest of your sessions. Click a session to bring its terminal or
  VS Code window to the front, switching to its tab in Windows Terminal.
- **Notifications:** an optional Windows notification when a session needs you or finishes,
  sent only while its window isn't already in front.
- **Part of the taskbar:** it follows light and dark mode, turns see-through like the
  taskbar's own buttons when Windows' transparency effects are on, and can shrink to just
  its logo for a minimal look. It stays visible over the Start menu, hides under fullscreen
  apps, keeps clear of your app icons, and works with display scaling, auto-hide, and small
  and side taskbars. With several screens, put it on the main taskbar, on every taskbar, or
  on the screen you choose.
- **Private by design:** no login, no reading of your conversations. It only reads small
  status files that its own hook writes. Its one network call is a daily check for a newer
  version, which you can turn off.

## Contents

- [Supported agents](#supported-agents)
- [Requirements](#requirements)
- [Install](#install)
- [Using AgentLine](#using-agentline)
- [Settings](#settings)
- [Privacy](#privacy)
- [How it works](#how-it-works)
- [Known limitations](#known-limitations)
- [Troubleshooting](#troubleshooting)
- [Uninstall](#uninstall)
- [Build from source](#build-from-source)
- [Contributing](#contributing)
- [Code signing policy](#code-signing-policy)
- [Licence and credits](#licence-and-credits)

## Supported agents

| Agent | Status |
|---|---|
| Claude Code, in any terminal or the VS Code extension | Supported |
| Codex CLI, in any terminal | Supported (since 1.2.0) |
| Other coding agents (for example Gemini CLI, Antigravity) | Planned |

**Codex** asks you to trust new hooks before it runs them. The first time you start Codex
after installing AgentLine, it shows "Hooks need review": choose **Trust all** (or review
them with `/hooks`). It asks again only if AgentLine's hook entries change, which they are
designed not to. AgentLine adds its Codex hooks only when Codex is installed (`~/.codex`
exists); if you install Codex later, press **Add hooks** in AgentLine's settings (About >
Hooks), or run the AgentLine installer again. Tested with the Codex
CLI installed through npm; Codex in VS Code, its desktop app or a standalone install hasn't
been tried yet, so please [report](https://github.com/exorev07/AgentLine/issues/new?template=bug_report.yml)
how it goes.

Each tool needs its own way of reporting what it's doing, so support comes one tool at a
time, as each one's hooks or events allow. If there's one you'd like to see, please
[open an issue](https://github.com/exorev07/AgentLine/issues) saying which.

## Requirements

- Windows 11, 64-bit.
- A [supported agent](#supported-agents): Claude Code or Codex.

The installer carries its own copy of .NET, so nothing else is needed. The Linux version needs
other things: see [its guide](src/AgentLine.Linux/README.md#install).

## Install

These steps are for Windows. On Linux (experimental), run `./install.sh` from a clone of this
repository; [its guide](src/AgentLine.Linux/README.md#install) has the details.

1. Download `AgentLine-Setup-<version>.exe` from the
   [latest release](https://github.com/exorev07/AgentLine/releases/latest).
2. Run it. It installs for your Windows account only, so it needs no admin rights.
   The installer isn't code-signed yet, so your browser may flag the download as
   uncommon or unsafe (keep it to continue), and Windows SmartScreen may warn about an
   unrecognised app: choose **More info**, then **Run anyway**.
   From 1.6.0 on, installers are built by
   [GitHub Actions](https://github.com/exorev07/AgentLine/actions/workflows/build.yml)
   from this repository's code, with a public log for each build (see
   [Code signing policy](#code-signing-policy)).
3. Restart any Claude Code or Codex sessions that were already open, so they pick up the
   hooks. Codex asks once to trust them: choose **Trust all**.

The installer shows everything it will change before it starts:

- the app, in `%LOCALAPPDATA%\Programs\AgentLine\`
- the AgentLine hooks, added to `~/.claude/settings.json` and, if Codex is installed,
  `~/.codex/hooks.json` (each backed up first; your other settings and hooks are kept), and
  the small hook program they run, in `%LOCALAPPDATA%\AgentLine\`
- start at login (an option, on by default; change it later in AgentLine's settings or
  in Task Manager > Startup apps)
- an "AgentLine" Start menu shortcut

To update, run a newer installer over the old one. Your settings are kept.

### Staying up to date

Once a day AgentLine checks GitHub for a newer version and, if there is one, sends a
notification; clicking it opens the release page. It never downloads or installs anything
itself. Turn it off, or check right away, under **Settings > About > Check for updates**.
To hear about releases another way, choose **Watch > Custom > Releases** on the
[repository page](https://github.com/exorev07/AgentLine), or follow the
[releases feed](https://github.com/exorev07/AgentLine/releases.atom).

## Using AgentLine

The widget sits on the taskbar just left of the tray, and only while a Claude Code or Codex
session is open. With more than one screen you can move it to another screen's taskbar
(just left of its clock) or show it on all of them: see **Show the widget on** in the
settings below. It follows the taskbar's light or dark mode, and lets the taskbar show
through while Windows' transparency effects are on (or always, or never: see
[Settings](#settings)). Each session shows its agent's
logo, on a tile at the widget's left edge: Claude's for Claude Code, OpenAI's for Codex.

<!-- align="center" on a div is the only way to centre a table on GitHub. The pictures are
     taken at 125% and shown at their 100% size, so they stay sharp on high-DPI screens. -->
<div align="center">

| | Working | Needs you | Done |
|---|:---:|:---:|:---:|
| **Dark** | <img src="docs/images/state-working-dark.png" width="230" alt="Working, dark"> | <img src="docs/images/state-needs-dark.png" width="230" alt="Needs you, dark"> | <img src="docs/images/state-done-dark.png" width="230" alt="Done, dark"> |
| **Light** | <img src="docs/images/state-working-light.png" width="230" alt="Working, light"> | <img src="docs/images/state-needs-light.png" width="230" alt="Needs you, light"> | <img src="docs/images/state-done-light.png" width="230" alt="Done, light"> |

</div>

| Logo | State | Line 1 | Time |
|---|---|---|---|
| Coral (Claude Code), periwinkle (Codex) | Working | What the agent is doing now | Since you sent the prompt |
| Amber, pulsing | Needs you | `Needs permission`, `Needs your input`, or an API error | How long it has waited |
| Grey | Done | `Done`, or `Stopped` when you stopped a Codex turn, with what the turn did: `Done · Edited invoice.py +2`, or `Done · 14 Tool calls` | How long ago it finished |

- **Line 2** shows the project folder and model on the left, the time on the right, in a
  monospace font. A session that just finished reads `Now`.
- **Mixed agents:** Claude Code and Codex sessions share one list and one order; the agent
  doesn't change where a session ranks. Notifications name the agent
  (`Codex · weather-cli needs you`) while sessions from both are open.
- **+N** on the right counts your other sessions. Sessions that haven't had a prompt yet
  aren't counted, but they're still listed when you hover.
- **Hover** the widget for a panel with more room. At the top, the session the widget shows,
  in full: the whole action, project, model and time, its folder, and a line of stats such as
  `12 Tool calls · 3 Files edited · Accept edits · Open 1h 05m` (tool calls and edited files
  count the current turn; the default permission mode isn't shown). Below it, your other
  sessions, ordered as the widget picks them: needs you first, then working, then the most
  recently finished. Rest the pointer on one of them for a moment and it opens to the same
  details; move to another and that one opens instead.
- **Click** the widget, or a session in the panel, to bring that session's window to the
  front (Windows Terminal, the classic console or VS Code), restoring it if minimised. In
  Windows Terminal it also switches to the session's tab. The panel stays open after a
  click, so you can bring up several sessions one after another.
- **Right-click** the widget, or the tray icon, for the menu: show or hide the widget,
  start at login, settings, the repository, report a bug, view logs and exit.
- **Quiet:** if a working or waiting session hasn't changed for 10 minutes (a setting), the
  logo turns grey and the time reads `12m ago` on the widget, `no update for 12m` in the
  hover panel (see
  [Known limitations](#known-limitations)).

<p align="center">
  <img src="docs/images/flyout-dark.png" width="379" alt="The widget and its hover panel: a Claude Code session that needs permission, in full, then a Codex session editing a file (with the OpenAI logo) and a finished Claude Code session">
</p>

When the taskbar is crowded, the widget makes room: it shortens the project name, drops the
model once the name is down to a few letters, then shows the logo alone, and hides when even
that doesn't fit. Whatever it leaves out is still in the hover panel. The first time it has
to fall back to the logo or hide, AgentLine tells you with a notification, and a banner at
the top of the settings says so for as long as it lasts. On a small taskbar it shows one
line; on a left or right taskbar, the logo alone. For the most minimal look, choose
**Widget size** > **Logo only** in the settings: the widget is then always just the logo in
its state colour, and hovering lists every session as before.

The tray icon starts in Windows' **^** overflow area. Drag it onto the taskbar to keep it in
view. Left-click it to open the settings.

## Settings

<p align="center">
  <img src="docs/images/settings-dark.png" width="600" alt="The settings window">
</p>

- **General:** show the widget, start at login, theme (follow Windows, dark or light), and
  what a left-click on the tray icon does.
- **Widget:** which taskbar it's on (the main one, all of them, or a chosen screen's), its
  size (full, or the logo only), its background, and whether the full widget shows the project
  name, model, elapsed time and the `+N` count. A see-through background lets the taskbar
  show through, like Windows' own taskbar buttons; by default it's used while Windows'
  **Transparency effects** are on (Settings > Personalization > Colors), and the widget stays
  solid while the theme is set to the opposite of the taskbar's light or dark mode, so its
  text stays readable. Other screens
  have a taskbar only when Windows' **Show my taskbar on all displays** is on (Settings >
  Personalization > Taskbar > Taskbar behaviors). While the chosen screen is unplugged or
  has no taskbar, the widget sits on the main taskbar, and goes back once it can.
- **Sessions:** when a session goes quiet (5, 10, 15 or 30 minutes, or never), and whether
  to list sessions that haven't had a prompt yet.
- **Notifications:** when a session needs you (on by default), when one finishes (off by
  default), and whether to play Windows' notification sound. Clicking a notification brings
  the session's window to the front. Windows holds them back under Do not disturb, and by
  default drops them while an app is full screen (a video, a game). To get them then, untick
  "When using an app in full-screen mode" in Windows' Settings > System > Notifications >
  Turn on do not disturb automatically (the settings page has a button that opens it).
- **About:** checks for a newer version once a day (on by default) or when you click
  **Check now**, checks that the hooks are working (the last event from each agent), adds them
  for an agent installed after AgentLine (**Add hooks**) or takes them out without uninstalling
  (**Remove hooks**, click twice to confirm), exports, imports or resets your settings,
  opens the logs, lists licences and credits, and can uninstall AgentLine.

While a crowded taskbar leaves the widget only its logo, or no room at all, a banner at the
top of the settings says so, with a button to Windows' taskbar settings.

Settings are saved as soon as you change them, in `%LOCALAPPDATA%\AgentLine\settings.json`.

## Privacy

AgentLine is built to know as little as possible:

- **One network call: the update check.** Once a day (and when you click **Check now**)
  AgentLine asks GitHub's public API for the repository's latest release
  (`api.github.com/repos/exorev07/AgentLine/releases/latest`) and compares its version number
  with yours. The request carries nothing about you or your sessions: GitHub sees your IP
  address and a `User-Agent` of `AgentLine/<version>`, as with any web request. Nothing is
  downloaded or installed. Turn it off under **Settings > About > Check for updates**, and
  AgentLine connects to nothing at all. No usage data, ever.
- **No credentials or conversations.** It never reads your agents' login tokens, cookies or
  transcripts. The hook stores the event, the tool name and its target (a file name or the
  command), the project folder, the model and timestamps. Never your prompts or the agent's
  replies. To switch to a session's Windows Terminal tab, the app reads the terminal's
  title, the name shown on the tab.
- **Nothing about your sessions leaves your computer.** The hook and the app share one folder,
  `%LOCALAPPDATA%\AgentLine\state\`, and a session's file is deleted when the session ends.
- **Your settings are edited carefully.** In `~/.claude/settings.json` and
  `~/.codex/hooks.json` the installer (and the settings' **Add hooks** / **Remove hooks**)
  only adds or removes AgentLine's own hooks, backs the file up first, and leaves the file
  untouched if it can't parse it.

## How it works

```text
Claude Code ─┐
             ├─hooks─▶ %LOCALAPPDATA%\AgentLine\state\<session>.json ──watch──▶ taskbar widget
Codex ───────┘
```

1. **Hooks.** Each agent runs a small program (`agentline-hook.exe`) on its hook events.
   Claude Code: `SessionStart`, `UserPromptSubmit`, `PreToolUse`, `PermissionRequest`,
   `Notification`, `Stop`, `StopFailure`, `PostModelSwitch` and `SessionEnd`. Codex (which
   runs it with `--agent codex`): `SessionStart`, `UserPromptSubmit`, `PreToolUse`,
   `PermissionRequest`, `PostToolUse`, `PreModelRequest`, `PostModelRequest`, `Stop`,
   `Interrupt` and `SessionEnd`. It takes about 100 ms, so it doesn't slow the agent down.
2. **State files.** It writes one small JSON file per session, including which agent it is
   and which process the session runs in. The format is in [hooks/README.md](hooks/README.md).
3. **The app** watches that folder and redraws the widget. If a session's agent process has
   gone without saying so (terminal closed with X, a crash), it removes that session within
   seconds.

The app itself knows almost nothing about the agents: it reads those state files, and only
needs each agent's name, logo and working colour. Everything specific to one agent lives in
the hook. Supporting another tool means teaching the hook that tool's events, so it writes
the same files.

**Taskbar placement.** Windows 11 has no supported way to add things to the taskbar
(deskbands are gone). So, like [FluentFlyout](https://github.com/unchihugo/FluentFlyout),
AgentLine makes its window a child window of the taskbar, over its empty area. Windows then
treats it as part of the taskbar. Every 2 seconds it checks where the taskbar's app buttons
end, using UI Automation on a background thread, and keeps clear of them, since the taskbar
doesn't know the widget is there. If Explorer restarts, the widget comes back by itself.

## Known limitations

- **Esc and denied permissions aren't seen in Claude Code.** It fires no hook when you press
  Esc or deny a permission prompt, so the session keeps its last state until the next event.
  This is why a session goes "quiet" (grey) after 10 minutes without an update (Settings >
  Sessions changes the time). Codex does
  report both, so its sessions show `Stopped` at once.
- **A new Codex session appears with its first prompt.** Codex reports a session only once
  you send it something, so a freshly opened Codex isn't listed as "Ready" the way Claude
  Code is.
- **Codex model changes show late.** Codex fires no event on `/model`; the new model appears
  with the next prompt.
- **Stats are approximate.** "Done · Edited ..." and, in the hover panel, "Files edited"
  list files changed with the agent's own editing tools (Codex: `apply_patch`); files
  changed by a shell command or script aren't included, so a turn that changed files that
  way shows only its tool calls. A tool call counts as it starts, so one you then deny still
  counts. Hooks report no token or cost figures, so there are none.
- **Several Codex terminals.** Codex doesn't tell AgentLine which terminal a session runs
  in, so AgentLine works it out (details in [hooks/README.md](hooks/README.md)). With two or
  more Codex terminals started at about the same time, clicking a Codex session may bring up
  the other one.
- **Windows Terminal tabs.** Clicking a session brings its window to the front and switches
  to its tab, found by the tab's name. When AgentLine can't tell which tab it is (two tabs
  with the same name, a profile with a fixed tab title, or the session in a split pane that
  isn't focused), it brings up the window and leaves the tab as it is.
- **Model after install.** Sessions already open when you install show no model until
  they're restarted or you run `/model`. The VS Code extension doesn't report the model at
  start either; it appears once you pick one.
- **Taskbar space.** On a busy taskbar with centred icons, the widget may shrink to the logo
  or hide. Left-aligned icons (Settings > Personalization > Taskbar > Taskbar behaviors)
  leave it more room.

## Troubleshooting

- **The widget doesn't appear.** It only shows while a Claude Code or Codex session is open.
  Restart sessions that were open before you installed. Settings > About > **Hooks** shows the
  last event AgentLine received from each agent. Also check that **Show the widget** is on.
- **The widget is only a logo, or gone, on a busy taskbar.** It sits between the app icons and
  the tray, so many open or pinned apps leave it less room: it shrinks to its logo, then
  hides until there's room again (a banner at the top of the settings says so). Left-aligned
  icons (Settings > Personalization > Taskbar > Taskbar behaviors > Taskbar alignment) or
  fewer pinned apps may give it some space.
- **Codex sessions don't appear.** Codex runs new hooks only once you trust them: in Codex,
  run `/hooks` and trust AgentLine's. If you installed Codex after AgentLine, press
  **Add hooks** in AgentLine's settings (About > Hooks) so it adds them.
- **The widget appears only after a click elsewhere.** While the taskbar itself is the active
  window, or Start or Search is open, Windows doesn't let other apps place anything on it.
  AgentLine keeps trying every 2 seconds and appears once you click into another window; the
  error log notes it once ("Attaching the widget to the taskbar").
- **The widget isn't on my other screen.** Choose that screen (or All taskbars) under
  Settings > Widget > **Show the widget on**. The screen is only listed while it has a
  taskbar: turn on Windows' **Show my taskbar on all displays** (Settings > Personalization >
  Taskbar > Taskbar behaviors).
- **No model on line 2.** When the taskbar is crowded and there's no room for it, the widget
  leaves the model out; hover it to see the model in the panel.
- **No notifications while watching a full-screen video.** Windows'
  "When using an app in full-screen mode" rule (on by default) drops them: they don't even
  reach the notification centre. Untick it under Windows' Settings > System > Notifications >
  Turn on do not disturb automatically; AgentLine's settings (Notifications > Full-screen apps)
  open that page for you. This lets other apps' notifications through too.
- **Something went wrong.** Right-click the widget or tray icon > **View logs**. Errors are
  written to `%LOCALAPPDATA%\AgentLine\error.log` (time, error and stack trace only; your
  user folder appears as `~`). Please attach it to a [bug report](https://github.com/exorev07/AgentLine/issues/new?template=bug_report.yml).
- **The pinned icon shows an old picture after an update.** That's Windows' icon cache. It
  refreshes when Explorer restarts, or after signing out and back in.

## Uninstall

Uninstall AgentLine in Settings > Apps > Installed apps, or with the **Uninstall** button at
the bottom of AgentLine's settings. It removes everything: the app, its hooks in
`~/.claude/settings.json` and `~/.codex/hooks.json` (your own hooks stay), the login entry,
the shortcut, and its settings and logs.

One thing is left on purpose: whenever AgentLine changes one of those two files, it first
saves a copy of it next to the original, named like `settings.json.agentline-backup-20261214-223000`.
They hold your own settings, so the uninstaller doesn't delete them. Once you're sure your
settings are fine, you can delete them.

## Build from source

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
dotnet build src/AgentLine -c Release
src/AgentLine/bin/Release/net10.0-windows/AgentLine.exe
```

Only one copy runs at a time: starting another one takes over from the running copy. To try
it with made-up state files instead of your real sessions, point it at another folder first:
`$env:AGENTLINE_STATE_DIR = "C:\temp\agentline-test"`.

**Install from source.** `install.ps1` builds and installs the app into
`%LOCALAPPDATA%\AgentLine\app\` with the same hooks, login entry and shortcut. It shows
what it will change and asks first. Use it or the installer, not both.

```powershell
powershell -ExecutionPolicy Bypass -File install.ps1             # install or update
powershell -ExecutionPolicy Bypass -File install.ps1 -Uninstall  # remove everything
```

**Build the installer.** Install [Inno Setup](https://jrsoftware.org/inno-setup) 6.7 or later
(`winget install JRSoftware.InnoSetup`), then run
`powershell -ExecutionPolicy Bypass -File installer\build.ps1`. It writes
`installer\out\AgentLine-Setup-<version>.exe`; the version comes from
`src/AgentLine/AgentLine.csproj`.

**Tests.** `hooks/test-hook.ps1` tests the hook program, and `installer/test-hook-setup.ps1`
tests the code that edits `settings.json` and Codex's `hooks.json`.

### Project layout

```text
src/AgentLine/        the app (C# / WPF, .NET 10)
src/AgentLine.Linux/  the app for Linux (C# / Avalonia, experimental; see its README)
hooks/                the hook program (C# 5, built with the compiler that ships in Windows), its tests and the state file format
hooks/linux/          the same hook built for Linux, and its tests
installer/            the Inno Setup script, its build script and tests
install.ps1           install or uninstall from source
install.sh            the same on Linux
AGENTS.md             guidance for coding agents working on AgentLine (CLAUDE.md imports it)
docs/images/          the pictures in this README
.github/              the build workflows (GitHub Actions), issue forms and pull request template
```

## Contributing

Bug reports, ideas and pull requests are welcome: [CONTRIBUTING.md](CONTRIBUTING.md) has
the issue forms, how to build and test, and the few rules the code follows. Questions go to
[Discussions](https://github.com/exorev07/AgentLine/discussions). Found a security
problem? Please report it privately, as [SECURITY.md](SECURITY.md) describes, not in an issue.

The main plan is support for more coding agents (see [Supported agents](#supported-agents));
a request saying which tool you use helps decide the order. Smaller ideas for later: custom
fonts and colours for the widget, Windows' own blurred acrylic look for the hover panel
(like Quick Settings), and languages other than English. The look is deliberately minimal:
greys with one lavender accent, no gradients or icon packs.

## Code signing policy

The installers aren't signed yet. AgentLine plans to apply to the SignPath Foundation for
free code signing for open-source projects; once accepted, release installers will carry this
line: Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by
[SignPath Foundation](https://signpath.org).

- **Builds.** Release installers are built by the
  [Build workflow](https://github.com/exorev07/AgentLine/actions/workflows/build.yml) on
  GitHub Actions, straight from this repository's source, with a public log for each build.
- **Committers and reviewers:** [exorev07](https://github.com/exorev07). Pull requests from
  anyone else are reviewed before they are merged.
- **Approvers:** [exorev07](https://github.com/exorev07) approves each release before it is
  signed.
- **Privacy.** AgentLine sends nothing about you or your sessions anywhere. Its only network
  call is the daily update check, which asks GitHub for the latest release number and can be
  turned off; see [Privacy](#privacy).

## Licence and credits

AgentLine is released under the [MIT License](LICENSE).

- [WPF-UI](https://github.com/lepoco/wpfui) (MIT) for the settings window's Windows 11 controls.
- [JetBrains Mono](https://github.com/JetBrains/JetBrainsMono) (SIL Open Font License 1.1) for
  the second line (project, model and time) on the widget and in the hover panel, built into
  the app.
- [.NET](https://dotnet.microsoft.com) (MIT), included in the installer.
- [Inno Setup](https://jrsoftware.org/inno-setup) for the installer.
- Segoe Fluent Icons, Windows' own icon font, for the menu and settings icons.
- [Avalonia](https://avaloniaui.net) (MIT) for the Linux version's windows, and
  [Tmds.DBus.Protocol](https://github.com/tmds/Tmds.DBus) (MIT) for its notifications.

The licence texts of AgentLine, WPF-UI, JetBrains Mono and .NET ship with the app in
`Assets\Licenses` and are listed in the settings window's About section.

### Trademarks

AgentLine is an independent project, not made or endorsed by Anthropic or OpenAI. The
Claude logo in the widget (`src/AgentLine/Assets/ClaudeLogo.xaml`) is a trademark of
Anthropic, and the OpenAI logo shown for Codex sessions (`src/AgentLine/Assets/OpenAILogo.xaml`)
is a trademark of OpenAI; neither is covered by this project's licence. The widget draws
each as a single-colour shape in the session's state colour, only to show which tool a
session runs in. The working colours (coral for Claude Code, periwinkle for Codex, taken
from the Codex app icon) are AgentLine's choice, not official brand colours. Their shape data
comes from [Simple Icons](https://simpleicons.org) (CC0) and
[LobeHub Icons](https://github.com/lobehub/lobe-icons) (MIT). AgentLine's own logo (the app and tray icons)
is the project's own design.
