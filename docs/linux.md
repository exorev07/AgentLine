# AgentLine on Linux

AgentLine for the XFCE panel: much the same widget, session list and notifications as on Windows.

> [!IMPORTANT]
> **Linux support is experimental.** So far it has been tried on one setup: Linux Mint 22.3, XFCE 4.18
> on X11, with Claude Code 2.1.353 and Codex 0.174. Antigravity's CLI (`agy`) is set up too, but hasn't
> been tried on Linux yet. There's no ready-made download yet, so you build it
> from source with one script. If you try it elsewhere, please
> [say how it went](https://github.com/exorev07/AgentLine/discussions).

![AgentLine on XFCE on X11, in two parts. First, Claude Code in VS Code and Codex in a terminal work at the same time; when Claude Code asks for permission the widget on the panel turns amber and a notification comes up, and its Show button brings VS Code to the front. Hovering the widget shows its tooltip, clicking it opens the session list, and clicking a row brings that session's window to the front. Then the same with Claude Code and Codex both in terminals, until both are done. Pauses are cut](https://github.com/user-attachments/assets/0318a627-eb0b-4d10-a0f6-79e1eb000154)

- [What works where](#what-works-where)
- [Install](#install)
- [Hover, click and right-click](#hover-click-and-right-click)
- [Waybar, Polybar and other bars](#waybar-polybar-and-other-bars)
- [Settings](#settings)
- [Commands](#commands)
- [Update or uninstall](#update-or-uninstall)
- [Troubleshooting](#troubleshooting)
- [What's missing compared to Windows](#whats-missing-compared-to-windows)

## What works where

| | XFCE on X11 | Other desktops on X11 | Wayland |
|---|---|---|---|
| Widget in the panel | Yes | No | No |
| Status text for a bar (Waybar, Polybar) | Yes | Should work | Should work |
| Session list, settings, notifications | Yes | Should work | Should work |
| Click a session to open its window | Yes | Should work | No |

"Should work" means it isn't tied to XFCE, but nobody has reported trying it yet. On GNOME or KDE you
get the session list and notifications, but no panel widget unless you use a bar.

Not sure whether you're on X11 or Wayland? Run `echo $XDG_SESSION_TYPE`.

## Install

AgentLine works through *hooks*: small commands that Claude Code, Codex and Antigravity run at each step
of a session (a prompt sent, a tool run, the turn ending). The install adds AgentLine's own hook, which
tells the widget what each session is doing. Your other hooks and settings stay as they are.

**1. Install what it needs.** On Linux Mint 22 or Ubuntu 24.04:

```sh
sudo apt update
sudo apt install git dotnet-sdk-10.0 clang zlib1g-dev xfce4-genmon-plugin
```

On other distributions, install the same things under their own names:

| | What for |
|---|---|
| [.NET 10 SDK](https://learn.microsoft.com/dotnet/core/install/linux) | Builds and runs the app. Keep it installed |
| clang or gcc, with the zlib headers | Builds the hook |
| Generic Monitor plugin (`xfce4-genmon-plugin`) | An XFCE panel item that shows a command's output: it shows the widget. Step 3 sets it up for you. Not needed on other desktops |

**2. Build and install AgentLine.**

```sh
git clone https://github.com/exorev07/AgentLine.git
cd AgentLine
mkdir -p ~/.local/bin   # where the agentline command goes
./install.sh
```

The script lists everything it will change and asks before it starts. It needs no `sudo`. When it's
done, it starts AgentLine.

**3. Put the widget in the panel** (XFCE only).

```sh
~/.local/bin/agentline panel-widget add
```

The panel restarts once to load the widget.

**4. Restart any open Claude Code, Codex or Antigravity sessions** (type `/exit` or close the terminal,
then start the agent again). Codex asks once to review the new hooks: choose **Trust all**.

**5. Check that it works.** Start a session and send a prompt: the widget appears in the panel, just left
of the tray (the panel's notification area), within a second. Until a session is open, the widget is
empty. You can also run `~/.local/bin/agentline status` in a terminal: it prints the session.

<details>
<summary>What <code>install.sh</code> changes</summary>

| What | Where |
|---|---|
| The app and the hook | `~/.local/share/AgentLine/` |
| The `agentline` command | `~/.local/bin/`, if that folder exists. Never over a file that isn't AgentLine's |
| AgentLine's hooks, next to any you already have | `~/.claude/settings.json`; if Codex is installed, `~/.codex/hooks.json`; if Antigravity is installed, `~/.gemini/config/hooks.json` (each backed up first) |
| Start at login | `~/.config/autostart/agentline.desktop` |
| An applications menu entry, which opens the settings | `~/.local/share/applications/agentline.desktop` |
| The JetBrains Mono font, for the widget | `~/.local/share/fonts/AgentLine/` |

`agentline panel-widget add` changes the XFCE panel's settings. The first time, it copies them to
`~/.config/xfce4/xfconf/xfce-perchannel-xml/xfce4-panel.xml.agentline-backup-<time>` first; that one
copy is kept, the panel as it was before AgentLine.

Running `install.sh` again is safe. It doesn't add anything twice, and keeps start at login off if you
turned it off. Use `./install.sh -y` to skip the question.
</details>

## Hover, click and right-click

- **The widget** shows the session that most needs you: the action on line 1; the project, model and time
  on line 2; then `+N` for your other sessions. The logo is coral (Claude Code), periwinkle (Codex)
  or green (Antigravity) while working, amber while it needs you, and grey when done or quiet. Hover it
  for a tooltip with every session. On a vertical panel it's turned to read from the top down, like the
  panel's clock.
- **Click the widget** to open the session list. Rest the pointer on a session to see its details. Esc, or
  a click elsewhere, closes the list.
- **Click a session** in the list to bring its terminal or VS Code window to the front (X11 only). When a
  terminal has several windows, AgentLine picks the one whose title names the project. It doesn't switch
  tabs.
- **Right-click the session list** for the menu: show or hide the widget, start at login, settings, the
  repository, report a bug, view logs and exit.
- **Notifications** tell you when a session needs you and, if you turn it on, when one finishes. Their
  **Show** button opens the session. On XFCE, clicking the rest of the notification only closes it.

## Waybar, Polybar and other bars

`agentline status` prints the first session as one line of text, for Polybar and similar bars.
`agentline status --json` prints what a Waybar custom module reads:

```json
"custom/agentline": {
    "exec": "agentline status --json",
    "return-type": "json",
    "escape": true,
    "interval": 2
}
```

Keep `"escape": true`: without it, an `&` or `<` in a command or file name breaks the text. To style it,
use the classes `working`, `needs_you`, `idle`, `quiet` and `none`. If your bar can't find `agentline`,
give it the full path, `$HOME/.local/bin/agentline` (with your home folder written out, if your bar
doesn't expand `$HOME`).

To open the session list from a click or a keyboard shortcut, run `agentline flyout`.

## Settings

Open them from the applications menu (**AgentLine**), the right-click menu, or with `agentline settings`.
You can change the theme, the widget's size and what it shows, when a session goes quiet, notifications,
start at login and the tray icon (off by default). The About section shows whether the hooks are working,
and can add or remove them. Changes are saved at once, in `~/.local/share/AgentLine/settings.json`.

## Commands

Options start with `--`; subcommands (`flyout`, `status`, `panel-widget`) don't.

| Command | What it does |
|---|---|
| `agentline` | Starts AgentLine |
| `agentline flyout` | Opens or closes the session list |
| `agentline settings` | Opens the settings |
| `agentline status` | Prints the first session (`--json` for all of them) |
| `agentline panel-widget add` / `remove` | Puts the widget in the XFCE panel, or takes it out |
| `agentline --start-at-login on` / `off` | Turns start at login on or off |
| `agentline --install-hooks` / `--remove-hooks` | Adds or removes AgentLine's hooks |
| `agentline --exit` | Quits AgentLine |

## Update or uninstall

There's no update check on Linux yet. From the folder you cloned:

```sh
git pull && ./install.sh     # update
./install.sh --uninstall     # remove everything, including the panel widget
```

Uninstalling also deletes AgentLine's own settings. It keeps your own hooks, and the backups of your
agents' settings next to the originals (timestamped copies named `*.agentline-backup-*`). To hear
about new versions, choose **Watch > Custom > Releases** on the
[repository page](https://github.com/exorev07/AgentLine).

## Troubleshooting

- **`agentline: command not found`.** Run it as `~/.local/bin/agentline`. If that folder is new, sign out
  and back in so your shell finds it. If the file isn't there, the folder didn't exist when you installed:
  run `mkdir -p ~/.local/bin`, then `./install.sh` again.
- **The widget doesn't appear.** It shows only while AgentLine is running and a session is open. Start
  AgentLine with `agentline`, restart sessions that were open before you installed, check that
  **Show the widget** is ticked (right-click the session list), and that `agentline panel-widget add` worked.
  Settings > About shows whether the hooks are working, and `agentline status` prints what AgentLine sees.
- **`panel-widget add` fails.** "Generic Monitor plugin isn't installed": install `xfce4-genmon-plugin`.
  "This isn't an XFCE desktop": there's no panel widget outside XFCE, but you can use a
  [bar](#waybar-polybar-and-other-bars).
- **No notifications.** They need a notification service, such as `xfce4-notifyd` on XFCE. Notifications
  for finished turns are off until you turn them on in the settings.
- **Codex sessions don't appear.** Run `/hooks` in Codex and trust AgentLine's hooks (or restart Codex and
  choose **Trust all** when it asks). If you installed Codex after AgentLine, run
  `agentline --install-hooks`. A new session shows up with its first prompt.
- **Antigravity sessions don't appear.** Restart `agy`: it reads its hooks when it starts. If you installed
  Antigravity after AgentLine, run `agentline --install-hooks`. A new session shows up with its first prompt.
- **The app stopped starting after a .NET change.** It runs on the .NET 10 SDK it was built with. If you
  moved or removed that (the widget goes blank and `agentline` prints a .NET error), install the SDK again
  and rerun `./install.sh`.

Still stuck? [Report a bug](https://github.com/exorev07/AgentLine/issues/new?template=bug_report.yml) with
your distribution, desktop, and whether it's X11 or Wayland. The log is
`~/.local/share/AgentLine/error.log`. The [limits of the agents' own hooks](guide.md#known-limitations) (in the Windows guide)
are the same as on Windows.

## What's missing compared to Windows

- A ready-made download, and the update check
- A panel widget for desktops other than XFCE
- Opening a session's window on Wayland, and switching to its terminal tab (tmux, kitty, WezTerm)
- The see-through widget background
- The agents' logos in their own colours, and the green tile for a finished turn until you've seen it
- Switching to the session's pane in herdr or its terminal in Orca on a click
- Exporting, importing and resetting the settings

Want to help with one of these? See [Contributing](../CONTRIBUTING.md) and the
[developer notes](../src/AgentLine.Linux/README.md).
