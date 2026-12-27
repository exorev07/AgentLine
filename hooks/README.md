# AgentLine hooks

Hooks for Claude Code, Codex and the Antigravity CLI that record what each session is doing,
for the taskbar app to show. One program serves them all: Claude Code runs it with no
arguments, Codex with `--agent codex`, Antigravity with `--agent antigravity --event <Event>`.

| File | What it is |
|---|---|
| `AgentLineHook.cs` | The hook program. Reads one event on stdin, writes one state file. |
| `build.ps1` | Compiles it to `bin\agentline-hook.exe` with the C# compiler built into Windows. No SDK needed. |
| `test-hook.ps1` | Builds it and checks it against sample events in a temporary folder. |
| `linux/` | The same program built for Linux (experimental), and its tests. See [its README](linux/README.md). |
| `settings-snippet.json` | The Claude Code hook entries the installer and `install.ps1` add, for reference or manual setup. |
| `codex-hooks-snippet.json` | The same for Codex's `~/.codex/hooks.json`. |
| `antigravity-hooks-snippet.json` | The same for Antigravity's `~/.gemini/config/hooks.json`: one group, `agentline`. |

## Install

The hooks are installed together with the app, by the installer or by `install.ps1` in the
repo root (see [the main README](../README.md#install)). Both put the hook program at
`%LOCALAPPDATA%\AgentLine\agentline-hook.exe` and have the app add the hook entries to
`~/.claude/settings.json` (or `settings.json` in `CLAUDE_CONFIG_DIR` when that is set), to `~/.codex/hooks.json` when Codex is installed (its folder,
`CODEX_HOME` or `~/.codex`, exists), and to `~/.gemini/config/hooks.json` when Antigravity is
installed (`~/.gemini/antigravity`, `antigravity-cli` or `antigravity-ide` exists; not
`~/.gemini` alone, which Gemini CLI uses too) (`AgentLine.exe --install-hooks`,
`src/AgentLine/HookSetup.cs`), after backing each file up, keeping your other settings and
hooks. Running either again updates AgentLine's entries in place; uninstalling removes them
(`--remove-hooks`). For an agent installed after AgentLine, the settings window's **Add
hooks** button (About > Hooks) makes the same edit for every installed agent, and **Remove
hooks** next to it takes AgentLine's entries out again, as uninstalling does. Restart any
open sessions afterwards.

Codex runs a hook only once you have trusted it: at its next start it shows "Hooks need
review" (choose Trust all, or review them in `/hooks`). It stores a hash of each entry and asks
again whenever one changes, so AgentLine's Codex entries (command, matcher, timeout) must stay
exactly the same from version to version. It knows each entry by its event and its place in
that event's list (`hooks.json:session_start:0:0` in `config.toml`), so hook setup changes
entries where they stand: an entry that's already right isn't moved, and a new one (an event a
newer AgentLine handles) goes at the end of its event's list. Only the new entry needs
trusting then. The order of the events in the file doesn't matter. Setup also keeps each
file's own line endings.

For manual setup, build with `build.ps1`, copy `bin\agentline-hook.exe` anywhere, and
merge `settings-snippet.json` into `~/.claude/settings.json`, `codex-hooks-snippet.json`
into `~/.codex/hooks.json` and `antigravity-hooks-snippet.json` into
`~/.gemini/config/hooks.json` (as a group of its own), with the real path. Codex runs hook commands with PowerShell on
Windows, hence the `& '...'` form there. Antigravity runs them with `cmd.exe`, hence
`call "..."`: a command starting with a quote can lose its quotes in `cmd.exe` when the path
holds `(`, `)` or `&`. Antigravity has no trust step; it reads the file when a session starts.

## Test

```powershell
powershell -ExecutionPolicy Bypass -File hooks\test-hook.ps1
```

To watch it live after installing, run a session and in another window:

```powershell
while ($true) { Clear-Host; Get-Content "$env:LOCALAPPDATA\AgentLine\state\*.json"; Start-Sleep 1 }
```

## State file format

One file per session: `%LOCALAPPDATA%\AgentLine\state\<session_id>.json` for Claude Code,
`codex-<session_id>.json` for Codex and `antigravity-<conversationId>.json` for Antigravity
(so two agents' ids can never collide). The other files the hook writes there are a
short-lived `clear-<pid>.model` around `/clear` (see
[Where the model comes from](#where-the-model-comes-from)), `<name>.json.<pid>.tmp` for a
moment during each write, and on Linux `hook.lock`; the app reads only `*.json`.
A session's file is created when the session starts (or on its first event, for sessions
started before the hooks were installed), replaced as a whole on every event (never
half-written), and deleted when the session ends (Antigravity has no session end: the app
deletes the file once the agent's process is gone).

```json
{
  "version": 1,
  "agent": "claude-code",
  "session_id": "3f1c...",
  "state": "working",
  "action": "Editing auth.ts",
  "project": "my-project",
  "model": "claude-opus-5-5",
  "cwd": "C:\\code\\my-project",
  "event": "PreToolUse",
  "session_started_at": "2026-12-03T12:00:00.000Z",
  "turn_started_at": "2026-12-03T12:01:10.000Z",
  "updated_at": "2026-12-03T12:02:14.512Z",
  "prompt_id": "9b2e...",
  "agent_pid": 12345,
  "agent_started_at": "2026-12-03T11:58:02.1234567Z",
  "mode": "Accept edits",
  "turn_tool_calls": 12,
  "turn_files": ["C:\\code\\my-project\\src\\auth.ts"]
}
```

| Field | Meaning |
|---|---|
| `version` | Format version. Bumped if fields change meaning. |
| `agent` | Which agent: `claude-code`, `codex` or `antigravity`. Files from before 1.2.0 lack it; the app reads those as Claude Code's. |
| `state` | `working`, `needs_you` or `idle`. |
| `action` | Display text, one line, at most 120 characters. The widget cuts it to fit; the hover panel shows up to two lines. |
| `project` | Folder name of the project (not the full path). |
| `model` | Model id, e.g. `claude-opus-5-5` or `gpt-6.3-astra`, as the agent reports it. `""` until known. The app shortens it to `Opus 5.5` / `GPT-6.3 Astra`. |
| `cwd` | Full working directory (at most 1024 characters). Stays on this machine; for the app's own use. |
| `event` | Last hook event, for debugging. |
| `session_started_at` | When this file was first written. UTC, ISO 8601. |
| `turn_started_at` | When the current prompt was sent. The app shows elapsed time from here. |
| `updated_at` | When the file was last written. |
| `needs_you_since` | Only while `state` is `needs_you`: when it started waiting for you. Kept while it goes on waiting (the permission `Notification` comes ~6 s after `PermissionRequest`). The app shows the waiting time from here. |
| `prompt_id` | The agent's id for the prompt being worked on (Claude Code's `prompt_id`, Codex's `turn_id`). Left out until an event has one. |
| `agent_pid` | Process id of the agent running this session (`claude.exe`, `codex.exe`, `agy.exe`...). Left out if the hook couldn't find it. Called `claude_pid` before 1.2.0; the hook carries an old value over, and the app reads either name. |
| `agent_started_at` | That process's exact start time (UTC, 100 ns precision), since Windows reuses ids. Was `claude_started_at`. |
| `agent_start_ticks`, `agent_boot_id` | Linux only: that process's start in clock ticks after boot (field 22 of `/proc/<pid>/stat`) and the boot's id (`/proc/sys/kernel/random/boot_id`). On Linux `agent_started_at` is worked out from the boot time, which moves when the clock is stepped, so the app compares these instead when a file has them. |
| `mode` | The permission mode as display text (`Accept edits`, `Plan mode`, `Bypass permissions`, `Don't ask`, `Auto mode`; a new mode by its own name), `""` for the default mode or when not known. From `permission_mode`, which most events carry; an event without it keeps the last value. |
| `turn_tool_calls` | Tool calls this turn: +1 on every `PreToolUse`, 0 on a new turn, kept by a mid-turn message and after the turn ends. |
| `turn_files` | The distinct files edited this turn (`Edit`, `MultiEdit`, `Write`, `NotebookEdit`; Codex's `apply_patch`, every file it names, relative paths made full from `cwd`; Antigravity's `edit_file`, `replace_file_content`, `multi_replace_file_content`, `write_file`, `write_to_file`, by their `Path`; paths compared ignoring case and slash style), at most 200, each at most its last 500 characters. Reset like `turn_tool_calls`. The app shows the count, and the file names (not the folders) after `Done` / `Stopped`. |

`mode`, `turn_tool_calls` and `turn_files` were added in AgentLine 1.1.0, `agent` and the
`agent_pid` names in 1.2.0 (format version still 1); files from older hooks lack them, and
the app then leaves those stats out.

### How the hook finds the agent's process

Claude Code runs hooks through a shell, so the hook walks up its parent processes to the
first `claude.exe` (native install) or `node.exe` (npm install) and records its id and start
time. It looks again on every event, since a resumed session runs in a new process, and
keeps the last values if the lookup fails.

**Codex** (0.177 and later) runs hooks in one shared background process, the app-server
daemon (`codex.exe` under `~\.codex\packages\app-server-daemon\`), not in the `codex.exe`
in your terminal. The daemon outlives every terminal and has no window, so recording it
would break click-to-focus and clearing a closed session (seen live). Codex tells hooks
nothing about which terminal a session is in, so the hook finds it by elimination:

1. The nearest `codex.exe` above the hook, if it isn't the daemon (a Codex that runs hooks
   itself).
2. Else the session keeps the terminal it already has, while that is still running.
3. Else it takes a running Codex terminal (`codex.exe`, not the daemon) that no other Codex
   state file has claimed. The terminal that started the daemon counts too: the first Codex
   of the day starts it as its own child, so that terminal sits above the hook (seen live;
   before this was handled, such a session got no terminal at all).
4. With several to choose from, or none free (a second session in the same terminal, e.g.
   `/new`), the one started last before the session began.

With one Codex terminal open this is always right. With two or more started at about the
same time, a session can get the other one, and then clicking it brings up the wrong
window. If no Codex terminal is running, a stored daemon id is cleared.

Checked live (Codex CLI 0.177, npm install, Windows Terminal): two Codex windows each got
their own terminal process, clicking each session brought up its own window, and closing a
window with X removed its session within seconds. Not yet tried: `codex resume`, Codex in VS
Code or its desktop app, and a standalone (non-npm) install, whose process layout may differ.

**Antigravity's CLI** runs hooks through `cmd.exe`, straight from `agy.exe` (seen live,
agy 1.6.4: `WindowsTerminal > pwsh > agy.exe > cmd.exe > hook`, and in herdr-app
`herdr-core > agy.exe > cmd.exe > hook`), so the hook takes the nearest `agy.exe` (`agy` on
Linux), as for Claude Code.

All of this only asks Windows for the process list, start times and exe paths; it reads
nothing from inside any process.

### Events and what they set (Claude Code)

| Event | `state` | `action` |
|---|---|---|
| `SessionStart` | `idle` for a new file, else unchanged | `Ready` for a new file, else unchanged. Sets `model` when the event has one |
| `UserPromptSubmit` | `working` | `Thinking` (restarts `turn_started_at`). Nothing changes for a mid-turn message, see below |
| `PreToolUse` | `working` | Tool summary, e.g. `Editing auth.ts`, `Run unit tests`, `Searching for TODO` |
| `PreToolUse` (AskUserQuestion) | `needs_you` | `Has a question` |
| `PreToolUse` (ExitPlanMode) | `needs_you` | `Plan ready for review` |
| `PermissionRequest` | `needs_you` | `Needs permission` (as the prompt appears) |
| `Notification` (`permission_prompt`) | `needs_you` | `Needs permission` (backup; arrives ~6 s after the prompt) |
| `Notification` (`elicitation_dialog`, `elicitation_url_dialog`, `agent_needs_input`) | `needs_you` | `Needs your input` |
| `Notification` (anything else, e.g. `idle_prompt`, `auth_success`) | unchanged | unchanged |
| `Stop` | `idle` | `Done` |
| `StopFailure` (the turn ended on an API error; fires instead of `Stop`) | `needs_you` | `API error: ` + Claude Code's error text (`last_assistant_message`, first line), e.g. `API error: Connection lost mid-response.`; without one, a short text for `error` (`rate limit reached`, `server overloaded`, ...) |
| `Interrupt` (Claude Code 2.1.335+: Esc, or a denied permission prompt; `reason` `stop` or `permission_denied`) | `idle` | `Stopped` |
| `PostModelSwitch` | `idle` for a new file, else unchanged | `Ready` for a new file, else unchanged. Sets `model` from `to_model` |
| `SessionEnd` | file deleted (with reason `clear`, the model is kept for the next `SessionStart`, see below) | |

The app relies on `Ready` being written only for a new file: `idle` + `Ready` means the session
has not been prompted yet (e.g. tabs VS Code restores at startup). Such sessions are listed last
and left out of the widget's `+N`. No other event may set the action `Ready`.

For shell commands the action is Claude's own description of the command when it
gives one, otherwise `Running <first line of the command>`.

Passwords, tokens and keys in any action are replaced by `***` before it is written
(`HideSecrets`): values after names like `password`, `token` or `Authorization:`, logins in web
addresses, and well-known key shapes (`ghp_...`, `sk-...`). It hides too much rather than too
little, but can't know every secret.

### Events and what they set (Codex)

Codex sends snake_case JSON much like Claude Code's: `session_id`, `cwd`, `hook_event_name`,
`model` (on every event but `SessionEnd`), `turn_id` and `permission_mode` (same values as
Claude Code's) on turn events. Checked live with Codex CLI 0.177.

| Event | `state` | `action` |
|---|---|---|
| `SessionStart` | `idle` for a new file, else unchanged | `Ready` for a new file, else unchanged |
| `UserPromptSubmit` | `working` | `Thinking` (new turn). A message sent mid-turn carries the running `turn_id` and changes nothing, as for Claude Code |
| `PreToolUse` | `working` | Tool summary: `Running <command>` for `Bash`; for `apply_patch`, `Editing app.py`, `Writing notes.txt` (a new file), `Deleting old.txt` or `Editing 3 files` |
| `PermissionRequest` | `needs_you` | `Needs permission` |
| `PostToolUse` | `working`, only right after a `PermissionRequest` (the approved tool has finished); otherwise unchanged | That tool's summary |
| `PreModelRequest` | `working`, only right after a failed model call (Codex is retrying) or a `PermissionRequest` (the request was settled; not for background compaction or a sub-agent); otherwise unchanged | `Thinking` |
| `PostModelRequest` (`status` `failed`) | `needs_you` | `API error: ` + Codex's `error` text, or `API error` |
| `PostModelRequest` (other) | unchanged | unchanged |
| `Stop` | `idle` | `Done` |
| `Interrupt` (Esc, or a denied permission prompt) | `idle` | `Stopped` |
| `SessionEnd` | file deleted | |

What differs from Claude Code:

- **No `Ready` while Codex waits for its first prompt.** Codex fires `SessionStart` only
  together with the first prompt (0.8-1.5 s before `UserPromptSubmit`, seen in every live
  session), not when the terminal opens. So a freshly opened Codex shows nothing in the widget
  until you send it something; `Ready` is only ever seen for that moment.
- **Approval ends the wait a little later.** Codex fires nothing on approval, and nothing at
  all while a prompt waits for you (seen live, 0.180). The next event is either `PostToolUse`
  once the approved tool is done, or, for a command that runs longer than ~10 s, a
  `PreModelRequest` while it still runs (Codex checks in with the model). Either ends the wait
  (Claude Code: the next tool call).
- **Codex's own reviewer.** With `approvals_reviewer = auto_review` a model reviews the request
  instead of you, but `PermissionRequest` still fires first and says nothing about who decides
  (no field, no environment variable; the reviewer fires no hooks). So the session shows
  `needs_you` for the review, ~5-10 s, until `PostToolUse` (approved) or the next
  `PreModelRequest` (rejected: no tool runs).
- **`PostModelRequest` never clears a wait**: it can arrive just before a `PermissionRequest`
  (only a failed one counts, as an API error).
- **The model** comes with every event; `/model` fires nothing, so a new model shows from the
  next event on.
- **A sandbox-blocked tool** gets `PreToolUse` and no `PostToolUse`; the next model request
  follows. It counts as a tool call.
- **A failed model call** (checked live with an unsupported model name): `PostModelRequest`
  with `status` `failed`, `attempt_number` 1 and `error` as plain text ("The '...' model is not
  supported when using Codex with a ChatGPT account."), and no `Stop` after it. So the
  session shows `needs_you` `API error: ...` until the next prompt. Whether a call that Codex
  retries by itself fires `failed` for each attempt is not confirmed; if so, the session shows
  the error briefly, then the retry's `PreModelRequest` sets it back to working.

### Events and what they set (Antigravity)

Antigravity's hooks live in `~/.gemini/config/hooks.json`, in a format of its own: top-level
keys are named groups, each with event arrays. It runs hook commands with `cmd.exe` on
Windows, has no per-hook trust prompt, and loads only six events: `SessionStart`,
`PreToolUse`, `PostToolUse`, `PreInvocation`, `PostInvocation` and `Stop` (a group with
others is skipped without a word). The hook uses all but `PostInvocation`. Payloads are
camelCase: `conversationId`, `rootConversationId`, `cwd`, `workspacePaths`, `modelName` (on
every event), `hookEventName` (the hook takes the event from its own `--event` first), the
tool in `toolCall` {`name`, `args`}. Checked live with agy 1.6.4 (2026-12-25); the
Antigravity app and IDE are untested.

It wants valid JSON on stdout from every hook, so this hook prints `{"decision":"allow"}`
for `PreToolUse` (no opinion: Antigravity's own permission rules and prompts still apply) and
`{}` for the rest, before it even reads the event. Builds up to agy 1.5.24 blocked the tool
when a `PreToolUse` hook printed nothing or `{}`.

| Event | `state` | `action` |
|---|---|---|
| `SessionStart` | `idle` for a new file, else unchanged | `Ready`. Fires only for a new conversation, with its first prompt. Also deletes the files of other conversations of the same `agy.exe` (see below) |
| `PreInvocation`, `invocationNum` 0 | `working` | `Thinking`, a new turn. Except right after a `Stop` that wasn't final (a subagent was running) while the subagent was heard from in the last 10 s: then the same turn goes on |
| `PreInvocation`, later calls | unchanged | unchanged |
| `PreToolUse` | `working` | `Reading x` (`read_file`, `view_file`), `Editing x` (`edit_file`, `replace_file_content`, `multi_replace_file_content`), `Writing x` (`write_file`, `write_to_file`), the model's `toolSummary` for `run_command` (else `Running <CommandLine>`), `Agent: <Role>` (`invoke_subagent`), `Agent reporting back` (`send_message`), `Using the browser` (`browser_*`), else the `toolSummary` or `Using <tool>` |
| `PreToolUse` `ask_question` | `needs_you` | `Has a question` |
| `PostToolUse` | `working`, only after `Has a question` (answered); otherwise unchanged | `Thinking` |
| `Stop`, `fullyIdle` false or `continuationActive` | unchanged | unchanged (a subagent or continuation still runs) |
| A subagent's final `Stop`, right after such a `Stop` of the session | `idle` | `Done` (`event` `SubagentStop`) |
| A subagent's final `Stop` while the session works | unchanged | unchanged (`event` `SubagentDone`: the session's next `Stop` counts as final) |
| `Stop`, `terminationReason` `ERROR` | `needs_you` | `API error: ` + its `error` text without URLs, or `API error` (seen live: `request failed: Post: Bad Gateway`) |
| `Stop`, `MAX_INVOCATIONS` / `MAX_FORCED_INVOCATIONS` | `needs_you` | `Stopped: step limit reached` |
| `Stop`, `MAX_TOKEN_BUDGET_EXCEEDED` | `needs_you` | `Stopped: token budget reached` |
| `Stop`, `USER_CANCELED` | `idle` | `Stopped` (documented; not seen live) |
| `Stop`, other (`NO_TOOL_CALL`...) | `idle` | `Done` |

What differs (all seen live):

- **No permission event.** `PreToolUse` fires before the prompt and nothing while it waits,
  so an approval wait shows as working (`Running ...`) until it goes quiet. Approving fires
  `PostToolUse` when the tool is done; denying fires nothing.
- **Esc fires nothing**, at a prompt, while the model thinks or while a command runs (no
  `Stop`, despite the docs), and neither does killing a subagent in `/agents`. The file stays
  `working` until the next prompt's `PreInvocation` 0, as with Esc in Claude Code before 2.1.335.
- **No session end.** `/exit` fires nothing (the app clears the file once `agy.exe` has
  gone), nor does `/new` (or `/clear`), which starts a new conversation in the same `agy.exe`.
  As one `agy.exe` runs one conversation at a time, a `SessionStart` deletes the other
  Antigravity files that name the same process (pid and start time).
- **Resume** (`agy -c`) keeps the `conversationId` and fires no `SessionStart`: any event
  creates the file.
- **Subagents** are conversations of their own whose `rootConversationId` names the
  session's. Their `PreToolUse`/`PostToolUse` go to the session's file (never creating it),
  without changing its model or last `event`; their other events are ignored, except a
subagent's final `Stop` (below). While one runs,
  the session's `Stop` has `fullyIdle` false; once it reports back (`send_message`), the
  session calls the model again from `invocationNum` 0 for the same prompt. Its last `Stop`
  can also come with `fullyIdle` false while the subagent finishes, and then the subagent's
  final `Stop` is the turn's last event (seen live): that one ends the turn. A `PreInvocation`
  0 of the session within 2 s after it goes on with the same turn (the subagent stopped just
  before the session went on). It can also go the other way: Antigravity works out
  `fullyIdle` as each hook runs, so when the subagent's `Stop` comes just before the
  session's, the session's `Stop` can still say `fullyIdle` false to AgentLine's hook (and
  true to a hook run a moment later; seen live). So a subagent's final `Stop` while the
  session works is recorded (`event` `SubagentDone`), and the session's next `Stop` counts as
  final unless the session did something else in between. A subagent killed in `/agents`
  leaves the session at its not-final `Stop`; the session's `PreInvocation` 0 counts as the
  same turn only within 10 s of the file's last update (a report back comes ~0.5 s before
  it), so the user's next prompt starts a new turn (seen live, agy 1.6.4).
- **`/model`** fires nothing; the next event's `modelName` has the new model.
- No `mode` (the payload has no permission mode) and no `prompt_id`.

### Where the model comes from

This is about Claude Code: Codex sends the model with every event, and Antigravity with every
event of the session (`modelName`). In Claude Code no hook carries the model except two: `SessionStart` has `model` (Claude Code can
leave it out, for example after `/clear`, which is handled below), and `PostModelSwitch` (Claude Code
2.1.251 or later) has `to_model` after `/model`, an automatic fallback, opusplan
switching, or a resume. Every other event keeps the last value. The hook never
reads the transcript to find it. A session that was already running when the hooks
were installed has no model until it is restarted or you run `/model`.

`/clear` ends the session and starts a new one (new `session_id`) in the same Claude Code
process, and that `SessionStart` has no `model`. So on `SessionEnd` with `reason` `clear`
the hook writes the model to `clear-<agent_pid>.model` in the state folder (line 1 the
process's `agent_started_at`, line 2 the model), and the new session's `SessionStart`
takes it only when it runs in that same process (same pid and start time), then deletes the
file. On Linux line 1 is `ticks:<agent_start_ticks>:<agent_boot_id>` when those are known. The app reads only `*.json`, so it never sees these files.

The VS Code extension runs Claude Code in SDK mode (`--input-format stream-json`),
and there `SessionStart` never has `model` and no `PostModelSwitch` fires for the
default model (checked live). So a VS Code session shows no model until you pick one in
its model picker or run `/model`; that does fire `PostModelSwitch` (checked live).
Reading `"model"` from settings.json as a fallback was considered and left out: it is only
an alias like `opus`, and is wrong whenever the extension's picker chose another model.

### Messages sent mid-turn

`UserPromptSubmit` also fires for a message you send while Claude is still working, and
for a background agent's report arriving mid-turn. Those join the running turn: the event
carries the same `prompt_id` as the turn's other events (checked live), while a new prompt
gets a new one. So when the file says `working` or `needs_you` and the event's `prompt_id`
matches the stored one, the hook leaves the file alone and the elapsed time keeps counting
from the first prompt, as Claude Code's own timer does. After Esc the file still says
`working`, but the next prompt has a new id, so it starts a new turn.

### Notes for the app

- If the agent crashes or its terminal is closed with X, `SessionEnd` may never fire
  and the file stays. `agent_pid` and `agent_started_at` tell the app whether the
  process is still running.
- **A turn that ends on an API error** (connection lost, rate limit, overloaded) fires
  `StopFailure` instead of `Stop`. The file says `needs_you` with the error, since the user
  has to resend. A prompt after it always starts a new turn, even with the same `prompt_id`.
  Before this hook was added (2026-12-10, seen live) such a file stayed `working` until quiet.
  Checked live with Claude Code 2.1.340: a headless run that failed on sign-in fired
  `StopFailure` and the file read `needs_you`, `API error: Failed to authenticate: ...`.
- **Esc and a denied permission prompt fire `Interrupt` only from Claude Code 2.1.335 on**
  (`Stop` doesn't run for an interrupted turn). With an older Claude Code, or a hook setup
  from before AgentLine added `Interrupt` (the installer adds it on update), no hook fires then: the file
  keeps its last state, `needs_you` or `working`, until your next prompt, and the app shows
  a long-unchanged `working` or `needs_you` as quiet. An older Claude Code drops the
  `Interrupt` entry with a warning and keeps the rest of settings.json (read in 2.1.334's
  own code: `Unknown hook event "Interrupt" was ignored`).
  Checked live with Claude Code 2.1.358 (2026-12-26): "No" at a permission prompt and Esc at
  the prompt fired `Interrupt` with `source` `user`, `reason` `permission_denied`, `via`
  `terminal`; Esc while a command ran or while Claude wrote fired it with `reason` `stop`.
  "No, and tell Claude what to do differently" (Tab on No) doesn't end the turn: no
  `Interrupt`, Claude goes on at once with its next tool call or `Stop`.
- **The hover panel's counts are approximate.** A tool call counts at `PreToolUse`, before any
  permission prompt, so a denied call still counts. Files changed
  by a shell command (`sed`, a script, a build) aren't in `turn_files`: only the editing tools'
  own file paths are. Hooks carry no token or cost figures, so the panel has none.
- **After you approve a permission prompt** in Claude Code, the state stays `needs_you` while
  that tool runs, until the next tool call or `Stop` (Codex: until the tool finishes;
  Antigravity has no permission event). No hook fires on approval (checked against the
  hooks docs for Claude Code 2.1.358). `PostToolUse` would only help after the tool has
  finished, so it isn't used. Watching for new child processes of `agent_pid` was considered
  and dropped: hook commands, the status line, the search server and MCP servers start
  children too, and Edit, Write, MCP and subagent calls start none.

What the app does with this today: a file whose agent process is gone (no process
with that id, or one with a different start time) is deleted. The widget is shown only while
at least one session remains. A `working` or `needs_you` file with no update for
10 minutes (the default; a setting) is shown grey ("12m ago" on the widget, "no update for 12m"
in the hover panel), and a file with no update for 24 hours is ignored (the only limit for files
without `agent_pid`, which are deleted after a week). A file whose `updated_at` is in the future
(a clock that was stepped back) is shown grey with "time unknown". Apart from deleting dead or
abandoned sessions' files, the app never changes state files.

Its Windows notifications rely on two things here: a wait starts when `state` becomes
`needs_you` or `needs_you_since` changes, and a turn has finished when the state goes from
`working`/`needs_you` to `idle` with the action `Done` (only a `Stop` writes that, a
subagent's final `Stop` in Antigravity included; `Interrupt` in Claude Code and Codex, and
Antigravity's `USER_CANCELED`, write `Stopped`, which sends nothing). While sessions from more than one agent
are open, a notification starts with the agent's name.

## Privacy

The hook never reads the transcript, credentials or any file outside the state folder.
It never stores the prompt text, and it makes no network calls. Antigravity's payload carries
the prompt (`lastUserInput`), a subagent's instructions, an answered question (`result`) and
transcript paths: none of them is read into a state file. Commands and file names
appear in `action` only as a short one-line summary, with recognised secrets hidden; `cwd` and `turn_files` hold full paths,
which stay in the state folder on this machine (the app shows the folder, the count, and the
file names without their folders after `Done` / `Stopped`).
