# AgentLine on Windows

Everything about using AgentLine on Windows 11. On Linux, see the [Linux guide](linux.md).
New here? Start with the [README](../README.md).

- [Install and update](#install-and-update)
- [Reading the widget](#reading-the-widget)
- [Hover, click and right-click](#hover-click-and-right-click)
- [Where the widget sits](#where-the-widget-sits)
- [Settings](#settings)
- [Troubleshooting](#troubleshooting)
- [Known limitations](#known-limitations)
- [Privacy in detail](#privacy-in-detail)
- [How it works](#how-it-works)
- [Uninstall](#uninstall)

## Install and update

You need 64-bit Windows 11 and Claude Code, the Codex CLI or the Antigravity CLI. The [README](../README.md#windows-11)
has the install steps.

AgentLine works through *hooks*: small commands that Claude Code, Codex and Antigravity run on your
computer at each step of a session (a prompt sent, a tool run, the turn ending). The installer adds
AgentLine's own hook, which tells the widget what each session is doing. Your other hooks and settings
stay as they are.

### winget

`winget install exorev07.AgentLine` downloads the same installer as the release page, checks it against
the SHA-256 listed for it, and runs it without its pages, so it takes the default choices (Start at login
is on: change it later in AgentLine's settings). To go through the installer's pages instead, add `-i`:

```powershell
winget install exorev07.AgentLine -i
```

### The PowerShell command

The README's command runs [`web-install.ps1`](../web-install.ps1), a short script you can read first. It:

1. asks GitHub for the latest AgentLine release and downloads its installer to a temporary folder;
2. checks the file against the SHA-256 GitHub lists for it, and stops if they don't match;
3. opens the installer, the same one as on the release page, and deletes the download afterwards.

The script changes nothing else itself. The installer still isn't code-signed, so your antivirus may
block it, and if Smart App Control is on, Windows blocks it with no way to run it anyway: AgentLine can't
be installed there until it's signed.

### What the installer changes

It installs for your Windows account only, and lists all of this before it starts (a winget install
skips its pages):

| What | Where |
|---|---|
| The app | `%LOCALAPPDATA%\Programs\AgentLine\` |
| The small hook program your agents run | `%LOCALAPPDATA%\AgentLine\` |
| AgentLine's hooks, next to any you already have | `~/.claude/settings.json` (in `CLAUDE_CONFIG_DIR` if you set it); if Codex is installed, `~/.codex/hooks.json`; if Antigravity is installed, `~/.gemini/config/hooks.json` (each backed up first) |
| Start at login (optional, on by default) | Change it later in AgentLine's settings, or in Windows' Settings > Apps > Startup |
| A Start menu shortcut | "AgentLine" |

### Codex

- **Trusting the hooks.** Codex runs new hooks only once you trust them. The first time you start it
  after installing AgentLine it shows "Hooks need review": choose **Trust all**, or review them
  with `/hooks`. It asks again only if AgentLine's hook entries change, which they're designed not to.
- **Installed Codex after AgentLine?** Press **Add hooks** in AgentLine's settings (About > Hooks),
  or run the AgentLine installer again.
- **What's been tested.** The Codex CLI installed through npm. Codex in VS Code, its desktop app and
  the standalone install haven't been tried yet, so please
  [say how it goes](https://github.com/exorev07/AgentLine/issues/new?template=bug_report.yml).

### Antigravity

- **No trust step.** Antigravity runs AgentLine's hooks from the next session on. They're in their own
  group, `agentline`, in `~/.gemini/config/hooks.json`; `/hooks` in `agy` lists them.
- **Installed Antigravity after AgentLine?** Press **Add hooks** in AgentLine's settings (About > Hooks),
  or run the AgentLine installer again.
- **What's been tested.** The Antigravity CLI (`agy` 1.6.7) in Windows Terminal and herdr. The Antigravity
  app and IDE haven't been tried yet, so please
  [say how it goes](https://github.com/exorev07/AgentLine/issues/new?template=bug_report.yml).

### Update

Run `winget upgrade exorev07.AgentLine` if you installed with winget, or run a newer installer over
the old one, or the [PowerShell command](#the-powershell-command) again. Your settings are kept.

Once a day AgentLine checks GitHub for a newer version and, if there is one, sends a notification;
clicking it opens the release page. It never downloads or installs anything itself. Turn the check
off, or check right away, under **Settings > About > Check for updates**. You can also follow the
[releases feed](https://github.com/exorev07/AgentLine/releases.atom).

## Reading the widget

The widget shows only while a Claude Code, Codex or Antigravity session is open.

| Logo tile | State | Line 1 | Time |
|---|---|---|---|
| Plain | Working | What the agent is doing now, such as `Editing auth.ts` | Since you sent the prompt |
| Flashes amber | Needs you | `Needs permission`, `Has a question`, `Plan ready for review`, `Needs your input`, an API error, or (Antigravity) `Stopped: step limit reached` or `Stopped: token budget reached` | How long it has waited |
| Green until you look at it, then plain | Done | `Done` and what the turn did, such as `Done · Edited invoice.py +2` or `Done · 14 Tool calls`. `Stopped` when you ended the turn with Esc or by denying a prompt (Codex, and Claude Code 2.1.335 or later) | How long ago it finished |
| Plain, with the logo grey | Quiet | The last known action | How long since the last update |

- **The logo** says which agent it is, in its own colours: Claude Code's mascot, the Codex mark,
  Antigravity's logo. The square tile behind it shows the state. A finished session's green goes
  once you've looked at it: its window was in front (in Windows Terminal or herdr, its tab was
  showing) or you clicked it. A turn that finishes while you're looking never turns green, and
  AgentLine remembers what you've seen when it restarts. Its next turn turns green again when it
  finishes.
- **Line 2** shows the project folder, the model and the time. A session that just finished reads `Now`.
- **+N** counts your other sessions. Sessions that haven't had a prompt yet aren't counted, but
  they're listed when you hover.
- **Quiet** means a working or waiting session hasn't changed for 10 minutes. You can change how long
  that takes under Settings > Sessions > **Mark as quiet after**;
  [Known limitations](#known-limitations) explains why it's needed.

With several sessions open, the widget shows the one that most needs you: first any that needs you,
then working, then the most recently finished. Every agent's sessions rank the same.

## Hover, click and right-click

- **Hover** for a panel with every session, grouped under Needs you, Working, Done (finished, not
  looked at yet) and Idle. Within a group, sessions keep the order they started in. Rest the pointer
  on a session to see its details: the whole action, folder, and stats such as
  `12 Tool calls · 3 Files edited · Accept edits · Open 1h 05m` (tool calls and edited files count
  the current turn).
- **Click** the widget, or a session in the panel, to bring that session's window to the front:
  Windows Terminal, the classic console or VS Code. In Windows Terminal it also switches to the
  session's tab, and in [herdr](https://herdr.dev) (the desktop app or herdr in a terminal) to the
  session's tab and pane (a subagent without a pane of its own opens as a peek in the herdr app), and in
  [Orca](https://github.com/stablyai/orca) to the session's terminal. After a click in the panel it
  stays open, so you can go through several sessions.
- **Right-click** the widget or the tray icon for the menu: show or hide the widget, start at login,
  settings, the repository, report a bug, view logs and exit.

The tray icon starts in Windows' **^** overflow area; drag it onto the taskbar to keep it in view.
Left-click it to open the settings.

## Where the widget sits

It sits just left of the tray. With more than one screen, you can put it on another screen's taskbar
(just left of its clock) or on all of them: see **Show the widget on** in the [settings](#settings).
It stays visible over the Start menu and hides under full-screen apps.

**On a crowded taskbar** it shortens the project name, then drops the model, then shows only the logo,
and hides when even that doesn't fit. The hover panel still has everything. The first time it falls
back to the logo or hides, AgentLine tells you with a notification, and a banner in the settings says
so for as long as it lasts.

**On a small taskbar** it shows one line; on a left or right taskbar, only the logo.

## Settings

<p align="center">
  <img src="images/settings-dark.png" width="600" alt="The settings window">
</p>

Open the settings from the right-click menu (on the widget or the tray icon), or by left-clicking the
tray icon. Changes are saved at once, in `%LOCALAPPDATA%\AgentLine\settings.json`.

| Section | What you can change |
|---|---|
| **General** | Show the widget, start at login, theme (follow Windows, dark or light), and what a left-click on the tray icon does |
| **Widget** | Which taskbar it's on, its size (full or logo only), its background, and whether it shows the project, model, time and `+N` |
| **Sessions** | **Mark as quiet after** (5, 10, 15 or 30 minutes, or Never; 10 by default), and **Show unused sessions**: whether to list sessions that haven't had a prompt yet, and **Show details on hover**: whether resting the pointer on a session in the hover panel opens its details (on by default) |
| **Notifications** | When a session needs you (on by default), when one finishes (off by default), and **Play a sound** (off by default) |
| **About** | Update check, hook status, add or remove the hooks, export, import or reset settings, **Logs** (View logs, Open folder), licences and **Uninstall AgentLine** |

A few of these need explaining:

- **Widget background.** See-through lets the taskbar show through, like Windows' own taskbar buttons.
  By default it follows Windows' **Transparency effects** (Settings > Personalization > Colors). The
  widget stays solid while its theme is the opposite of the taskbar's, so its text stays readable.
- **Show the widget on.** Other screens have a taskbar only when Windows' **Show my taskbar on all
  displays** is on (Settings > Personalization > Taskbar > Taskbar behaviors). While the screen you
  chose is unplugged or has no taskbar, the widget moves to the main one.
- **Notifications.** They're sent only while the session's window isn't already in front (in Windows
  Terminal and herdr, while the session's tab isn't the one showing), and name the agent while sessions
  of more than one agent are open. Clicking one opens the session. Windows holds them back under Do not
  disturb, and doesn't keep them in the notification centre: once one fades, the widget is where to look.
- **Remove hooks** takes AgentLine's hooks out without uninstalling. Click twice to confirm.

## Troubleshooting

<details>
<summary><b>The widget doesn't appear</b></summary>

Go through these in order:

1. **Is a session open?** The widget only shows while a Claude Code, Codex or Antigravity session is open
   (a Codex or Antigravity one from its first prompt).
2. **Is AgentLine running?** Look for its icon in the tray's **^** overflow. If it isn't there, start
   AgentLine from the Start menu.
3. **Did you restart your sessions after installing?** Sessions that were already open don't have the
   hooks yet.
4. **Is the widget turned on?** Right-click the tray icon and check that **Show the widget** is ticked.
5. **Is the taskbar crowded, or on the left or right?** See "The widget is only a logo" below.
6. **Is the taskbar itself, Start or Search active?** Click into another window (see "The widget
   appears only after I click somewhere else" below).
7. **Are the hooks working?** Settings > About > **Hooks** shows the last event AgentLine received from
   each agent. If it shows none, press **Add hooks** there.
</details>

<details>
<summary><b>Codex sessions don't appear</b></summary>

Codex runs new hooks only once you trust them: in Codex, run `/hooks` and trust AgentLine's hooks (or
restart Codex and choose **Trust all** when it asks). If you
installed Codex after AgentLine, press **Add hooks** in AgentLine's settings (About > Hooks). A new Codex
session shows up with its first prompt.
</details>

<details>
<summary><b>Antigravity sessions don't appear</b></summary>

Restart `agy` after installing: it reads its hooks when it starts. If you installed Antigravity after
AgentLine, press **Add hooks** in AgentLine's settings (About > Hooks). A new Antigravity session shows up
with its first prompt.
</details>

<details>
<summary><b>The widget is only a logo, or disappears, on a busy taskbar</b></summary>

It sits between the app icons and the tray, so many open or pinned apps leave it less room. Try
left-aligned icons (Settings > Personalization > Taskbar > Taskbar behaviors > Taskbar alignment) or
fewer pinned apps. If there's plenty of room, check that **Widget size** isn't set to **Logo only**.
</details>

<details>
<summary><b>The widget appears only after I click somewhere else</b></summary>

While the taskbar itself is active, or Start or Search is open, Windows doesn't let other apps place
anything on it. AgentLine keeps trying every 2 seconds and appears once you click into another window. The
error log notes it once ("Attaching the widget to the taskbar").
</details>

<details>
<summary><b>The widget isn't on my other screen</b></summary>

Choose that screen, or All taskbars, under Settings > Widget > **Show the widget on**. The screen is only
listed while it has a taskbar: turn on Windows' **Show my taskbar on all displays** (Settings >
Personalization > Taskbar > Taskbar behaviors).
</details>

<details>
<summary><b>The model is missing</b></summary>

On a crowded taskbar the widget leaves the model out; hover it to see the model. Claude Code sessions that
were open when you installed show no model until you restart them or run `/model`. The VS Code extension
doesn't report the model at the start; it appears once you pick one.
</details>

<details>
<summary><b>No notifications during a full-screen video or game</b></summary>

Windows drops them because of its "When using an app in full-screen mode" rule, on by default. Untick it
under Windows' Settings > System > Notifications > Turn on do not disturb automatically. AgentLine's
settings (Notifications > Full-screen apps) have a button that opens that page. This lets other apps'
notifications through too.
</details>

<details>
<summary><b>The pinned icon shows an old picture after an update</b></summary>

That's Windows' icon cache. It refreshes when Explorer restarts, or after you sign out and back in.
</details>

**Still stuck?** Right-click the widget or tray icon > **View logs**, and attach the log to a
[bug report](https://github.com/exorev07/AgentLine/issues/new?template=bug_report.yml). It's
`%LOCALAPPDATA%\AgentLine\error.log`, and has only times, errors and stack traces, with your user folder
shown as `~`. For questions, use [Discussions](https://github.com/exorev07/AgentLine/discussions).

## Known limitations

**Claude Code**

- **Esc and denied permissions need Claude Code 2.1.335 or later.** From that version Claude Code
  reports both, and the session shows `Stopped` at once, as with Codex. Older versions run no hook
  then, so the session keeps its last state until the next event, or goes quiet (they may also warn
  that the hook event "Interrupt" is unknown and was ignored; nothing else changes). Installing a newer
  AgentLine adds this hook on its own.
- **Approving a permission prompt isn't seen.** The session keeps showing that it needs you while the
  approved tool runs, until its next step. Claude Code runs no hook on approval.

**Codex**

- **A new session appears with its first prompt.** Codex reports a session only once you send it something.
- **Model changes show late.** Codex reports nothing on `/model`; the new model appears with the next prompt.
- **Automatic approval review shows as needing you.** When Codex lets its own reviewer approve
  requests (`approvals_reviewer = auto_review`), it still reports the request as a permission prompt
  and doesn't say the reviewer will decide. So the session flashes amber, and sends a "needs you"
  notification if those are on, for the few seconds the review takes.
- **Approving shows a little late.** Codex reports nothing on approval. The session goes back to
  working when the approved command finishes, or about 10 seconds into a longer one.
- **Several Codex terminals.** Codex doesn't say which terminal a session runs in, so AgentLine
  [works it out](../hooks/README.md#how-the-hook-finds-the-agents-process). With two or more started at
  about the same time, clicking a session may bring up the wrong one.

**Antigravity**

- **Waiting for approval shows as working.** Antigravity runs no hook while it asks permission, nor when you
  deny it or press Esc, so the session keeps its last action until the next prompt, or goes quiet.
- **A new session appears with its first prompt**, and model changes show with the next prompt, as with Codex.
- **A finished conversation stays listed** until `agy` exits or starts a new conversation (`/new`):
  Antigravity reports no session end.
- **Several Antigravity tabs in one Windows Terminal window.** By default Antigravity leaves the tab's name
  alone, so its tabs are named after the shell and AgentLine can't tell them apart: clicking a session brings
  up the window but not its tab. Turn on **Terminal Title** in agy's `/config` (agy 1.6.4 or later) with
  `Session name` and `Project` ticked (`Agent status` is fine too): each tab then gets its own name, from the
  conversation's title or, before it has one, the project.

**All agents**

- **Stats are approximate.** Edited files are those changed with the agent's own editing tools, not by a
  shell command or script. A tool call counts as it starts, so one you then deny still counts.
- **No token use or cost.** Hooks don't report them, so AgentLine can't show them. (It uses no tokens
  itself: see [Privacy in detail](#privacy-in-detail).)
- **Windows Terminal tabs** are found by name. When two tabs share a name, a profile has a fixed tab title,
  or the session is in a split pane that isn't focused, AgentLine brings up the window and leaves the tab as
  it is.
- **herdr in a terminal:** with herdr windows of several sessions open (`herdr --session <name>`),
  AgentLine brings up one showing the session's herdr session. If you opened that window after closing the
  one you started the session in, the first click can take a moment longer while AgentLine asks herdr where
  the session is. Two windows of the same herdr session show the same thing: AgentLine brings up either.
- **A terminal run as administrator:** clicking a session brings up its window, but in herdr the pane stays
  as it is: Windows doesn't let ordinary programs like AgentLine control programs run as administrator, and
  herdr refuses them. Start the terminal normally to have AgentLine switch to the session.
- **Orca:** clicking a session brings up Orca's window, also after Orca was closed and reopened (its
  terminals keep running meanwhile), and switches to the session's terminal, found by its title as in
  Windows Terminal: when two of Orca's terminals share a title, Orca stays on the one it shows.

## Privacy in detail

- **No extra tokens.** The hook runs on your computer when an agent calls it, outside the model. It prints
  nothing back to Claude Code or Codex, so nothing is added to the conversation (Antigravity wants a reply
  from every hook, so it gets `{}`, or `{"decision":"allow"}` before a tool runs, which leaves the choice
  to Antigravity's own permission rules). Neither the hook
  nor the app ever calls a model, so AgentLine doesn't touch your usage or limits. Each hook run takes
  about 100 ms.
- **One network call: the update check.** Once a day (and when you click **Check now**) AgentLine asks
  GitHub's public API for the latest release
  (`api.github.com/repos/exorev07/AgentLine/releases/latest`) and compares its version number with yours.
  The request carries nothing about you or your sessions: GitHub sees your IP address and a `User-Agent` of
  `AgentLine/<version>`, as with any web request. Turn it off under **Settings > About > Check for updates**,
  and AgentLine connects to nothing at all. The Linux app has no update check.
- **No credentials or conversations.** AgentLine never reads your agents' login tokens, cookies or
  transcripts. The hook stores the event, the tool name and its target (a file name or the command), the
  project folder, the model and timestamps. Never your prompts or the agent's replies. To switch to a
  session's Windows Terminal tab, the app reads the terminal's title, the name shown on the tab. For a session
  in herdr, it asks herdr which pane or terminal runs the agent's process (herdr's list of them and their
  process ids) and tells herdr to show it. Before a notification, it asks herdr which tab is showing. For a
  session in Orca, it asks Orca for its terminals' titles and tells Orca to show the one with the session's.
- **Secrets in commands are hidden.** Passwords, tokens and keys that the hook recognises in a command are
  stored and shown as `***`. It can't recognise every one, so take care when sharing your screen.
- **Nothing about your sessions leaves your computer.** The hook and the app share one folder,
  `%LOCALAPPDATA%\AgentLine\state\`, and a session's file is deleted when the session ends.
- **Your settings are edited carefully.** In `~/.claude/settings.json`, `~/.codex/hooks.json` and
  `~/.gemini/config/hooks.json` AgentLine
  only adds, updates or removes its own hooks, leaving every entry where it is and the file's line endings
  as they were. It backs the file up first, and leaves it untouched if it can't parse it.

## How it works

1. **Hooks.** Each agent runs a small program, `agentline-hook.exe`, when something happens in a session: it
   starts, you send a prompt, a tool runs, permission is needed, the turn ends. It takes about 100 ms.
   [hooks/README.md](../hooks/README.md) lists every event.
2. **State files.** The program writes one small JSON file per session.
3. **The app** watches that folder and redraws the widget. If an agent has gone without saying so (its
   terminal was closed, or it crashed), its session is removed within seconds.

The app itself knows little about the agents: only their name and logo (and on Linux, a colour). Everything specific to one
agent is in the hook, so supporting another tool mostly means teaching the hook that tool's events.

**On the taskbar.** Windows 11 has no supported way to add things to the taskbar. So, like
[FluentFlyout](https://github.com/unchihugo/FluentFlyout), AgentLine makes its window a child of the
taskbar, over its empty area. While the widget shows, it checks every 2 seconds where the app buttons end and keeps clear of them;
while it's hidden (no session open), it doesn't check at all.
If Explorer restarts, the widget comes back by itself.

## Uninstall

Use Windows' Settings > Apps > Installed apps, or **Uninstall AgentLine** at the bottom of AgentLine's
settings (About). It removes the app, its hooks (your own stay), the login entry, the shortcut, and its settings and
logs.

The backups of your agents' settings are left on purpose, next to the originals, with names like
`settings.json.agentline-backup-20261214-223000`. Once you're sure your settings are fine, you can delete
them.
