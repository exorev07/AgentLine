<!-- The banner is two PNGs (dark and light), drawn at 2x so it stays sharp on high-DPI screens. -->
<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/images/banner-dark.png">
    <img src="docs/images/banner-light.png" width="100%" alt="AgentLine: Your coding agents' status, live on your taskbar. Beside the name, three widgets: Claude Code editing a file, Codex waiting for permission, and a finished Antigravity session">
  </picture>
</p>

<p align="center">
  <a href="https://github.com/exorev07/AgentLine/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/exorev07/AgentLine?color=b3a4f2&labelColor=262624"></a>
  <a href="#windows-11"><img alt="winget" src="https://img.shields.io/winget/v/exorev07.AgentLine?label=winget&color=b3a4f2&labelColor=262624"></a>
  <a href="https://github.com/exorev07/AgentLine/releases"><img alt="Downloads" src="https://img.shields.io/github/downloads/exorev07/AgentLine/total?color=b3a4f2&labelColor=262624"></a>
  <a href="#windows-11"><img alt="Windows 11" src="https://img.shields.io/badge/Windows-11-8f8d87?labelColor=262624"></a>
  <a href="#linux-experimental"><img alt="Linux: experimental" src="https://img.shields.io/badge/Linux-experimental-8f8d87?labelColor=262624"></a>
  <a href="LICENSE"><img alt="MIT License" src="https://img.shields.io/badge/license-MIT-8f8d87?labelColor=262624"></a>
</p>

<p align="center">
  <a href="https://github.com/exorev07/AgentLine/releases/latest"><b>Download for Windows</b></a>
  &nbsp;·&nbsp;
  <a href="#linux-experimental"><b>Install on Linux</b></a>
  &nbsp;·&nbsp;
  <a href="docs/guide.md">Windows guide</a>
  &nbsp;·&nbsp;
  <a href="https://github.com/exorev07/AgentLine/discussions">Ask a question</a>
</p>

Set your coding agents loose, then go do something else. AgentLine sits on your taskbar and tells
you at a glance which of your [Claude Code](https://code.claude.com/docs/en/overview),
[Codex](https://github.com/openai/codex) and [Antigravity](https://antigravity.google) sessions are
busy, which are done and which are stuck waiting on you. No more flipping between windows to check
whether it's finished yet.

And it costs you nothing: no account, no extra tokens, no peeking. AgentLine listens to the agents'
hooks (small commands they run on your own computer at each step of a session), so it never adds a
word to your conversations or calls a model, and it never reads your prompts, the agent's replies
or your logins. Nothing about your sessions leaves your machine.

![Claude Code, Codex and Antigravity work at the same time, each in its own Windows Terminal window. The AgentLine widget on the taskbar flashes amber while Claude Code waits for permission; hovering opens the panel, with the sessions grouped under Needs you, Working and Idle. Resting on Claude Code's row opens its details, and clicking it brings its terminal to the front to approve. With the panel open, each session moves down to Done as it finishes, its logo's tile turning green; clicking a Done row brings that session's window to the front and moves it down to Idle. Working stretches are sped up](https://github.com/user-attachments/assets/07a8e303-5054-4a5d-af87-4e8049ec2096)

## Features

- **See what each agent is doing:** the current action, the project, the model and how long it's
  been going, with the session's state on the agent's logo tile.
- **The session that needs you comes first:** the widget shows the one that most needs you. Hover
  it to see every session, and rest on one for its folder and what the turn has done so far.
- **Back to the right tab in one click:** click a session to bring its terminal or VS Code window
  to the front, on the session's own tab in Windows Terminal or [herdr](https://herdr.dev), or its
  terminal in [Orca](https://github.com/stablyai/orca).
- **Done stays green until you've seen it:** a finished turn says what it did, such as
  `Done · Edited invoice.py +2`, and its tile stays green until you've looked at its window.
- **Notifications when it matters:** when a session needs you and, if you like, when one finishes.
  None for a session whose window you're already looking at.
- **At home on the taskbar:** it follows light and dark mode, can be see-through like Windows' own
  taskbar buttons, shrinks to just a logo on a crowded taskbar, and can sit on every screen's
  taskbar.

### The state, at a glance

<!-- align="center" on a div is the only way to centre a table on GitHub. The pictures are
     taken at 125% and shown at their 100% size, so they stay sharp on high-DPI screens. -->
<div align="center">

| Working | Needs you | Done |
|:---:|:---:|:---:|
| <picture><source media="(prefers-color-scheme: dark)" srcset="docs/images/state-working-dark.png"><img src="docs/images/state-working-light.png" width="240" alt="The widget while an agent is working"></picture> | <picture><source media="(prefers-color-scheme: dark)" srcset="docs/images/state-needs-dark.png"><img src="docs/images/state-needs-light.png" width="240" alt="The widget while an agent needs you"></picture> | <picture><source media="(prefers-color-scheme: dark)" srcset="docs/images/state-done-dark.png"><img src="docs/images/state-done-light.png" width="240" alt="The widget once an agent is done"></picture> |
| Plain tile | Tile flashes amber | Tile turns green until you look |

</div>

A working or waiting session that hasn't changed for 10 minutes goes quiet: its logo turns grey.

### Every session, one hover away

<p align="center">
  <img src="docs/images/flyout-dark.png" width="379" alt="The widget and its hover panel, grouped: under Needs you a Claude Code session that needs permission, under Working a Codex session editing a file, under Idle a finished Antigravity session">
  <br>
  <sub>The session that needs you in full, with its folder and what the turn has done; the rest below.</sub>
</p>

<details>
<summary>The settings window</summary>
<br>
<p align="center">
  <img src="docs/images/settings-dark.png" width="600" alt="The settings window: show the widget, start at login, theme, which taskbar the widget is on, its size and its background">
</p>

Open it from the right-click menu or the tray icon. The [Windows guide](docs/guide.md#settings) lists
every setting.

</details>

## Install

AgentLine works with these agents:

| Agent | Status |
|---|---|
| **Claude Code**, in a terminal or the VS Code extension | Supported |
| **Codex CLI**, in a terminal | Supported |
| **Antigravity CLI** (`agy`), in a terminal | Supported on Windows; untested on Linux. The Antigravity app and IDE are untested |
| Gemini CLI and others | Planned. [Request an agent](https://github.com/exorev07/AgentLine/issues/new?template=agent_request.yml) |

On Windows it works in Windows Terminal, the classic console, VS Code, [herdr](https://herdr.dev) (the
desktop app or in a terminal) and [Orca](https://github.com/stablyai/orca): click a session to jump to its
tab, pane or terminal.

### Windows 11

1. Open a terminal (press Start, type *Terminal* and open it), paste this and press Enter:

   ```powershell
   winget install exorev07.AgentLine
   ```

   Or use this PowerShell command, which downloads the latest installer, checks it and opens it
   ([what the script does](docs/guide.md#the-powershell-command)):

   ```powershell
   irm https://raw.githubusercontent.com/exorev07/AgentLine/main/web-install.ps1 | iex
   ```

   Or download `AgentLine-Setup-<version>.exe` from the
   [latest release](https://github.com/exorev07/AgentLine/releases/latest) and run it. Whichever you choose,
   it needs no admin rights, and nothing else has to be installed.
2. Restart any Claude Code, Codex or Antigravity sessions that were already open: type `/exit` or
   close the terminal, then start the agent again (in VS Code, reload the window).
3. Codex asks once to review the new hooks: choose **Trust all**.
4. Start a session and send a prompt. The widget appears just left of the tray (the icons next to
   the clock). Until a session is open nothing shows on the taskbar; AgentLine's icon waits in the
   tray's **^** overflow. (The installer starts AgentLine, and so does signing in to Windows while
   **Start at login** is on.)

> [!NOTE]
> The installer isn't code-signed yet, so Windows may warn about it, mostly when you download it
> in a browser. To continue, keep the download, then choose **More info** > **Run anyway**.
> Installers are [built in public](#code-signing-policy) from this repository's code.

Wondering what it changes on your PC? The app, a small hook program and AgentLine's own entries in
your agents' settings, each backed up first: see
[what the installer changes](docs/guide.md#what-the-installer-changes). The
[Windows guide](docs/guide.md) also covers updating, settings, [troubleshooting](docs/guide.md#troubleshooting)
and [uninstalling](docs/guide.md#uninstall).

### Linux (experimental)

On Linux the widget sits in the **XFCE panel**. There's no ready-made download yet: a script
builds it from source. So far it has been tried on Linux Mint 22.3 with XFCE 4.18 on X11.

![AgentLine on XFCE on X11, in two parts. First, Claude Code in VS Code and Codex in a terminal work at the same time; when Claude Code asks for permission the widget on the panel turns amber and a notification comes up, and its Show button brings VS Code to the front. Hovering the widget shows its tooltip, clicking it opens the session list, and clicking a row brings that session's window to the front. Then the same with Claude Code and Codex both in terminals, until both are done. Pauses are cut](https://github.com/user-attachments/assets/0318a627-eb0b-4d10-a0f6-79e1eb000154)

**Will it work on my desktop?**

| Your desktop | What you get |
|---|---|
| XFCE on X11 | The panel widget, session list, notifications, and click to open a session's window |
| Waybar or Polybar | The status as text in your bar, through the `agentline status` command. Untested (should work) |
| Other desktops, and Wayland | Untested (the session list and notifications should work). There's no panel widget outside XFCE, and clicking a session can't bring up its window on Wayland |

With the .NET 10 SDK, clang (or gcc) and XFCE's Generic Monitor plugin installed:

```sh
git clone https://github.com/exorev07/AgentLine.git
cd AgentLine
mkdir -p ~/.local/bin          # where the agentline command goes
./install.sh                   # lists its changes and asks before making them
~/.local/bin/agentline panel-widget add   # puts the widget in the XFCE panel
```

Then restart open sessions, as on Windows. The **[Linux guide](docs/linux.md)** has the packages to
install, Waybar setup, what differs from Windows, and how to update or uninstall.

Tried it on another distribution or desktop?
[Say how it went](https://github.com/exorev07/AgentLine/discussions), whether it worked or not.

## Privacy

- **No extra tokens.** The hooks run on your computer, outside the model. AgentLine adds nothing to
  the agent's context and never calls a model, so your usage and limits stay exactly as they were.
- **Your sessions stay on your computer.** AgentLine reads only small status files that its own
  hook writes, plus, to switch to a session, terminal titles and herdr's and Orca's lists of their
  terminals. A session's file is deleted when the session ends.
- **No conversations or credentials.** The hook records the event, the tool and its target (a file
  name or command), the project folder, the model and the time. Never your prompts, the agent's
  replies, login tokens or cookies.
- **One network call, on Windows only.** Once a day it asks GitHub for the latest version number.
  You can turn that off. The Linux app makes no network calls.
- **Careful with your settings.** It adds only its own hooks to `~/.claude/settings.json`,
  `~/.codex/hooks.json` and `~/.gemini/config/hooks.json`, and backs each file up first.

[Privacy in detail](docs/guide.md#privacy-in-detail)

## How it works

```text
Claude Code ─┐
Codex ───────┼─ hooks ─▶ one small status file per session ─▶ AgentLine widget
Antigravity ─┘
```

Claude Code, Codex and Antigravity can run a program when something happens in a session: a *hook*. AgentLine's
hook writes the session's state to a file, and the app watches those files and updates the widget.
[Read more](docs/guide.md#how-it-works)

## Limitations

- Antigravity doesn't report when you press Esc or deny a permission prompt (nor does Claude Code
  before 2.1.335), so the widget keeps the last state until something else happens, or until it goes
  quiet (grey) after 10 minutes.
- On a crowded taskbar the widget shrinks to its logo, then hides until there's room.
- AgentLine doesn't show your token use or cost, as hooks don't report them. (It uses none itself.)

See all [known limitations](docs/guide.md#known-limitations) and
[troubleshooting](docs/guide.md#troubleshooting).

## Documentation

| I want to... | Read |
|---|---|
| Use AgentLine on Windows, change settings or fix a problem | [Windows guide](docs/guide.md) |
| Install and use AgentLine on Linux | [Linux guide](docs/linux.md) |
| Build it, test it or send a change | [Contributing](CONTRIBUTING.md) |
| Know what the hooks record, and the file format | [Hooks](hooks/README.md) |
| Report a security problem privately | [Security](SECURITY.md) |

## Contributing

Bug reports, ideas and pull requests are welcome. [CONTRIBUTING.md](CONTRIBUTING.md) explains how
to build and test, and the few rules the code follows. Next on the list is support for more coding
agents, so [say which one you use](https://github.com/exorev07/AgentLine/issues/new?template=agent_request.yml).

The Linux version was contributed and is maintained by [MobsLInep](https://github.com/MobsLInep).

## Code signing policy

The installers aren't signed yet. AgentLine plans to apply to the SignPath Foundation for
free code signing for open-source projects; once accepted, release installers will carry this
line: Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by
[SignPath Foundation](https://signpath.org).

- **Builds.** From 1.6.0 on, release installers are built by the
  [Build workflow](https://github.com/exorev07/AgentLine/actions/workflows/build.yml) on
  GitHub Actions, straight from this repository's source, with a public log for each build.
- **Committers and reviewers:** [exorev07](https://github.com/exorev07). Pull requests from
  anyone else are reviewed before they are merged.
- **Approvers:** [exorev07](https://github.com/exorev07) approves each release before it is
  signed.
- **Privacy.** AgentLine sends nothing about you or your sessions anywhere; see [Privacy](#privacy).

## Licence and credits

AgentLine is released under the [MIT License](LICENSE). It's an independent project, not made or
endorsed by Anthropic, OpenAI or Google.

<details>
<summary>Open-source components and trademarks</summary>

### Components

- [WPF-UI](https://github.com/lepoco/wpfui) (MIT) for the settings window's Windows 11 controls.
- [JetBrains Mono](https://github.com/JetBrains/JetBrainsMono) (SIL Open Font License 1.1) for
  the second line (project, model and time) on the widget and in the hover panel, built into
  the app.
- [.NET](https://dotnet.microsoft.com) (MIT), included in the Windows installer.
- [Inno Setup](https://jrsoftware.org/inno-setup) for the Windows installer.
- Segoe Fluent Icons, Windows' own icon font, for the menu and settings icons.
- [Avalonia](https://avaloniaui.net) (MIT) for the Linux version's windows, and
  [Tmds.DBus.Protocol](https://github.com/tmds/Tmds.DBus) (MIT) for its notifications.

On Windows, the licence texts of AgentLine, WPF-UI, JetBrains Mono and .NET ship with the app in
`Assets\Licenses` and are listed in the settings window's About section.

### Trademarks

The Claude Code logo (its mascot) and the Claude logo shown for Claude Code sessions
(`src/AgentLine/Assets/ClaudeCodeLogo.xaml`, `ClaudeLogo.xaml`) are trademarks of Anthropic,
the Codex and OpenAI logos shown for Codex sessions (`CodexLogo.xaml`, `OpenAILogo.xaml`) are
trademarks of OpenAI, and the Google Antigravity logo shown for Antigravity sessions
(`AntigravityLogo.xaml`, `AntigravityColourLogo.xaml`, `AntigravityLogo.png`) is a trademark of
Google LLC; none is covered by this project's licence. They are shown only to say which tool a
session runs in. On Windows the widget draws each logo in its own colours, with the session's
state on the tile behind it; on Linux it draws a single-colour shape in the state colour. The
Linux working colours (coral for Claude Code, periwinkle for Codex, taken from the Codex app
icon, and green for Antigravity, taken from its logo) are AgentLine's choice, not official brand
colours. The logos' shape data comes from [Simple Icons](https://simpleicons.org) (CC0) and
[LobeHub Icons](https://github.com/lobehub/lobe-icons) (MIT). AgentLine's own logo (the app and
tray icons) is the project's own design.

</details>
