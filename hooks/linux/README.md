# AgentLine hooks on Linux

The same hook program as on Windows, `hooks/AgentLineHook.cs`, built for Linux: one native file,
`agentline-hook`, that needs no .NET to run. It reads one event on stdin and writes the same
state files, in the same format (see [the hooks README](../README.md#state-file-format)). Only
the Linux build defines `AGENTLINE_LINUX`, and every Linux-only piece sits inside
`#if AGENTLINE_LINUX`, so the Windows build (`hooks/build.ps1`) compiles exactly what it did before.

| File | What it is |
|---|---|
| `agentline-hook.csproj` | Builds `../AgentLineHook.cs` ahead of time (.NET 10, `PublishAot`). |
| `test-hook.sh` | Builds it and checks it against sample events in a temporary folder. |

## Build and test

Needs the .NET 10 SDK, and clang (or gcc) with the zlib headers for ahead-of-time compiling.

```sh
dotnet publish hooks/linux/agentline-hook.csproj -c Release -r linux-x64 -o hooks/linux/bin
hooks/linux/test-hook.sh    # builds, then runs the tests (needs python3)
```

`test-hook.sh` alone is enough to build and test; the `dotnet publish` line only builds.

Without clang, add `-p:CppCompilerAndLinker=gcc` (`test-hook.sh` does this by itself). The result
links only against glibc (`libc`, `libm`). CI builds it on Ubuntu 22.04, for an older glibc that runs on
more systems, and prints the oldest glibc it needs; a local build on a newer system may need a newer one.

## What differs from Windows

- **State folder:** `~/.local/share/AgentLine/state/` (`$XDG_DATA_HOME/AgentLine/state/`), what
  .NET gives for `LocalApplicationData` on Linux, asked for without its exists-check (it gives
  "" while `~/.local/share` doesn't exist). `AGENTLINE_STATE_DIR` still overrides it.
- **Private files:** the hook creates folders as 700 and files as 600 (`umask`), and closes a
  default state folder that an older version left open to other accounts.
- **Finding the agent's process:** the parent chain is read from `/proc/<pid>/stat`, and
  processes are matched by their name there (`comm`): `claude` or `node` for Claude Code,
  `codex` for Codex, `agy` for Antigravity's CLI (not yet seen live on Linux). Not by the exe's file name: Claude Code's native exe is a file named after
  its version (`~/.local/share/claude/versions/<version>`). Codex's daemon check looks for
  `/app-server-daemon/` in the exe's path (`/proc/<pid>/exe`).
- **Start time:** `btime` from `/proc/stat` plus the process's start (field 22 of its `stat`)
  divided by `CLK_TCK`, written like Windows' (`2026-12-03T11:58:02.1200000Z`), so to 10 ms.
  `btime` moves when the clock is stepped (a time sync after boot), so the hook also writes the
  start in clock ticks and the boot's id (`agent_start_ticks`, `agent_boot_id`), which don't.
  The app goes by those, and so does the hook when it checks whether a stored process is one
  still running (a Codex session's terminal, the model kept over `/clear`). A file without them
  is compared by its start time.
- **Taking turns:** a lock file, `hook.lock` in the state folder, in place of the named mutex
  (which, built ahead of time for Linux, locks only within one process).
- **Edited files:** compared exactly, as Linux file names are case-sensitive.

## How the agents run it (seen live)

- **Claude Code** 2.1.353 runs a hook command through `/bin/sh -c`, so the hook's parent is `sh`
  and its grandparent `claude`.
- **Codex** 0.174 (npm install) runs the hook command directly, with no shell, from the `codex`
  process in the terminal, in both the TUI and `codex exec`: no `node` process in between and no
  app-server daemon. Codex loads hooks from a project's `.codex/` only once that folder is
  trusted; hooks from `~/.codex/hooks.json` don't need that.
- **Antigravity CLI** is set up (`--agent antigravity --event <Event>`, run through `sh`) but
  not yet tried on Linux.

Linux support is experimental: so far it's been tried on Linux Mint 22.3 (XFCE on X11). Setting
up the hook entries, and reading the state files for status bars: `agentline`, in
[src/AgentLine.Linux](../../src/AgentLine.Linux/README.md). `install.sh` at the repo root installs
both, and the app shows the sessions in the widget in the XFCE panel, a session list that opens on a
click and, if turned on, a tray icon.
