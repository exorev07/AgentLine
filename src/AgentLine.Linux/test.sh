#!/usr/bin/env bash
# Tests for AgentLine on Linux (src/AgentLine.Linux):
#   - hook setup (--install-hooks / --remove-hooks) against temporary HOME folders holding other
#     tools' settings and hooks: backups, other hooks kept, invalid JSON left alone, a second
#     run changes nothing, and the command strings work through sh -c and a shell-style split;
#   - status --json against made-up state files;
#   - ProcessCheck against the agent_started_at the hook itself writes.
# Every run of the app gets a temporary HOME, so the real ~/.claude, ~/.codex and state folder
# are never touched.
#
#   src/AgentLine.Linux/test.sh                build the app and the hook, then test
#   SKIP_BUILD=1 src/AgentLine.Linux/test.sh   use the last builds
#   DOTNET=/path/to/dotnet ...                 a dotnet that isn't on PATH
#
# Needs bash and python3; the build needs the .NET 10 SDK (and clang or gcc for the hook).

set -u
here=$(cd "$(dirname "$0")" && pwd)
root=$(cd "$here/../.." && pwd)
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 AVALONIA_TELEMETRY_OPTOUT=1
dotnet=${DOTNET:-dotnet}
# The app is built framework-dependent: it needs to find the runtime, also a user-local one.
if [ -z "${DOTNET_ROOT:-}" ] && command -v "$dotnet" > /dev/null 2>&1; then
    export DOTNET_ROOT=$(dirname "$(readlink -f "$(command -v "$dotnet")")")
fi

app_bin=$here/bin/out/agentline
hook=$root/hooks/linux/bin/agentline-hook
if [ -z "${SKIP_BUILD:-}" ]; then
    "$dotnet" build "$here/AgentLine.Linux.csproj" -c Release -o "$here/bin/out" || { echo 'App build failed.'; exit 1; }
    case $(uname -m) in x86_64) rid=linux-x64 ;; aarch64 | arm64) rid=linux-arm64 ;; *) rid=unknown ;; esac
    linker=()
    if ! command -v clang > /dev/null 2>&1 && command -v gcc > /dev/null 2>&1; then
        linker=(-p:CppCompilerAndLinker=gcc)
    fi
    "$dotnet" publish "$root/hooks/linux/agentline-hook.csproj" -c Release -r "$rid" \
        ${linker[@]+"${linker[@]}"} -o "$root/hooks/linux/bin" || { echo 'Hook build failed.'; exit 1; }
fi
[ -x "$app_bin" ] || { echo "No app at $app_bin (build it first)."; exit 1; }
[ -x "$hook" ] || { echo "No hook at $hook (run hooks/linux/test-hook.sh first)."; exit 1; }

tmp=$(mktemp -d "${TMPDIR:-/tmp}/agentline-app-test-XXXXXX")
trap 'rm -rf "$tmp"' EXIT
failures=0

pass() { echo "  ok    $1"; }
fail() { failures=$((failures + 1)); echo "  FAIL  $1"; }
check() {
    local name=$1
    shift
    if "$@"; then pass "$name"; else fail "$name"; fi
}
eq() { [ "$1" = "$2" ]; }
ne() { [ "$1" != "$2" ]; }
has_text() { case "$1" in *"$2"*) return 0 ;; esac; return 1; }
is_between() { [ "$1" -ge "$2" ] && [ "$1" -le "$3" ]; }

# xfconf-query and the panel are stand-ins from here on: a real panel is never changed, and
# isn't counted as running (the stand-in panel has a name of its own).
mkdir -p "$tmp/bin" "$tmp/panel-plugins"
ln -s "$here/test-xfconf-query.py" "$tmp/bin/xfconf-query"
ln -s "$here/test-panel.sh" "$tmp/bin/al-test-panel"
touch "$tmp/panel-plugins/libgenmon.so"
export PATH="$tmp/bin:$PATH" FAKE_XFCONF="$tmp/xfconf.json" AGENTLINE_PANEL_PLUGINS="$tmp/panel-plugins" \
    AGENTLINE_PANEL_PROGRAM=al-test-panel FAKE_PANEL_LOG="$tmp/panel.log" FAKE_PANEL_PIDS="$tmp/panel.pids"

# Runs the app with HOME set to $home, which must be inside this test's temporary folder.
app() {
    case "$home" in "$tmp"/*) ;; *) echo "refusing to run with HOME=$home"; exit 1 ;; esac
    # Every XDG folder from the temporary HOME (CI runners set XDG_CONFIG_HOME and the like).
    env -u XDG_DATA_HOME -u XDG_CONFIG_HOME -u XDG_CACHE_HOME -u CODEX_HOME -u CLAUDE_CONFIG_DIR HOME="$home" \
        AGENTLINE_STATE_DIR="${app_state:-$home/.local/share/AgentLine/state}" "$app_bin" "$@"
}

# py FILE EXPR: a Python expression on the JSON in FILE (as j), printed (JSON for non-text).
py() {
    PYTHONIOENCODING=utf-8 python3 -c '
import json, os, sys
j = json.load(open(sys.argv[1], encoding="utf-8"))
v = eval(sys.argv[2])
print(v if isinstance(v, str) else json.dumps(v, ensure_ascii=False))' "$1" "$2"
}
is_true() { [ "$(py "$1" "$2")" = true ]; }
count() { find "$1" -maxdepth 1 -name "$2" | wc -l; }

claude_events='["SessionStart","UserPromptSubmit","PreToolUse","PermissionRequest","Notification","Stop","StopFailure","Interrupt","PostModelSwitch","SessionEnd"]'
codex_events='["SessionStart","UserPromptSubmit","PreToolUse","PermissionRequest","PostToolUse","PreModelRequest","PostModelRequest","Stop","Interrupt","SessionEnd"]'

echo 'AgentLine on Linux: hook setup'

# ---- A HOME with other tools' settings and hooks in both files.
home="$tmp/home one"
mkdir -p "$home/.claude" "$home/.codex"
cat > "$home/.claude/settings.json" << 'EOF'
{
  "model": "opus",
  "permissions": { "allow": ["Bash(ls)"] },
  "hooks": {
    "PreToolUse": [ { "matcher": "Bash", "hooks": [ { "type": "command", "command": "/opt/guard/check-bash", "timeout": 5 } ] } ],
    "Stop": [ { "hooks": [ { "type": "command", "command": "notify-send done" } ] } ],
    "SubagentStop": [ { "hooks": [ { "type": "command", "command": "echo sub" } ] } ]
  }
}
EOF
cat > "$home/.codex/hooks.json" << 'EOF'
{"hooks":{"PreToolUse":[{"matcher":"^Bash$","hooks":[{"type":"command","command":"/usr/local/bin/codex-audit"}]}],"Stop":[{"hooks":[{"type":"command","command":"say done"}]}]}}
EOF
cp "$home/.claude/settings.json" "$tmp/claude-original.json"
cp "$home/.codex/hooks.json" "$tmp/codex-original.json"
settings=$home/.claude/settings.json
codex=$home/.codex/hooks.json
want_claude="'$home/.local/share/AgentLine/agentline-hook'"
want_codex="$want_claude --agent codex"

app --install-hooks 2> /dev/null
check 'install: exit code 0' eq $? 0
check 'install: Claude Code settings backed up first' eq "$(count "$home/.claude" 'settings.json.agentline-backup-*')" 1
check 'install: the backup is the original' cmp -s "$tmp/claude-original.json" "$home"/.claude/settings.json.agentline-backup-*
check 'install: Codex hooks backed up first' eq "$(count "$home/.codex" 'hooks.json.agentline-backup-*')" 1
check 'install: other settings kept' is_true "$settings" 'j["model"] == "opus" and j["permissions"] == {"allow": ["Bash(ls)"]}'
check 'install: other Claude Code hooks kept, first in their event' is_true "$settings" \
    'j["hooks"]["PreToolUse"][0]["hooks"][0]["command"] == "/opt/guard/check-bash" and j["hooks"]["Stop"][0]["hooks"][0]["command"] == "notify-send done" and j["hooks"]["SubagentStop"] == [{"hooks": [{"type": "command", "command": "echo sub"}]}]'
# The expected command goes in through the environment: it is full of quotes.
export WANT_CLAUDE=$want_claude WANT_CODEX=$want_codex
check 'install: one Claude Code entry per event, exact command, timeout 10' is_true "$settings" \
    "all([h for g in j['hooks'][e] for h in g['hooks'] if 'agentline-hook' in h['command']] == [{'type': 'command', 'command': os.environ['WANT_CLAUDE'], 'timeout': 10}] for e in $claude_events)"
check 'install: Claude Code tool events match every tool (*)' is_true "$settings" \
    '[g.get("matcher") for g in j["hooks"]["PreToolUse"]] == ["Bash", "*"] and [g.get("matcher") for g in j["hooks"]["PermissionRequest"]] == ["*"]'
check 'install: other Codex hooks kept' is_true "$codex" \
    'j["hooks"]["PreToolUse"][0]["hooks"][0]["command"] == "/usr/local/bin/codex-audit" and j["hooks"]["Stop"][0]["hooks"][0]["command"] == "say done"'
check 'install: one Codex entry per event, exact command' is_true "$codex" \
    "all([h['command'] for g in j['hooks'][e] for h in g['hooks'] if 'agentline-hook' in h['command']] == [os.environ['WANT_CODEX']] for e in $codex_events)"
check 'install: Codex timeouts (3 s for SessionEnd and Interrupt) and matchers (.*)' is_true "$codex" \
    '[h["timeout"] for e in ("SessionEnd", "Interrupt", "Stop") for g in j["hooks"][e] for h in g["hooks"] if "agentline-hook" in h["command"]] == [3, 3, 10] and [g.get("matcher") for g in j["hooks"]["PostToolUse"]] == [".*"]'

cp "$settings" "$tmp/claude-installed.json"
cp "$codex" "$tmp/codex-installed.json"
sleep 1.1   # backups are named by the second
app --install-hooks 2> /dev/null
check 'second install: exit code 0' eq $? 0
check 'second install: Claude Code settings unchanged' cmp -s "$tmp/claude-installed.json" "$settings"
check 'second install: Codex hooks unchanged' cmp -s "$tmp/codex-installed.json" "$codex"
check 'second install: no new backups' eq "$(count "$home/.claude" '*.agentline-backup-*')$(count "$home/.codex" '*.agentline-backup-*')" 11

app --remove-hooks
check 'remove: exit code 0' eq $? 0
check 'remove: Claude Code settings back to the original (as JSON)' is_true "$settings" "j == json.load(open('$tmp/claude-original.json'))"
check 'remove: Codex hooks back to the original (as JSON)' is_true "$codex" "j == json.load(open('$tmp/codex-original.json'))"
check 'remove: backed up first' eq "$(count "$home/.claude" '*.agentline-backup-*')" 2
cp "$settings" "$tmp/claude-removed.json"
sleep 1.1
app --remove-hooks
check 'second remove: nothing changes, no new backup' eq "$(cmp -s "$tmp/claude-removed.json" "$settings" && echo same)$(count "$home/.claude" '*.agentline-backup-*')" same2

# ---- A settings file that isn't valid JSON is never touched; Codex's still gets done.
home="$tmp/home two"
mkdir -p "$home/.claude" "$home/.codex"
printf '{ "hooks": { "Stop": [ ' > "$home/.claude/settings.json"
cp "$home/.claude/settings.json" "$tmp/broken.json"
printf '{"theme":"dark"}' > "$home/.codex/hooks.json"
app --install-hooks 2> /dev/null
check 'invalid JSON: exit code 1' eq $? 1
check 'invalid JSON: file left byte for byte' cmp -s "$tmp/broken.json" "$home/.claude/settings.json"
check 'invalid JSON: no backup of it' eq "$(count "$home/.claude" '*.agentline-backup-*')" 0
check 'invalid JSON: the reason is in error.log' grep -q 'Claude Code hooks' "$home/.local/share/AgentLine/error.log"
log=$home/.local/share/AgentLine/error.log
check 'error.log: only the user can read it' eq "$(stat -c %a "$log")" 600
# One an older version left open to others, and big enough to be set aside: both end up private.
head -c 110000 /dev/zero | tr '\0' x > "$log"
chmod 644 "$log"
app --install-hooks 2> /dev/null
check 'error.log: an open one is closed, also when set aside' eq "$(stat -c %a "$log" "${log%.log}.old.log" | xargs)" '600 600'
check 'invalid JSON: the other agent is still set up' is_true "$home/.codex/hooks.json" 'j["theme"] == "dark" and len(j["hooks"]) == 10'
printf '{"hooks": ["not", "an", "object"]}' > "$home/.claude/settings.json"
cp "$home/.claude/settings.json" "$tmp/odd.json"
app --install-hooks 2> /dev/null
check '"hooks" not an object: exit 1, left untouched' eq "$?$(cmp -s "$tmp/odd.json" "$home/.claude/settings.json" && echo same)" 1same

# ---- Codex not installed: its folder isn't created. A missing settings file is created.
home="$tmp/home three"
mkdir -p "$home/.claude"
app --install-hooks 2> /dev/null
check 'no Codex: exit code 0' eq $? 0
check 'no Codex: ~/.codex not created' test ! -e "$home/.codex"
check 'no Antigravity: ~/.gemini not created' test ! -e "$home/.gemini"
check 'no settings.json yet: created with the entries, nothing to back up' \
    eq "$(py "$home/.claude/settings.json" 'len(j["hooks"])')$(count "$home/.claude" '*.agentline-backup-*')" 100
app --remove-hooks
check 'remove from a file holding only ours: no "hooks" left' is_true "$home/.claude/settings.json" '"hooks" not in j'

# ---- CODEX_HOME names Codex's folder.
home="$tmp/home four"
mkdir -p "$home/.claude" "$home/codex-elsewhere"
env -u XDG_DATA_HOME -u AGENTLINE_STATE_DIR HOME="$home" CODEX_HOME="$home/codex-elsewhere" "$app_bin" --install-hooks 2> /dev/null
check 'CODEX_HOME: hooks.json written there' is_true "$home/codex-elsewhere/hooks.json" 'len(j["hooks"]) == 10'
check 'CODEX_HOME: ~/.codex not created' test ! -e "$home/.codex"

# ---- A settings file only its owner may read (it can hold API keys) stays that way: the new
# file and its backup keep the original's mode exactly. A leftover temporary file from an
# earlier run (with a wider mode) isn't reused.
home="$tmp/home private"
mkdir -p "$home/.claude" "$home/.codex"
printf '{"env":{"SOME_API_KEY":"secret"}}\n' > "$home/.claude/settings.json"
chmod 600 "$home/.claude/settings.json"
printf '{}\n' > "$home/.codex/hooks.json"
chmod 640 "$home/.codex/hooks.json"
printf 'stale' > "$home/.claude/settings.json.agentline-tmp"
chmod 644 "$home/.claude/settings.json.agentline-tmp"
app --install-hooks 2> /dev/null
check 'private settings: install exit code 0' eq $? 0
check 'private settings: still 600 after install' eq "$(stat -c %a "$home/.claude/settings.json")" 600
check 'private settings: the backup is 600 too' eq "$(stat -c %a "$home"/.claude/settings.json.agentline-backup-*)" 600
check 'private settings: other modes kept exactly (640)' eq "$(stat -c %a "$home/.codex/hooks.json")" 640
check 'private settings: the leftover temporary file is gone' test ! -e "$home/.claude/settings.json.agentline-tmp"
check 'private settings: the entries were added' is_true "$home/.claude/settings.json" 'j["env"] == {"SOME_API_KEY": "secret"} and len(j["hooks"]) == 10'
sleep 1.1
app --remove-hooks
check 'private settings: still 600 after remove' eq "$(stat -c %a "$home/.claude/settings.json")" 600

# ---- Settings files that are symlinks (e.g. into a dotfiles folder): the links stay links and
# keep pointing where they did, the files they point to get the edit, and the backups go next
# to those files.
home="$tmp/home links"
mkdir -p "$home/.claude" "$home/.codex" "$home/dotfiles/claude" "$home/dotfiles/codex"
printf '{"model":"sonnet"}\n' > "$home/dotfiles/claude/settings.json"
ln -s ../dotfiles/claude/settings.json "$home/.claude/settings.json"   # a relative link
printf '{"hooks":{}}\n' > "$home/dotfiles/codex/real-hooks.json"
ln -s real-hooks.json "$home/dotfiles/codex/hooks.json"                # a chain: link -> link -> file
ln -s "$home/dotfiles/codex/hooks.json" "$home/.codex/hooks.json"
app --install-hooks 2> /dev/null
check 'symlink: exit code 0' eq $? 0
check 'symlink: settings.json is still a link, pointing where it did' \
    eq "$(test -L "$home/.claude/settings.json" && readlink "$home/.claude/settings.json")" ../dotfiles/claude/settings.json
check 'symlink: the file it points to got the entries, other settings kept' \
    is_true "$home/dotfiles/claude/settings.json" 'j["model"] == "sonnet" and len(j["hooks"]) == 10'
check 'symlink: the backup is next to that file' eq "$(count "$home/dotfiles/claude" 'settings.json.agentline-backup-*')" 1
check 'symlink: no backup or temp file next to the link' eq "$(count "$home/.claude" '*agentline*')" 0
check 'symlink chain: both links kept' eq "$(readlink "$home/.codex/hooks.json") $(readlink "$home/dotfiles/codex/hooks.json")" \
    "$home/dotfiles/codex/hooks.json real-hooks.json"
check 'symlink chain: the final file edited and backed up next to it' \
    eq "$(py "$home/dotfiles/codex/real-hooks.json" 'len(j["hooks"])') $(count "$home/dotfiles/codex" 'real-hooks.json.agentline-backup-*')" '10 1'
cp "$home/dotfiles/claude/settings.json" "$tmp/linked-installed.json"
app --install-hooks 2> /dev/null
check 'symlink: a second install changes nothing' cmp -s "$tmp/linked-installed.json" "$home/dotfiles/claude/settings.json"
sleep 1.1
app --remove-hooks
check 'symlink: remove keeps the link and edits the file it points to' \
    eq "$(test -L "$home/.claude/settings.json" && py "$home/dotfiles/claude/settings.json" 'j')" '{"model": "sonnet"}'
# A link to a file that doesn't exist yet: the file is created where the link points.
home="$tmp/home dangling"
mkdir -p "$home/.claude" "$home/dotfiles"
ln -s ../dotfiles/new-settings.json "$home/.claude/settings.json"
app --install-hooks 2> /dev/null
check 'dangling symlink: the file it names is created, the link kept' \
    eq "$(test -L "$home/.claude/settings.json" && py "$home/dotfiles/new-settings.json" 'len(j["hooks"])')" 10
# A link loop can't be followed: exit 1, the links left as they are.
home="$tmp/home loop"
mkdir -p "$home/.claude"
ln -s loop.json "$home/.claude/settings.json"
ln -s settings.json "$home/.claude/loop.json"
app --install-hooks 2> /dev/null
check 'symlink loop: exit code 1, links left alone' \
    eq "$? $(readlink "$home/.claude/settings.json") $(readlink "$home/.claude/loop.json") $(count "$home/.claude" '*agentline*')" '1 loop.json settings.json 0'

# ---- The frozen command strings: a path with a space, $, ` and ' stays one exact argument,
# both through /bin/sh -c (Claude Code) and split the way a shell would without running one
# (Codex; Python's shlex splits by the same POSIX rules).
home="$tmp/it's a \$HOME \`x\`"
mkdir -p "$home/.claude" "$home/.codex" "$home/.gemini/antigravity-cli" "$home/.local/share/AgentLine"
app --install-hooks 2> /dev/null
check 'Antigravity installed: its group in ~/.gemini/config/hooks.json' is_true "$home/.gemini/config/hooks.json" \
    'list(j) == ["agentline"] and list(j["agentline"]) == ["SessionStart", "PreInvocation", "PreToolUse", "PostToolUse", "Stop"] and j["agentline"]["PreToolUse"][0]["matcher"] == "*"'
exe="$home/.local/share/AgentLine/agentline-hook"
printf '#!/bin/sh\nprintf "%%s\\n" "$0" "$@" > "%s/ran.txt"\n' "$tmp" > "$exe"
chmod +x "$exe"
claude_cmd=$(py "$home/.claude/settings.json" 'j["hooks"]["Stop"][0]["hooks"][0]["command"]')
codex_cmd=$(py "$home/.codex/hooks.json" 'j["hooks"]["Stop"][0]["hooks"][0]["command"]')
check "command: the path in single quotes, each ' written as '\\''" eq "$claude_cmd" \
    "$(python3 -c 'import sys; print("\x27" + sys.argv[1].replace("\x27", "\x27\\\x27\x27") + "\x27")' "$exe")"
/bin/sh -c "$claude_cmd" < /dev/null
check 'command: /bin/sh -c runs the exact path' eq "$(cat "$tmp/ran.txt")" "$exe"
/bin/sh -c "$codex_cmd" < /dev/null
check 'command: /bin/sh -c passes --agent codex' eq "$(cat "$tmp/ran.txt")" "$(printf '%s\n--agent\ncodex' "$exe")"
agy_cmd=$(py "$home/.gemini/config/hooks.json" 'j["agentline"]["Stop"][0]["command"]')
/bin/sh -c "$agy_cmd" < /dev/null
check 'command: /bin/sh -c passes --agent antigravity --event Stop (Antigravity)' eq "$(cat "$tmp/ran.txt")" "$(printf '%s\n--agent\nantigravity\n--event\nStop' "$exe")"
check 'command: a shell-style split gives the path and --agent codex' eq \
    "$(python3 -c 'import shlex, sys; print(shlex.split(sys.argv[1]) == [sys.argv[2], "--agent", "codex"])' "$codex_cmd" "$exe")" True

echo 'AgentLine on Linux: ProcessCheck'

state=$tmp/state
mkdir -p "$state"
me_comm=$(cat /proc/$$/comm)
printf '{"session_id":"pc1","cwd":"/w","hook_event_name":"UserPromptSubmit","prompt":"hi"}' \
    | AGENTLINE_STATE_DIR=$state AGENTLINE_PROCESS_NAMES=$me_comm "$hook"
hook_started=$(py "$state/pc1.json" 'j["agent_started_at"]')
check 'the hook recorded this shell' eq "$(py "$state/pc1.json" 'j["agent_pid"]')" $$
# The start in clock ticks after boot (field 22 of /proc/<pid>/stat) and the boot's id, which
# the app compares when a file has them: they don't move when the clock is stepped.
my_ticks=$(python3 -c 'import sys; s = open("/proc/%s/stat" % sys.argv[1]).read(); print(s[s.rindex(")") + 2:].split()[19])' $$)
boot=$(cat /proc/sys/kernel/random/boot_id)
check 'the hook recorded the start in clock ticks and the boot id' \
    eq "$(py "$state/pc1.json" 'str(j["agent_start_ticks"]) + " " + j["agent_boot_id"]')" "$my_ticks $boot"
check 'the app reads the same ticks and boot id' eq "$(app process-check $$ --ticks)" "$my_ticks $boot"
check 'ticks and boot id: a live process with them counts as running' eq "$(app process-check $$ --ticks "$my_ticks" "$boot")" running
check 'ticks and boot id: other ticks (a reused pid) do not' eq "$(app process-check $$ --ticks $((my_ticks + 1)) "$boot")" 'not running'
check 'ticks and boot id: another boot does not' eq "$(app process-check $$ --ticks "$my_ticks" 00000000-0000-0000-0000-000000000000)" 'not running'
check "the app's start time equals the hook's agent_started_at ($hook_started)" eq "$(app process-check $$)" "$hook_started"
check 'a live process with that start counts as running' eq "$(app process-check $$ "$hook_started")" running
check 'a reused pid (same id, other start) does not' eq "$(app process-check $$ 2020-01-01T00:00:00.0000000Z)" 'not running'
sleep 0 &
dead=$!
wait $dead
check 'a dead pid does not' eq "$(app process-check $dead "$hook_started")" 'not running'
check 'a dead pid has no start time' eq "$(app process-check $dead)" none
check 'ticks and boot id: a dead pid does not' eq "$(app process-check $dead --ticks "$my_ticks" "$boot")" 'not running'
# A child that has exited but not been waited for (a zombie) has ended too.
python3 -c '
import os, sys, time
child = os.fork()
if child == 0:
    os._exit(0)
open(sys.argv[1], "w").write(str(child))
time.sleep(3)' "$tmp/zombie.pid" &
zparent=$!
sleep 0.5
zombie=$(cat "$tmp/zombie.pid")
zstart=$(app process-check "$zombie")
check 'a zombie (ended, not yet reaped) does not count as running' eq "$(app process-check "$zombie" "$zstart")" 'not running'
kill $zparent 2> /dev/null
wait $zparent 2> /dev/null
rm -f "${state:?}"/*

echo 'AgentLine on Linux: status --json'

home="$tmp/home status"
mkdir -p "$home"
app_state=$state
# Made-up sessions, times relative to now. Expected order: needs you, working, then the rest
# by last update (newest first; quiet counts as the rest), then Ready ones.
python3 - "$state" "$hook_started" $$ "$dead" << 'EOF'
import datetime, json, sys
state, my_start, my_pid, dead_pid = sys.argv[1], sys.argv[2], int(sys.argv[3]), int(sys.argv[4])
now = datetime.datetime.now(datetime.timezone.utc)
def t(seconds_ago):
    return (now - datetime.timedelta(seconds=seconds_ago)).strftime("%Y-%m-%dT%H:%M:%S.%f")[:-3] + "Z"
def write(name, **fields):
    base = {"version": 1, "agent": "claude-code", "session_id": name, "state": "idle", "action": "Done",
            "project": "proj-" + name, "model": "", "cwd": "/work/proj-" + name, "event": "Stop",
            "session_started_at": t(3600), "turn_started_at": t(600), "updated_at": t(600),
            "mode": "", "turn_tool_calls": 0, "turn_files": []}
    base.update(fields)
    json.dump(base, open("%s/%s.json" % (state, name), "w"))
write("a", state="needs_you", action="Needs permission", project="alpha", model="claude-opus-5-5",
      turn_started_at=t(120), updated_at=t(65), needs_you_since=t(65), mode="Accept edits")
write("b", agent="codex", state="working", action="Running npm test", model="gpt-6.3-astra",
      turn_started_at=t(125), updated_at=t(5), turn_tool_calls=3)
write("c", state="working", action="Reading a.txt", updated_at=t(15 * 60))
write("d", agent="antigravity", model="gemini-4-hydrogen-medium", updated_at=t(180), turn_tool_calls=7,
      turn_files=["/w/p/invoice.py", "/w/p/b.py"])
write("e", action="Ready", updated_at=t(10), turn_started_at=t(10))
write("f", updated_at=t(25 * 3600))
write("g", agent_pid=dead_pid, agent_started_at=my_start, updated_at=t(30))
write("h", agent_pid=my_pid, agent_started_at=my_start, updated_at=t(60), action="Stopped", agent="codex")
open(state + "/broken.json", "w").write("{ not json")
EOF
app status --json > "$tmp/status.json"
check 'status: exit code 0' eq $? 0
check 'status: the widget order (stale, dead and broken left out)' eq "$(py "$tmp/status.json" '",".join(s["session_id"] for s in j["sessions"])')" a,b,h,d,c,e
check 'status: Waybar fields for the first session' is_true "$tmp/status.json" \
    'j["class"] == "needs_you" and j["alt"] == "needs_you" and j["others"] == 4 and __import__("re").fullmatch(r"Needs permission \u00b7 alpha \u00b7 Opus 5\.5 \u00b7 1m 0\ds \+4", j["text"]) is not None'
check 'status: tooltip lists every session with its agent' is_true "$tmp/status.json" \
    'len(j["tooltip"].split("\n")) == 6 and j["tooltip"].split("\n")[1].startswith("Codex: Running npm test")'
check 'status: needs you (model, mode, agent)' is_true "$tmp/status.json" \
    '[j["sessions"][0][k] for k in ("state", "model", "model_id", "mode", "agent_name")] == ["needs_you", "Opus 5.5", "claude-opus-5-5", "Accept edits", "Claude Code"]'
check 'status: working Codex session (turn time, model)' is_true "$tmp/status.json" \
    '[j["sessions"][1][k] for k in ("agent", "state", "model", "turn_tool_calls")] == ["codex", "working", "GPT-6.3 Astra", 3] and j["sessions"][1]["time"] in ("2m 05s", "2m 06s", "2m 07s")'
check 'status: a live process kept (h)' is_true "$tmp/status.json" '[j["sessions"][2][k] for k in ("agent_pid", "state", "action", "time")] == ['$$', "idle", "Stopped", "1m ago"]'
check 'status: finished turn says what it did' is_true "$tmp/status.json" '[j["sessions"][3][k] for k in ("action", "time", "turn_files", "turn_tool_calls")] == ["Done \u00b7 Edited invoice.py +1", "3m ago", 2, 7]'
check 'status: an Antigravity session (agent, model without its thinking level)' is_true "$tmp/status.json" '[j["sessions"][3][k] for k in ("agent_name", "model")] == ["Antigravity", "Gemini 4 Hydrogen"]'
check 'status: working with no update for 15 min is quiet' is_true "$tmp/status.json" '[j["sessions"][4][k] for k in ("state", "time")] == ["quiet", "no update for 15m"]'
check 'status: Ready session last' is_true "$tmp/status.json" '[j["sessions"][5][k] for k in ("ready", "state", "time")] == [True, "idle", "Just now"]'
check 'status: only reads (the dead session file is still there)' test -e "$state/g.json"
check 'status: plain text is the first line' eq "$(app status | sed 's/1m 0[0-9]s/1m 0Xs/')" "$(printf 'Needs permission \302\267 alpha \302\267 Opus 5.5 \302\267 1m 0Xs  +4')"
mkdir -p "$home/.local/share/AgentLine"
printf '{"show_ready_sessions": false, "quiet_after_minutes": 30}' > "$home/.local/share/AgentLine/settings.json"
app status --json > "$tmp/status2.json"
check 'status: settings followed (no Ready sessions; quiet after 30 min)' eq "$(py "$tmp/status2.json" '",".join(s["session_id"] + ":" + s["state"] for s in j["sessions"])')" a:needs_you,b:working,c:working,h:idle,d:idle
rm -f "${state:?}"/*
app status --json > "$tmp/status3.json"
check 'status: no sessions' is_true "$tmp/status3.json" 'j["text"] == "" and j["class"] == "none" and j["sessions"] == []'
check 'status: no sessions, plain: no output' eq "$(app status)" ''
app_state=

echo 'AgentLine on Linux: the panel widget (status --genmon)'

home="$tmp/home genmon"
mkdir -p "$home/.local/share/AgentLine"
dark='{"theme": "dark"}'   # a temporary HOME has no desktop theme to follow (that gives light)
printf '%s' "$dark" > "$home/.local/share/AgentLine/settings.json"
app_state=$state
fakes() {
    python3 - "$state" "$1" << 'EOF'
import datetime, json, sys
now = datetime.datetime.now(datetime.timezone.utc)
t = lambda s: (now - datetime.timedelta(seconds=s)).strftime("%Y-%m-%dT%H:%M:%S.%f")[:-3] + "Z"
base = {"version": 1, "session_started_at": t(600), "mode": "", "turn_tool_calls": 2, "turn_files": []}
json.dump(dict(base, agent="claude-code", session_id="g1", state="idle", action=sys.argv[2],
               project="weather-cli", model="claude-opus-5-5", cwd="/work/weather-cli",
               turn_started_at=t(900), updated_at=t(600)), open(sys.argv[1] + "/g1.json", "w"))
json.dump(dict(base, agent="codex", session_id="g2", state="idle", action="Done", project="api",
               model="gpt-6.3-astra", cwd="/work/api", turn_started_at=t(1200), updated_at=t(900)), open(sys.argv[1] + "/g2.json", "w"))
EOF
}
# The PNG's width and height, from its header (no image library needed).
png_size() { python3 -c 'import struct, sys; d = open(sys.argv[1], "rb").read(24); print("%dx%d" % struct.unpack(">II", d[16:24]))' "$1"; }
img_of() { printf '%s' "$1" | sed -n 's|^<img>\(.*\)</img>.*|\1|p'; }

fakes 'Stopped <after> & more'
out=$(app status --genmon)
png=$(img_of "$out")
check 'genmon: the widget is one picture (a PNG)' eq "$(test -f "$png" && head -c 4 "$png" | tail -c 3)" PNG
check 'genmon: no text and no second button (no <txt>, no <txtclick>)' eq "$(printf '%s' "$out" | grep -cE '<txt>|<txtclick>')" 0
check 'genmon: as high as the panel, less a pixel each side (32 px panel)' eq "$(png_size "$png" | cut -dx -f2)" 30
check 'genmon: as wide as the Windows widget (220 to 270)' is_between "$(png_size "$png" | cut -dx -f1)" 220 270
check 'genmon: a click opens the hover panel' eq "$(printf '%s' "$out" | grep -c '<click>.*flyout</click>')" 1
check 'genmon: the click command is not entity-escaped (genmon runs it as written)' eq "$(printf '%s' "$out" | grep -o '<click>.*</click>' | grep -cE '&(amp|lt|gt|quot|#39);')" 0
check 'genmon: a tooltip with the details and the other session, escaped' has_text "$out" "Stopped &lt;after&gt; &amp; more"
check 'genmon: the tooltip lists the other session' has_text "$out" "Codex: Done"
check 'genmon: the same content reuses its picture' eq "$(img_of "$(app status --genmon)")" "$png"
fakes 'Stopped later'
png2=$(img_of "$(app status --genmon)")
check 'genmon: new content, a picture with a new name' ne "$png2" "$png"
for a in one two three four five; do fakes "Stopped $a"; app status --genmon > /dev/null; done
check 'genmon: old pictures are deleted (three kept)' eq "$(ls "$home/.cache/AgentLine" | grep -c '^widget-')" 3
printf '{"theme": "dark", "widget_size": "logo_only"}' > "$home/.local/share/AgentLine/settings.json"
check 'genmon: logo only, a square picture' eq "$(png_size "$(img_of "$(app status --genmon)")")" 30x30
printf '{"theme": "light"}' > "$home/.local/share/AgentLine/settings.json"
check 'genmon: the light palette gives another picture' ne "$(img_of "$(app status --genmon)")" "$(printf '%s' "$dark" > "$home/.local/share/AgentLine/settings.json"; img_of "$(app status --genmon)")"
printf '{"show_widget": false}' > "$home/.local/share/AgentLine/settings.json"
check 'genmon: "Show the widget" off shows nothing' eq "$(app status --genmon)" '<txt></txt>'
printf '%s' "$dark" > "$home/.local/share/AgentLine/settings.json"
mkdir -p "$home/.config/xfce4/xfconf/xfce-perchannel-xml"
cat > "$home/.config/xfce4/xfconf/xfce-perchannel-xml/xfce4-panel.xml" << 'EOF'
<?xml version="1.0" encoding="UTF-8"?>
<channel name="xfce4-panel" version="1.0">
  <property name="panels" type="array">
    <value type="int" value="1"/>
    <property name="panel-1" type="empty">
      <property name="size" type="uint" value="24"/>
      <property name="plugin-ids" type="array"><value type="int" value="7"/></property>
    </property>
  </property>
  <property name="plugins" type="empty"><property name="plugin-7" type="string" value="genmon"/></property>
</channel>
EOF
check 'genmon: the panel height read from its settings (24 px panel)' eq "$(png_size "$(img_of "$(app status --genmon)")" | cut -dx -f2)" 22
panel_file=$home/.config/xfce4/xfconf/xfce-perchannel-xml/xfce4-panel.xml
sed -i 's|<property name="size" type="uint" value="24"/>|&<property name="mode" type="uint" value="1"/>|' "$panel_file"
vertical=$(png_size "$(img_of "$(app status --genmon)")")
check 'genmon: a vertical panel turns it: as wide as the panel, less 2' eq "${vertical%x*}" 22
check 'genmon: a vertical panel turns it: as long as the Windows widget is wide' is_between "${vertical#*x}" 220 270
sed -i 's|<property name="mode" type="uint" value="1"/>|<property name="mode" type="uint" value="2"/>|' "$panel_file"
check 'genmon: a deskbar panel turns it too (it would show only a slice)' eq "$(png_size "$(img_of "$(app status --genmon)")" | cut -dx -f1)" 22
rm -f "${state:?}"/*
check 'genmon: no session, nothing shown' eq "$(app status --genmon)" '<txt></txt>'
app_state=

echo 'AgentLine on Linux: notifications'

home="$tmp/home notifications"
mkdir -p "$home"
check 'notification: escaped for a service that reads markup' \
    eq "$(app notification-body 'Running a && b <in> "c.txt" &lt;' actions body body-markup)" 'Running a &amp;&amp; b &lt;in&gt; "c.txt" &amp;lt;'
check 'notification: as it is for one that does not' eq "$(app notification-body 'Running a && b <in>' actions body)" 'Running a && b <in>'

echo 'AgentLine on Linux: panel-widget add and remove'

home="$tmp/home panel"
mkdir -p "$home/.config/xfce4/panel"
# Two panels, the tray on the first one, and somebody else's Generic Monitor (plugin 5).
cat > "$FAKE_XFCONF" << 'EOF'
{"/panels": [1, 2], "/panels/panel-1/plugin-ids": [1, 2, 3], "/panels/panel-2/plugin-ids": [4, 5],
 "/plugins/plugin-1": "tasklist", "/plugins/plugin-2": "systray", "/plugins/plugin-3": "clock",
 "/plugins/plugin-3/digital-time-format": "%H:%M", "/plugins/plugin-4": "launcher",
 "/plugins/plugin-5": "genmon", "/plugins/plugin-5/command": "uptime", "/plugins/plugin-5/update-period": 5000}
EOF
same_json() { python3 -c 'import json, sys; a, b = (json.load(open(f)) for f in sys.argv[1:]); sys.exit(a != b)' "$1" "$2"; }
cp "$FAKE_XFCONF" "$tmp/xfconf-before.json"
rc=$home/.config/xfce4/panel/genmon-6.rc
app panel-widget add > /dev/null
check 'panel: add: exit code 0' eq $? 0
check 'panel: add: just left of the tray' is_true "$FAKE_XFCONF" 'j["/panels/panel-1/plugin-ids"] == [1, 6, 2, 3] and j["/panels/panel-2/plugin-ids"] == [4, 5]'
check 'panel: add: the settings in the rc file (genmon up to 4.1)' \
    eq "$(grep -cE '^(Command=.*agentline.* status --genmon|UseLabel=0|Text=|UpdatePeriod=1000|Font=Sans 10)$' "$rc")" 5
check 'panel: add: the same in xfconf (genmon 4.2 and later), with its types' \
    eq "$(py "$FAKE_XFCONF" '{p[18:]: v for p, v in sorted(j.items()) if p.startswith("/plugins/plugin-6/") and p[18:] != "command"}')" \
    '{"enable-single-row": true, "font": "Sans 10", "text": "", "update-period": 1000, "use-label": false}'
check 'panel: add: the same command in both' eq "$(py "$FAKE_XFCONF" '"Command=" + j["/plugins/plugin-6/command"]')" "$(grep '^Command=' "$rc")"
cp "$FAKE_XFCONF" "$tmp/xfconf-added.json"
check 'panel: add again: already there' eq "$(app panel-widget add)" 'The widget is already in the panel.'
mv "$rc" "$tmp/kept.rc"
check 'panel: known by its command in xfconf alone' eq "$(app panel-widget add)" 'The widget is already in the panel.'
app panel-widget remove > /dev/null
check 'panel: remove, no rc file: the panel as it was' same_json "$FAKE_XFCONF" "$tmp/xfconf-before.json"
cp "$tmp/xfconf-added.json" "$FAKE_XFCONF"
xfconf-query -c xfce4-panel -p /plugins/plugin-6/command -r
cp "$tmp/kept.rc" "$rc"
check 'panel: known by its rc file alone' eq "$(app panel-widget add)" 'The widget is already in the panel.'
app panel-widget remove > /dev/null
check 'panel: remove: the panel as it was, the rc file gone' \
    eq "$(same_json "$FAKE_XFCONF" "$tmp/xfconf-before.json" && echo same)$(test -e "$rc" && echo rc)" same
# The plugin writes its settings once more as it quits: here a process named like it does so a
# little after the panel was told to restart. What it writes must not stay.
cp "$tmp/xfconf-added.json" "$FAKE_XFCONF"
cp "$tmp/kept.rc" "$rc"
bash -c 'sleep 1.5; cp "$2" "$3"; xfconf-query -c xfce4-panel -p /plugins/plugin-6/text -n -t string -s ""' \
    /x/libgenmon.so 6 "$tmp/kept.rc" "$rc" &
app panel-widget remove > /dev/null
wait $!
check 'panel: remove: nothing left by the plugin as it quits' \
    eq "$(same_json "$FAKE_XFCONF" "$tmp/xfconf-before.json" && echo same)$(test -e "$rc" && echo rc)" same
# The backup of the panel's settings file: one, from before the first change. XFCE writes the file
# again after each change, here a line added to it.
panel_xml=$home/.config/xfce4/xfconf/xfce-perchannel-xml/xfce4-panel.xml
backups() { find "$home/.config" -name 'xfce4-panel.xml.agentline-backup-*' | sort; }
check 'panel: no settings file, no backup' eq "$(backups)" ''
mkdir -p "$(dirname "$panel_xml")"
echo '<channel name="xfce4-panel" version="1.0"/>' > "$panel_xml"
cp "$panel_xml" "$tmp/panel-original.xml"
cp "$tmp/xfconf-before.json" "$FAKE_XFCONF"
for change in add remove add; do
    app panel-widget $change > /dev/null
    echo "<!-- after $change -->" >> "$panel_xml"
    sleep 1.1   # backups are named by the second
done
check 'panel: add, remove, add: one backup, the file from before the first change' \
    eq "$(backups | wc -l)$(cmp -s "$(backups | tail -n 1)" "$tmp/panel-original.xml" && echo ' same')" '1 same'
# Moved to the other panel by hand, in both lists, and alone in a third panel.
cat > "$FAKE_XFCONF" << 'EOF'
{"/panels": [1, 2, 3], "/panels/panel-1/plugin-ids": [1, 6, 2], "/panels/panel-2/plugin-ids": [6, 4], "/panels/panel-3/plugin-ids": [6],
 "/plugins/plugin-1": "tasklist", "/plugins/plugin-2": "systray", "/plugins/plugin-4": "launcher",
 "/plugins/plugin-6": "genmon", "/plugins/plugin-6/command": "/x/agentline status --genmon", "/plugins/plugin-6/update-period": 1000}
EOF
app panel-widget remove > /dev/null
check 'panel: remove: taken out of every panel' eq "$(py "$FAKE_XFCONF" j)" \
    '{"/panels": [1, 2, 3], "/panels/panel-1/plugin-ids": [1, 2], "/panels/panel-2/plugin-ids": [4], "/plugins/plugin-1": "tasklist", "/plugins/plugin-2": "systray", "/plugins/plugin-4": "launcher"}'
check 'panel: remove again: not there' eq "$(app panel-widget remove)" "The widget isn't in the panel."
check 'panel: no panel was running, so none was restarted or started' test ! -s "$tmp/panel.log"
# The restart: only of a running panel (`xfce4-panel -r` waits for one forever), and a panel it
# loses is started again.
panels() { n=0; for p in $(cat "$tmp/panel.pids" 2> /dev/null); do kill -0 "$p" 2> /dev/null && n=$((n + 1)); done; echo $n; }
cp "$tmp/xfconf-before.json" "$FAKE_XFCONF"
rm -f "$rc"
started=$(date +%s)
out=$(app panel-widget add 2>&1)
check 'panel: add with no panel running: finishes at once' is_between $(( $(date +%s) - started )) 0 4
check 'panel: add with no panel running: says when it shows' has_text "$out" "The panel isn't running"
check 'panel: add with no panel running: still added' is_true "$FAKE_XFCONF" '6 in j["/panels/panel-1/plugin-ids"]'
setsid al-test-panel < /dev/null > /dev/null 2>&1 &
sleep 0.5
out=$(app panel-widget remove 2>&1)
check 'panel: a restart that works: the panel restarted, nothing more' \
    eq "$(tr '\n' ' ' < "$tmp/panel.log")$(panels)" 'start -r start 1'
check 'panel: a restart that works: nothing said about it' eq "$out" 'Removed the widget from the panel.'
: > "$tmp/panel.log"
out=$(FAKE_PANEL_LOSE=1 app panel-widget add 2>&1)
check 'panel: a restart that loses the panel: started again' \
    eq "$(tr '\n' ' ' < "$tmp/panel.log")$(panels)" '-r start 1'
check 'panel: a restart that loses the panel: says so' has_text "$out" 'started again'
: > "$tmp/panel.log"
out=$(FAKE_PANEL_RACE=1 app panel-widget remove 2>&1)
check 'panel: a new panel that quits at once: not taken for the restart, started again' \
    eq "$(tr '\n' ' ' < "$tmp/panel.log")$(panels)" '-r --doomed start 1'
for p in $(cat "$tmp/panel.pids"); do kill -9 "$p" 2> /dev/null; done

echo 'AgentLine on Linux: the tray icon setting and the applications menu entry'

home="$tmp/home tray"
mkdir -p "$home/.local/share/AgentLine"
printf '{"show_tray_icon": true, "tray_click": "show_hide_widget"}' > "$home/.local/share/AgentLine/settings.json"
check 'tray: the Linux-only setting is read with the shared ones (no error)' eq "$(app status --json > /dev/null; echo $?)" 0
app --app-menu-entry on
entry=$home/.local/share/applications/agentline.desktop
check 'menu entry: opens the settings' eq "$(grep -c '^Exec=.*agentline.* settings$' "$entry")$(grep -c '^Name=AgentLine$' "$entry")" 11
app --app-menu-entry off
check 'menu entry: off removes it' test ! -e "$entry"

echo 'AgentLine on Linux: start at login'

home="$tmp/home autostart"
mkdir -p "$home"
app --start-at-login on
desktop=$home/.config/autostart/agentline.desktop
check 'autostart: on writes the XDG entry' eq "$(grep -c '^Exec=.*agentline' "$desktop")$(grep -c '^Hidden=false$' "$desktop")" 11
app --start-at-login off
check 'autostart: off keeps the entry, marked Hidden' eq "$(grep -c '^Hidden=true$' "$desktop")$(grep -c '^X-GNOME-Autostart-enabled=false$' "$desktop")" 11
check 'autostart: anything else is refused' eq "$(app --start-at-login maybe 2> /dev/null; echo $?)" 2

echo 'AgentLine on Linux: bringing a session to the front (a made-up window list)'

home="$tmp/home focus"
mkdir -p "$home"
sleep 30 &
child=$!
# This shell owns a window, the child doesn't: the child's window is this shell's.
export AGENTLINE_FAKE_WINDOWS="0x1a00001:1:Desktop;0x3c00004:$$:Terminal - weather-cli;0x2e00007:99999999:Another app"
check 'focus: the nearest process above with a window' eq "$(app focus $child --dry-run)" "window 0x3c00004 (process $$): Terminal - weather-cli"
check 'focus: a window of its own wins' eq "$(app focus $$ --dry-run)" "window 0x3c00004 (process $$): Terminal - weather-cli"
export AGENTLINE_FAKE_WINDOWS="0x1a00001:999999:Desktop"
check 'focus: no window anywhere above: says so, exit 1' eq "$(app focus $child --dry-run; echo $?)" "$(printf 'no window\n1')"
unset AGENTLINE_FAKE_WINDOWS
kill $child 2> /dev/null
wait $child 2> /dev/null

echo 'AgentLine on Linux: a clock step'

# The clock was stepped by an hour after the hook wrote these files (a time sync after boot), so
# agent_started_at, worked out from the boot time, no longer matches the running process. The
# start in clock ticks and the boot id still do: s1 stays. A file without them (from before the
# hook wrote them) falls back to agent_started_at; another boot or other ticks mean it's gone.
step_state=$tmp/state-step
mkdir -p "$step_state"
python3 - "$step_state" $$ "$hook_started" "$my_ticks" "$boot" << 'EOF2'
import datetime, json, sys
state, pid, started, ticks, boot = sys.argv[1], int(sys.argv[2]), sys.argv[3], int(sys.argv[4]), sys.argv[5]
now = datetime.datetime.now(datetime.timezone.utc)
t = lambda s: (now - datetime.timedelta(seconds=s)).strftime("%Y-%m-%dT%H:%M:%S.%f")[:-3] + "Z"
stepped = (datetime.datetime.strptime(started[:19], "%Y-%m-%dT%H:%M:%S") + datetime.timedelta(hours=1)).strftime("%Y-%m-%dT%H:%M:%S") + started[19:]
def write(name, **fields):
    base = {"version": 1, "agent": "claude-code", "session_id": name, "state": "idle", "action": "Done",
            "project": name, "model": "", "cwd": "/w/" + name, "event": "Stop", "session_started_at": t(600),
            "turn_started_at": t(300), "updated_at": t(60), "mode": "", "turn_tool_calls": 0, "turn_files": [],
            "agent_pid": pid, "agent_started_at": stepped}
    base.update(fields)
    json.dump(base, open("%s/%s.json" % (state, name), "w"))
write("s1", agent_start_ticks=ticks, agent_boot_id=boot)
write("s2")
write("s3", agent_start_ticks=ticks, agent_boot_id="00000000-0000-0000-0000-000000000000")
write("s4", agent_start_ticks=ticks + 1, agent_boot_id=boot)
EOF2
app_state=$step_state
app status --json > "$tmp/status-step.json"
app_state=
check 'clock step: kept by its ticks and boot id; without them, another boot or other ticks, gone' \
    eq "$(py "$tmp/status-step.json" '",".join(s["session_id"] for s in j["sessions"])')" s1

# ---- Damaged state files: nulls, very long texts, far too big.
bad_state="$tmp/bad-state"
mkdir -p "$bad_state"
python3 - "$bad_state" << 'EOF2'
import datetime, json, sys
now = datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
def write(name, **fields):
    base = {"session_id": name, "agent": "claude-code", "state": "idle", "action": "Done", "project": "p", "cwd": "/w", "updated_at": now}
    base.update(fields)
    json.dump(base, open("%s/%s.json" % (sys.argv[1], name), "w"))
write("nulls", session_id=None, agent=None, state=None, action=None, project=None, model=None, cwd=None, mode=None, turn_files=[None])
write("long", action="x" * 100000, project="y" * 100000, cwd="/" + "z" * 100000)
write("big", action="x" * 2000000)
EOF2
app_state=$bad_state
app status --json > "$tmp/status-bad.json"
app_state=
check 'damaged state files: nulls read as empty, long texts cut, a huge file left out' \
    is_true "$tmp/status-bad.json" 'sorted(s["session_id"] for s in j["sessions"]) == ["", "long"] and len(json.dumps(j)) < 10000'

# ---- No XDG_RUNTIME_DIR: the socket's folder is in the user's home, not in /tmp.
# A stand-in for the running app listens there; flyout must reach it.
home="$tmp/home-run"
mkdir -p "$home/.local/share/AgentLine/run"
python3 - "$home/.local/share/AgentLine/run/instance.sock" > "$tmp/socket-got" << 'EOF2' &
import socket, sys
s = socket.socket(socket.AF_UNIX)
s.bind(sys.argv[1])
s.listen(1)
s.settimeout(20)
c = s.accept()[0]
print(c.recv(64).decode().strip())
c.sendall(b"ok\n")
EOF2
listener=$!
for _ in $(seq 50); do [ -S "$home/.local/share/AgentLine/run/instance.sock" ] && break; sleep 0.1; done
(unset XDG_RUNTIME_DIR; app flyout) 2> /dev/null
check 'without XDG_RUNTIME_DIR the socket is in the home folder' eq $? 0
wait "$listener"
check 'and the command arrived there' eq "$(cat "$tmp/socket-got")" flyout

echo
if [ $failures -eq 0 ]; then echo 'All tests passed.'; exit 0; fi
echo "$failures test(s) failed."
exit 1
