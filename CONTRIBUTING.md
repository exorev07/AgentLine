# Contributing to AgentLine

Thanks for helping. Bug reports, ideas and pull requests are all welcome.

## Reporting a bug

[Open a bug report](https://github.com/exorev07/AgentLine/issues/new?template=bug_report.yml).
The form asks for what helps most:

- your AgentLine version (right-click the widget or tray icon, or on Linux the session list: the
  version is the first line of the menu)
- your Windows version, or your Linux distribution, desktop, and whether it's X11 or Wayland
- which agent (Claude Code, Codex or Antigravity) and how it was running: Windows Terminal, the classic
  console, the VS Code extension, herdr, Orca or a Linux terminal
- your taskbar setup, if the bug is about where the widget sits (alignment, size, position,
  auto-hide, display scaling)
- the error log, if there is one: right-click the widget or tray icon > **View logs**, or
  `%LOCALAPPDATA%\AgentLine\error.log` (Linux: `~/.local/share/AgentLine/error.log`)

The error log has only times, errors and stack traces, with your user folder shown as `~`.
Still, read it before pasting, and leave out anything you'd rather not share.

For a security problem, don't open an issue: report it privately as
[SECURITY.md](SECURITY.md) describes.

## Asking for another agent

AgentLine supports Claude Code, Codex and Antigravity today and is meant for any coding agent.
[Request an agent](https://github.com/exorev07/AgentLine/issues/new?template=agent_request.yml)
and say which tool you use. A link to its docs on hooks, events or plugins helps a lot: support
depends on the tool telling AgentLine what it's doing.

## Questions

Ask in [Discussions](https://github.com/exorev07/AgentLine/discussions/categories/q-a)
rather than an issue: how something works, whether AgentLine fits your setup, anything that
isn't a bug or an idea.

## Ideas

[Suggest an idea](https://github.com/exorev07/AgentLine/issues/new?template=feature_request.yml).
Say what you'd like and what it would help with, rather than only how to build it.

## Pull requests

For anything bigger than a small fix, please open an issue first, so we can agree on the
approach before you spend time on it.

Each pull request is built and tested by GitHub Actions; the result shows on the pull
request. Run the tests below locally first to save a round trip.

### Build and test

**Windows** needs Windows 11 and the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
dotnet build src/AgentLine -c Release                                   # the app
powershell -ExecutionPolicy Bypass -File hooks\build.ps1                # the hook
powershell -ExecutionPolicy Bypass -File hooks\test-hook.ps1            # hook tests
powershell -ExecutionPolicy Bypass -File installer\test-hook-setup.ps1  # settings.json edit tests
```

Run the app from `src/AgentLine/bin/Release/net10.0-windows/AgentLine.exe`. Only one copy runs at a
time: starting another takes over from the running one.

**Linux** (experimental) needs the .NET 10 SDK, clang or gcc with the zlib headers, and python3 for
the tests:

```sh
hooks/linux/test-hook.sh             # builds the hook, then tests it
src/AgentLine.Linux/test.sh          # builds the app and the hook, then tests
src/AgentLine.Linux/test-install.sh  # install.sh from start to finish, in a temporary home folder
```

It shares source files with the Windows app, so GitHub Actions builds and tests both on every pull
request. Linux-only code in a shared file goes inside `#if AGENTLINE_LINUX`.

To try the app without real sessions, point it at a folder of made-up state files first:
`$env:AGENTLINE_STATE_DIR = "C:\temp\agentline-test"`. The state file format is in
[hooks/README.md](hooks/README.md).

### Install from source, or build the installer

On Linux, `./install.sh` is the normal way to install: see the [Linux guide](docs/linux.md#install).

On Windows, `install.ps1` builds the app and installs it into `%LOCALAPPDATA%\AgentLine\app\` with the
same hooks, login entry and shortcut as the installer. It shows what it will change and asks first.
Use it or the installer, not both.

```powershell
powershell -ExecutionPolicy Bypass -File install.ps1             # install or update
powershell -ExecutionPolicy Bypass -File install.ps1 -Uninstall  # remove everything
```

To build the installer itself, install [Inno Setup](https://jrsoftware.org/inno-setup) 6.7 or later
(`winget install JRSoftware.InnoSetup`), then:

```powershell
powershell -ExecutionPolicy Bypass -File installer\build.ps1
```

It writes `installer\out\AgentLine-Setup-<version>.exe`; the version comes from
`src/AgentLine/AgentLine.csproj`.

### Project layout

```text
src/AgentLine/        the Windows app (C# / WPF, .NET 10)
src/AgentLine.Linux/  the Linux app (C# / Avalonia, experimental)
hooks/                the hook program, its tests and the state file format
hooks/linux/          the same hook built for Linux, and its tests
installer/            the Windows installer (Inno Setup), its build script and tests
install.ps1           install or uninstall from source on Windows
web-install.ps1       downloads and runs the released installer (the README's command)
install.sh            install or uninstall on Linux
docs/                 the user guides and their pictures
AGENTS.md             guidance for coding agents working on AgentLine (CLAUDE.md imports it)
.github/              the build workflows, issue forms and pull request template
```

[AGENTS.md](AGENTS.md) describes the architecture and the rules below in more detail; it's
written for coding agents but reads fine for people too. If you use one, it picks the file up
by itself: Codex and Antigravity read it directly, Claude Code through `CLAUDE.md` (which
imports it) and Gemini CLI through `.gemini/settings.json`. Change the guidance in
`AGENTS.md` only.

### Rules

- **Safe by design.** No network calls (the one exception is the daily update check in
  `UpdateCheck.cs`, which the user can turn off), and never read an agent's credentials,
  cookies or transcripts.
- **Never change an agent's hook command.** Not the command, matcher or timeout of the entries
  `HookSetup.cs` writes: Codex asks users to trust the hooks again whenever they change, and
  existing installs keep the old entry until they reinstall.
- **Test with real sessions.** For changes to the hook or to finding a session's window, try a
  real session of each agent touched: fake state files have no processes behind them.
- **Keep the app agent-neutral.** Anything specific to one tool belongs in its hook or adapter,
  which writes the shared state files. The app only reads those.
- **The hook stays fast and plain.** `hooks/AgentLineHook.cs` runs before every tool call and is
  built with the C# compiler that ships in Windows, which only supports C# 5 (no `$"..."`, `?.`,
  `nameof`). Keep it plain ASCII.
- **Keep the taskbar responsive.** The widget is a child window of the taskbar and shares its
  input queue, so slow work (UI Automation, file access) goes off the UI thread.
- **Nothing personal in commits:** no usernames, absolute home paths, emails or tokens. Use
  `%LOCALAPPDATA%` or `~`.
- **No demo GIFs or videos in commits.** Git keeps every version for good, so each new
  recording makes the repo bigger to clone. Drag the file into a GitHub comment, post
  it, and link to the `github.com/user-attachments/...` address it gives you (the link is private
  until the comment is posted). Small screenshots in `docs/images` are fine.

### Style

- Simple, readable code over clever patterns. Explain non-obvious C#, WPF or Win32 choices in
  a comment.
- A minimal look: greys with one lavender accent for AgentLine itself, each agent's logo in
  its own colours, a faint amber or green tint on the logo's tile for "needs you" and "done",
  and crimson for the settings' "widget hidden" alert. The greys are warm, and neutral while the
  widget is see-through. No gradients, glow, emoji or icon packs (Segoe Fluent Icons, Windows' own
  icon font, is fine); the agents' own logos keep their colours, gradients included. Colours live
  only in `src/AgentLine/Themes/Dark.xaml` and `Light.xaml` and are used by key, never as hex in
  code.
- In anything users read (UI text, installer, READMEs, logs) it's "the widget".

By contributing, you agree that your contribution is licensed under the project's
[MIT License](LICENSE).
