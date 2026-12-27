#!/usr/bin/env bash
# Builds the Linux hook (hooks/linux/agentline-hook.csproj), runs it against sample Claude Code,
# Codex and Antigravity events and checks the state files it writes: the scenarios of hooks/test-hook.ps1,
# plus payloads shaped like the ones Claude Code and Codex sent on Linux and agy sent on Windows
# (made-up values).
# Uses a temporary state folder, so it never touches real state.
#
#   hooks/linux/test-hook.sh                 build, then test
#   SKIP_BUILD=1 hooks/linux/test-hook.sh    test the last build
#   DOTNET=/path/to/dotnet hooks/linux/test-hook.sh
#
# Needs bash and python3 (to read the state files); the build needs the .NET 10 SDK and clang
# (or gcc, used when there is no clang) for ahead-of-time compiling.

set -u
here=$(cd "$(dirname "$0")" && pwd)
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

if [ -z "${SKIP_BUILD:-}" ]; then
    case $(uname -m) in
        x86_64) rid=linux-x64 ;;
        aarch64 | arm64) rid=linux-arm64 ;;
        *) echo "No build set up for $(uname -m)."; exit 1 ;;
    esac
    linker=()
    if ! command -v clang > /dev/null 2>&1 && command -v gcc > /dev/null 2>&1; then
        linker=(-p:CppCompilerAndLinker=gcc)
    fi
    "${DOTNET:-dotnet}" publish "$here/agentline-hook.csproj" -c Release -r "$rid" \
        ${linker[@]+"${linker[@]}"} -o "$here/bin" || { echo 'Build failed.'; exit 1; }
fi
hook=$here/bin/agentline-hook
[ -x "$hook" ] || { echo "No hook at $hook (build it first)."; exit 1; }

state_dir=$(mktemp -d "${TMPDIR:-/tmp}/agentline-test-XXXXXX")
work=$(mktemp -d "${TMPDIR:-/tmp}/agentline-test-work-XXXXXX")   # fake processes, payloads
export AGENTLINE_STATE_DIR=$state_dir
unset CLAUDE_PROJECT_DIR AGENTLINE_PROCESS_NAMES AGENTLINE_DAEMON_PATH_PART
terminals=()
cleanup() {
    for t in ${terminals[@]+"${terminals[@]}"}; do kill "$t" 2> /dev/null; done
    rm -rf "$state_dir" "$work"
}
trap cleanup EXIT

sid=11111111-2222-3333-4444-555555555555
cwd=/work/my-project
file=$state_dir/$sid.json
failures=0
hook_args=()   # (--agent codex) for the Codex tests

# Sends one event: $1 is the event's own fields, as JSON without the braces. A field given
# again here (e.g. session_id) wins, as the last of a repeated name does in the hook's reader.
send() {
    printf '{"session_id":"%s","cwd":"%s","transcript_path":"/home/someone/ignored.jsonl",%s}' \
        "$sid" "$cwd" "$1" | "$hook" ${hook_args[@]+"${hook_args[@]}"}
    local rc=$?
    if [ $rc -ne 0 ]; then echo "hook exited with $rc"; exit 1; fi
}

# A Python expression on the state file's JSON (as s), printed: text as it is, anything else as
# JSON (true, 6, null). "<no file>" without a file, "<missing>" for a missing field.
val() {
    PYTHONIOENCODING=utf-8 python3 -c '
import json, sys
try:
    s = json.load(open(sys.argv[1], encoding="utf-8"))
except FileNotFoundError:
    print("<no file>"); sys.exit()
try:
    v = eval(sys.argv[2])
except KeyError:
    v = "<missing>"
print(v if isinstance(v, str) else json.dumps(v, ensure_ascii=False))' "$file" "$1"
}

pass() { echo "  ok    $1"; }
fail() { failures=$((failures + 1)); echo "  FAIL  $1"; }

# check NAME COMMAND...: passes when the command succeeds.
check() {
    local name=$1
    shift
    if "$@"; then pass "$name"; else fail "$name"; fi
}
eq() { [ "$1" = "$2" ]; }
ne() { [ "$1" != "$2" ]; }
is_true() { [ "$(val "$1")" = true ]; }

check_state() {
    local got
    got="$(val 's["state"]') / $(val 's["action"]')"
    if [ "$got" = "$2 / $3" ]; then pass "$1"; else fail "$1  expected '$2 / $3', got '$got'"; fi
}

count_files() { find "$state_dir" -maxdepth 1 -name "$1" | wc -l; }

# The start time the hook should record for a process, worked out separately here:
# btime + /proc/<pid>/stat field 22 / CLK_TCK, as 100 ns ticks, in the hook's format.
start_time_of() {
    python3 - "$1" << 'EOF'
import datetime, os, sys
stat = open("/proc/%s/stat" % sys.argv[1]).read()
ticks = int(stat[stat.rindex(")") + 1:].split()[19])
btime = next(int(l.split()[1]) for l in open("/proc/stat") if l.startswith("btime "))
total = btime * 10**7 + ticks * 10**7 // os.sysconf("SC_CLK_TCK")
when = datetime.datetime(1970, 1, 1) + datetime.timedelta(seconds=total // 10**7)
print(when.strftime("%Y-%m-%dT%H:%M:%S") + ".%07dZ" % (total % 10**7))
EOF
}

me_comm=$(cat /proc/$$/comm)   # this shell's process name, which the hook sees as its parent

echo 'AgentLine hook tests (Linux)'

send '"hook_event_name":"UserPromptSubmit","prompt":"secret prompt text"'
check_state 'prompt submit -> working' working Thinking
first_turn=$(val 's["turn_started_at"]')
check 'project is the folder name' eq "$(val 's["project"]')" my-project
check 'prompt text is not stored' eq "$(grep -c 'secret prompt' "$file")" 0
check 'transcript path is not stored' eq "$(grep -c 'ignored.jsonl' "$file")" 0

sleep 0.05
send '"hook_event_name":"PreToolUse","tool_name":"Edit","tool_input":{"file_path":"/work/my-project/src/auth.ts"}'
check_state 'Edit' working 'Editing auth.ts'
check 'turn start kept across tool calls' eq "$(val 's["turn_started_at"]')" "$first_turn"

send '"hook_event_name":"PreToolUse","tool_name":"Read","tool_input":{"file_path":"C:\\x\\README.md"}'
check_state 'Read (backslashes)' working 'Reading README.md'

send '"hook_event_name":"PreToolUse","tool_name":"Bash","tool_input":{"command":"npm test\n--watch"}'
check_state 'Bash without description' working 'Running npm test'

send '"hook_event_name":"PreToolUse","tool_name":"Bash","tool_input":{"command":"npm test","description":"Run unit tests"}'
check_state 'Bash with description' working 'Run unit tests'

send "\"hook_event_name\":\"PreToolUse\",\"tool_name\":\"Bash\",\"tool_input\":{\"command\":\"$(printf 'x%.0s' $(seq 200))\"}"
check 'long action cut to 120 chars' is_true 'len(s["action"]) == 120 and s["action"].endswith("\u2026")'

send '"hook_event_name":"PreToolUse","tool_name":"Grep","tool_input":{"pattern":"TODO"}'
check_state 'Grep' working 'Searching for TODO'

send '"hook_event_name":"PreToolUse","tool_name":"WebFetch","tool_input":{"url":"https://example.com/a/b"}'
check_state 'WebFetch' working 'Fetching example.com'

send '"hook_event_name":"PreToolUse","tool_name":"mcp__github__create_issue","tool_input":{}'
check_state 'MCP tool' working 'Using github: create_issue'

send '"hook_event_name":"PreToolUse","tool_name":"Write","tool_input":{"file_path":"/p/caf\u00e9.md"}'
check 'non-ASCII file name' is_true 's["action"] == "Writing caf\u00e9.md"'

send '"hook_event_name":"Notification","message":"Claude needs your permission to use Bash"'
check_state 'permission notification -> needs you' needs_you 'Needs permission'

send '"hook_event_name":"PreToolUse","tool_name":"Write","tool_input":{"file_path":"x.txt"}'
send '"hook_event_name":"PermissionRequest","tool_name":"Write","tool_input":{"file_path":"x.txt"}'
check_state 'permission request -> needs you at once' needs_you 'Needs permission'

send '"hook_event_name":"PreToolUse","tool_name":"Read","tool_input":{"file_path":"y.txt"}'
send '"hook_event_name":"Notification","notification_type":"auth_success","message":"Signed in"'
check_state 'unrelated notification changes nothing' working 'Reading y.txt'

send '"hook_event_name":"Notification","notification_type":"permission_prompt","message":"Claude needs your permission to use Bash"'
check_state 'permission_prompt notification -> needs you' needs_you 'Needs permission'

send '"hook_event_name":"Notification","notification_type":"elicitation_dialog","message":"An MCP server is asking for input"'
check_state 'input request -> needs you' needs_you 'Needs your input'

send '"hook_event_name":"PreToolUse","tool_name":"AskUserQuestion","tool_input":{}'
check_state 'AskUserQuestion -> needs you' needs_you 'Has a question'

send '"hook_event_name":"Stop","stop_hook_active":false'
check_state 'stop -> idle' idle Done

send '"hook_event_name":"Notification","message":"Claude is waiting for your input"'
check_state 'idle reminder stays idle (no type field)' idle Done
send '"hook_event_name":"Notification","notification_type":"idle_prompt","message":"Claude is waiting for your input"'
check_state 'idle_prompt stays idle' idle Done

# Parallel tool calls: several hooks at once must leave one valid file and no temp files, and
# (Linux: the lock file) must take turns, so no tool call is lost.
calls_before=$(val 's["turn_tool_calls"]')
for i in $(seq 20); do
    send "\"hook_event_name\":\"PreToolUse\",\"tool_name\":\"Read\",\"tool_input\":{\"file_path\":\"f$i.txt\"}" &
done
wait
check 'parallel writes leave a valid file' is_true 'bool(__import__("re").fullmatch(r"Reading f\d+\.txt", s["action"]))'
check 'parallel writes take turns (no tool call lost)' eq "$(val 's["turn_tool_calls"]')" $((calls_before + 20))
check 'no temp files left behind' eq "$(count_files '*.tmp')" 0

# Bad input must never fail the hook (a PreToolUse failure could block Claude).
printf 'not json' | "$hook"
check 'garbage input exits 0' eq $? 0
printf '' | "$hook"
check 'empty input exits 0' eq $? 0
send '"hook_event_name":"Stop","session_id":"../../evil"'
check 'path-like session id is ignored' test ! -e "$state_dir/../../evil.json"

# A new account may have no ~/.local/share yet. The state folder must still be under it (the
# hook creates it), not relative to wherever the agent runs.
fresh_home=$work/fresh-home
mkdir -p "$fresh_home" "$work/elsewhere"
(cd "$work/elsewhere" && printf '{"session_id":"%s","cwd":"/w","hook_event_name":"UserPromptSubmit","prompt":"hi"}' "$sid" \
    | env -u AGENTLINE_STATE_DIR -u XDG_DATA_HOME HOME="$fresh_home" "$hook")
check 'no ~/.local/share yet: state goes under it' test -e "$fresh_home/.local/share/AgentLine/state/$sid.json"
check 'no ~/.local/share yet: nothing written where the agent runs' test ! -e "$work/elsewhere/AgentLine"

# Secrets are hidden in the action (all made up; the full list is in hooks/test-hook.ps1).
send '"hook_event_name":"PreToolUse","tool_name":"Bash","tool_input":{"command":"curl -H \"Authorization: Basic dXNlcg==\" https://x.io"}'
check_state 'secrets: curl -H "Authorization: Basic ***" https://x.io' working 'Running curl -H "Authorization: Basic ***" https://x.io'
send '"hook_event_name":"PreToolUse","tool_name":"Bash","tool_input":{"command":"curl -H \"Authorization: Bearer $TOKEN\" https://x.io"}'
check_state 'secrets: curl -H "Authorization: Bearer $TOKEN" https://x.io' working 'Running curl -H "Authorization: Bearer $TOKEN" https://x.io'
send '"hook_event_name":"PreToolUse","tool_name":"Bash","tool_input":{"command":"DB_PASSWORD=hunter2 npm start"}'
check_state 'secrets: DB_PASSWORD=*** npm start' working 'Running DB_PASSWORD=*** npm start'
send '"hook_event_name":"PreToolUse","tool_name":"Bash","tool_input":{"command":"deploy --token abc --region eu"}'
check_state 'secrets: deploy --token *** --region eu' working 'Running deploy --token *** --region eu'
send '"hook_event_name":"PreToolUse","tool_name":"Bash","tool_input":{"command":"git clone https://bob:hunter2@x.io/a.git"}'
check_state 'secrets: git clone https://bob:***@x.io/a.git' working 'Running git clone https://bob:***@x.io/a.git'
send '"hook_event_name":"PreToolUse","tool_name":"Bash","tool_input":{"command":"echo ghp_madeup00000000000000"}'
check_state 'secrets: echo ***' working 'Running echo ***'

# Only the user can read the state: new folders and files, whatever the umask, and a default
# folder that an older version left open. A folder chosen with AGENTLINE_STATE_DIR is left alone.
private_home=$work/private-home
old_state=$private_home/.local/share/AgentLine/state
mkdir -p "$old_state"
chmod 755 "$old_state"
private_send() {
    (umask 022 && printf '{"session_id":"%s","cwd":"/w","hook_event_name":"UserPromptSubmit","prompt":"hi"}' "$sid" | env "$@" "$hook")
}
private_send -u AGENTLINE_STATE_DIR -u XDG_DATA_HOME HOME="$private_home"
check 'an open state folder is closed to others' eq "$(stat -c %a "$old_state")" 700
check 'the state file is private' eq "$(stat -c %a "$old_state/$sid.json")" 600
private_send AGENTLINE_STATE_DIR="$work/new-state"
check 'a new state folder is private' eq "$(stat -c %a "$work/new-state")" 700
mkdir "$work/chosen-state"
chmod 755 "$work/chosen-state"
private_send AGENTLINE_STATE_DIR="$work/chosen-state"
check 'a chosen folder keeps its mode' eq "$(stat -c %a "$work/chosen-state")" 755
check 'but the file in it is private' eq "$(stat -c %a "$work/chosen-state/$sid.json")" 600

# Timing: what one hook call costs Claude.
t0=$(date +%s%N)
send '"hook_event_name":"PreToolUse","tool_name":"Read","tool_input":{"file_path":"x.txt"}'
t1=$(date +%s%N)
echo "  info  one hook call took $(((t1 - t0) / 1000000)) ms"

send '"hook_event_name":"SessionEnd","reason":"exit"'
check 'session end removes the file' eq "$(val 's')" '<no file>'

# Model: SessionStart and PostModelSwitch set it, every other event carries it.
send '"hook_event_name":"SessionStart","source":"startup","model":"claude-opus-5-5"'
check_state 'session start -> idle, ready' idle Ready
check 'session start stores the model' eq "$(val 's["model"]')" claude-opus-5-5

send '"hook_event_name":"UserPromptSubmit","prompt":"hi"'
send '"hook_event_name":"PreToolUse","tool_name":"Read","tool_input":{"file_path":"a.txt"}'
check 'model carried across events' eq "$(val 's["model"]')" claude-opus-5-5

send '"hook_event_name":"SessionStart","source":"compact","model":"claude-opus-5-5"'
check_state 'compaction mid-turn keeps the state' working 'Reading a.txt'

send '"hook_event_name":"PostModelSwitch","from_model":"claude-opus-5-5","to_model":"claude-sonnet-5-5","source":"command"'
check 'model switch updates the model' eq "$(val 's["model"]')" claude-sonnet-5-5
check_state 'model switch keeps the state' working 'Reading a.txt'

send '"hook_event_name":"SessionStart","source":"clear"'
check 'session start without model keeps the last one' eq "$(val 's["model"]')" claude-sonnet-5-5

send '"hook_event_name":"Stop"'
check 'model kept after stop' eq "$(val 's["model"]')" claude-sonnet-5-5
send '"hook_event_name":"SessionEnd","reason":"exit"'

send '"hook_event_name":"UserPromptSubmit","prompt":"hi"'
check 'no model known -> empty model field' eq "$(val 's["model"]')" ''
send '"hook_event_name":"SessionEnd","reason":"exit"'

# A message sent while Claude is working (or a background agent's report) fires
# UserPromptSubmit with the running prompt's id: it must not restart the turn's clock.
send '"hook_event_name":"UserPromptSubmit","prompt":"hi","prompt_id":"p1"'
turn=$(val 's["turn_started_at"]')
sleep 0.05
send '"hook_event_name":"PreToolUse","tool_name":"Read","tool_input":{"file_path":"a.txt"},"prompt_id":"p1"'
send '"hook_event_name":"UserPromptSubmit","prompt":"also this","prompt_id":"p1"'
check_state 'mid-turn message keeps the state' working 'Reading a.txt'
check 'mid-turn message keeps the turn clock' eq "$(val 's["turn_started_at"]')" "$turn"
check 'no waiting time while working' is_true '"needs_you_since" not in s'
send '"hook_event_name":"PermissionRequest","tool_name":"Bash","prompt_id":"p1"'
since=$(val 's["needs_you_since"]')
check 'needs-you records when the wait started' ne "$since" '<missing>'
sleep 0.05
send '"hook_event_name":"Notification","notification_type":"permission_prompt","message":"Claude needs your permission","prompt_id":"p1"'
check 'later permission notification keeps the wait start' eq "$(val 's["needs_you_since"]')" "$since"
send '"hook_event_name":"UserPromptSubmit","prompt":"and this","prompt_id":"p1"'
check_state 'mid-turn message keeps needs-you' needs_you 'Needs permission'
send '"hook_event_name":"PreToolUse","tool_name":"Read","tool_input":{"file_path":"a.txt"},"prompt_id":"p1"'
check 'back to working drops the wait start' is_true '"needs_you_since" not in s'
check 'back to working keeps the turn clock' eq "$(val 's["turn_started_at"]')" "$turn"
sleep 0.05
send '"hook_event_name":"PermissionRequest","tool_name":"Bash","prompt_id":"p1"'
check 'a second wait starts its own clock' ne "$(val 's["needs_you_since"]')" "$since"

# After Esc no hook fires, so the file still says working; the next prompt has a new id.
sleep 0.05
send '"hook_event_name":"UserPromptSubmit","prompt":"next","prompt_id":"p2"'
check_state 'new prompt id -> new turn' working Thinking
check 'new prompt id restarts the clock' ne "$(val 's["turn_started_at"]')" "$turn"
check 'prompt id is stored' eq "$(val 's["prompt_id"]')" p2

# Same id after the turn finished (shouldn't happen, but must not get stuck): new turn.
send '"hook_event_name":"Stop","prompt_id":"p2"'
send '"hook_event_name":"UserPromptSubmit","prompt":"again","prompt_id":"p2"'
check_state 'same id after stop -> new turn' working Thinking
send '"hook_event_name":"SessionEnd","reason":"exit"'

# API errors: StopFailure ends the turn instead of Stop, and the user has to resend.
send '"hook_event_name":"UserPromptSubmit","prompt":"go","prompt_id":"p3"'
send '"hook_event_name":"StopFailure","error":"unknown","prompt_id":"p3","last_assistant_message":"API Error: Connection lost mid-response.\nThe response above may be incomplete."'
check_state 'API error -> needs you with its text' needs_you 'API error: Connection lost mid-response.'
check 'API error starts a wait' is_true '"needs_you_since" in s'
send '"hook_event_name":"UserPromptSubmit","prompt":"try again","prompt_id":"p3"'
check_state 'resend after an API error starts a turn, even with the same id' working Thinking
send '"hook_event_name":"UserPromptSubmit","prompt":"try again","prompt_id":"p4"'
check_state 'resending after an API error -> working' working Thinking
send '"hook_event_name":"StopFailure","error":"rate_limit","error_details":"429 Too Many Requests","prompt_id":"p4"'
check_state 'API error without text uses the error type' needs_you 'API error: rate limit reached'
send '"hook_event_name":"UserPromptSubmit","prompt":"again","prompt_id":"p5"'
send '"hook_event_name":"StopFailure","error":"something_new","prompt_id":"p5"'
check_state 'unknown API error type' needs_you 'API error'
send "\"hook_event_name\":\"StopFailure\",\"error\":\"server_error\",\"prompt_id\":\"p5\",\"last_assistant_message\":\"API Error: $(printf 'x%.0s' $(seq 300))\""
check 'long API error cut to 120 chars' is_true 'len(s["action"]) == 120 and s["action"].startswith("API error: x")'
send '"hook_event_name":"SessionEnd","reason":"exit"'

# Interrupt (Claude Code 2.1.335+): a denied permission prompt or Esc ends the turn.
send '"hook_event_name":"UserPromptSubmit","prompt":"delete it","prompt_id":"p6"'
send '"hook_event_name":"PreToolUse","tool_name":"Bash","tool_input":{"command":"rm x"}'
send '"hook_event_name":"PermissionRequest","tool_name":"Bash","tool_input":{"command":"rm x"}'
check_state 'permission prompt -> needs you' needs_you 'Needs permission'
send '"hook_event_name":"Interrupt","source":"user","reason":"permission_denied","via":"terminal"'
check_state 'denied -> stopped' idle Stopped
check 'no wait after a denial' is_true '"needs_you_since" not in s'
send '"hook_event_name":"UserPromptSubmit","prompt":"go on","prompt_id":"p7"'
check_state 'prompt after a denial -> working' working Thinking
send '"hook_event_name":"Interrupt","source":"user","reason":"stop","via":"terminal"'
check_state 'Esc -> stopped' idle Stopped
send '"hook_event_name":"SessionEnd","reason":"exit"'

# Stats for the hover panel: tool calls and distinct edited files this turn, and the mode.
send '"hook_event_name":"SessionStart","source":"startup"'
check 'new session: no tool calls, no files' is_true 's["turn_tool_calls"] == 0 and len(s["turn_files"]) == 0'
check 'no mode known -> empty mode' eq "$(val 's["mode"]')" ''
send '"hook_event_name":"UserPromptSubmit","prompt":"go","prompt_id":"s1","permission_mode":"acceptEdits"'
check 'mode stored as display text' eq "$(val 's["mode"]')" 'Accept edits'
send '"hook_event_name":"PreToolUse","tool_name":"Read","tool_input":{"file_path":"/p/a.ts"},"prompt_id":"s1"'
send '"hook_event_name":"PreToolUse","tool_name":"Edit","tool_input":{"file_path":"/p/a.ts"},"prompt_id":"s1"'
send '"hook_event_name":"PreToolUse","tool_name":"Edit","tool_input":{"file_path":"/p/a.ts"},"prompt_id":"s1"'
send '"hook_event_name":"PreToolUse","tool_name":"Write","tool_input":{"file_path":"/p/b.ts"},"prompt_id":"s1"'
send '"hook_event_name":"PreToolUse","tool_name":"NotebookEdit","tool_input":{"notebook_path":"/p/n.ipynb"},"prompt_id":"s1"'
send '"hook_event_name":"PreToolUse","tool_name":"AskUserQuestion","tool_input":{},"prompt_id":"s1"'
check 'every tool call counts' eq "$(val 's["turn_tool_calls"]')" 6
check 'edited files counted once each' eq "$(val 'len(s["turn_files"])')" 3
# Linux file names are case-sensitive: /p/A.ts is another file (Windows counts it as /p/a.ts).
send '"hook_event_name":"PreToolUse","tool_name":"Edit","tool_input":{"file_path":"/p/A.ts"},"prompt_id":"s1"'
check 'Linux: a file name in other case is another file' eq "$(val 'len(s["turn_files"])')" 4
send '"hook_event_name":"Notification","notification_type":"permission_prompt","message":"x","prompt_id":"s1"'
check 'event without permission_mode keeps the mode' eq "$(val 's["mode"]')" 'Accept edits'
send '"hook_event_name":"UserPromptSubmit","prompt":"also","prompt_id":"s1","permission_mode":"plan"'
check 'mid-turn message keeps the counts' is_true 's["turn_tool_calls"] == 7 and len(s["turn_files"]) == 4'
send '"hook_event_name":"Stop","prompt_id":"s1","permission_mode":"default"'
check 'counts kept after the turn ends' is_true 's["turn_tool_calls"] == 7 and len(s["turn_files"]) == 4'
check 'default mode -> empty mode' eq "$(val 's["mode"]')" ''
send '"hook_event_name":"UserPromptSubmit","prompt":"next","prompt_id":"s2","permission_mode":"someNewMode"'
check 'new turn resets the counts' is_true 's["turn_tool_calls"] == 0 and len(s["turn_files"]) == 0'
check 'unknown mode shown by its own name' eq "$(val 's["mode"]')" 'Some new mode'
for i in $(seq 205); do
    send "\"hook_event_name\":\"PreToolUse\",\"tool_name\":\"Write\",\"tool_input\":{\"file_path\":\"/p/f$i.txt\"},\"prompt_id\":\"s2\""
done
check 'edited files capped at 200, calls still counted' is_true 'len(s["turn_files"]) == 200 and s["turn_tool_calls"] == 205'
send '"hook_event_name":"SessionEnd","reason":"exit"'

# Claude Code process: the hook walks up its parents to the nearest one with a matching name
# (comm). Here the hook's parent is this shell, so pretend that is Claude Code.
export AGENTLINE_PROCESS_NAMES="no-such-thing,$me_comm"
send '"hook_event_name":"SessionStart","source":"startup"'
check 'records the Claude Code process id' eq "$(val 's["agent_pid"]')" $$
check 'Claude Code file says its agent' eq "$(val 's["agent"]')" claude-code
expected="\"agent_started_at\":\"$(start_time_of $$)\""
check 'records its exact start time (btime + ticks / CLK_TCK)' grep -qF "$expected" "$file"

export AGENTLINE_PROCESS_NAMES=no-such-thing
send '"hook_event_name":"UserPromptSubmit","prompt":"hi"'
check 'process id kept when the lookup finds nothing' eq "$(val 's["agent_pid"]')" $$
send '"hook_event_name":"SessionEnd","reason":"exit"'

send '"hook_event_name":"UserPromptSubmit","prompt":"hi"'
check 'no process found -> no process fields' is_true '"agent_pid" not in s'
send '"hook_event_name":"SessionEnd","reason":"exit"'

# A file from before 1.2.0 named the process fields claude_pid / claude_started_at.
printf '{"version":1,"session_id":"%s","state":"idle","action":"Done","claude_pid":4242,"claude_started_at":"2026-12-01T10:00:00.0000000Z"}\n' "$sid" > "$file"
send '"hook_event_name":"UserPromptSubmit","prompt":"hi"'
check 'old process fields carried over under the new names' is_true 's["agent_pid"] == 4242 and s["agent_started_at"] == "2026-12-01T10:00:00.0000000Z"'
check 'old field names not written again' eq "$(grep -c claude_pid "$file")" 0
send '"hook_event_name":"SessionEnd","reason":"exit"'

# /clear: SessionEnd (reason "clear") then a new session's SessionStart without a model,
# in the same process. The model carries over; only in that same process.
export AGENTLINE_PROCESS_NAMES=$me_comm
carry_file=$state_dir/clear-$$.model
send '"hook_event_name":"SessionStart","source":"startup","model":"claude-opus-5-5"'
send '"hook_event_name":"SessionEnd","reason":"exit"'
check 'normal exit leaves no model file' test ! -e "$carry_file"
send '"hook_event_name":"SessionStart","source":"startup","model":"claude-opus-5-5"'
send '"hook_event_name":"SessionEnd","reason":"clear"'
check '/clear keeps the model aside' test -e "$carry_file"
check 'the app sees no session meanwhile' eq "$(count_files '*.json')" 0
send '"hook_event_name":"SessionStart","source":"clear"'
check_state 'after /clear: ready' idle Ready
check 'after /clear: model carried over' eq "$(val 's["model"]')" claude-opus-5-5
check 'after /clear: model file used up' test ! -e "$carry_file"
send '"hook_event_name":"PostModelSwitch","to_model":"claude-sonnet-5-5"'
check '/model after /clear still switches' eq "$(val 's["model"]')" claude-sonnet-5-5

send '"hook_event_name":"SessionEnd","reason":"clear"'
send '"hook_event_name":"SessionStart","source":"clear","model":"claude-haiku-5-5"'
check 'a model in SessionStart wins over the kept one' eq "$(val 's["model"]')" claude-haiku-5-5
check 'kept model removed then too' test ! -e "$carry_file"
send '"hook_event_name":"SessionEnd","reason":"exit"'

# The clock stepped by an hour since the session's last event: agent_started_at, worked out from
# the boot time, no longer matches this process, but its start ticks and the boot id do.
hour_off() {   # hour_off FILE: its agent_started_at an hour later
    python3 - "$1" << 'EOF'
import datetime, json, sys
s = json.load(open(sys.argv[1]))
t = s["agent_started_at"]
when = datetime.datetime.strptime(t[:19], "%Y-%m-%dT%H:%M:%S") + datetime.timedelta(hours=1)
s["agent_started_at"] = when.strftime("%Y-%m-%dT%H:%M:%S") + t[19:]
json.dump(s, open(sys.argv[1], "w"))
EOF
}
without_ticks() {   # without_ticks FILE: as the hook wrote it before it had the two fields
    python3 -c 'import json, sys; s = json.load(open(sys.argv[1])); del s["agent_start_ticks"], s["agent_boot_id"]; json.dump(s, open(sys.argv[1], "w"))' "$1"
}
send '"hook_event_name":"SessionStart","source":"startup","model":"claude-opus-5-5"'
hour_off "$file"
send '"hook_event_name":"SessionEnd","reason":"clear"'
check '/clear: the kept model names the process by ticks and boot id' \
    eq "$(head -n 1 "$carry_file" | cut -d: -f1,3)" "ticks:$(cat /proc/sys/kernel/random/boot_id)"
send '"hook_event_name":"SessionStart","source":"clear"'
check '/clear after a clock step: model carried over' eq "$(val 's["model"]')" claude-opus-5-5
without_ticks "$file"
send '"hook_event_name":"SessionEnd","reason":"clear"'
check '/clear, a file without ticks: the start time instead' eq "$(head -n 1 "$carry_file")" "$(start_time_of $$)"
send '"hook_event_name":"SessionStart","source":"clear"'
check '/clear, a file without ticks: model carried over' eq "$(val 's["model"]')" claude-opus-5-5
send '"hook_event_name":"SessionEnd","reason":"exit"'
printf 'ticks:1:%s\nclaude-opus-5-5' "$(cat /proc/sys/kernel/random/boot_id)" > "$carry_file"
send '"hook_event_name":"SessionStart","source":"startup"'
check 'kept model with other ticks not used' eq "$(val 's["model"]')" ''
send '"hook_event_name":"SessionEnd","reason":"exit"'

# A kept model from another process that once had this pid (other start time) is ignored.
printf '2020-01-01T00:00:00.0000000Z\nclaude-opus-5-5' > "$carry_file"
send '"hook_event_name":"SessionStart","source":"startup"'
check 'kept model of another process not used' eq "$(val 's["model"]')" ''
check 'stale model file removed' test ! -e "$carry_file"
send '"hook_event_name":"SessionEnd","reason":"exit"'
unset AGENTLINE_PROCESS_NAMES

# Shapes Claude Code 2.1.353 sent on Linux (interactive; made-up values).
send '"scratchpad_dir":"/tmp/session-scratch","hook_event_name":"SessionStart","source":"startup","model":"claude-haiku-5-5"'
check_state 'live shape: session start' idle Ready
send '"scratchpad_dir":"/tmp/session-scratch","prompt_id":"0d1e2f30-4a5b-4c6d-8e9f-a0b1c2d3e4f5","permission_mode":"auto","hook_event_name":"UserPromptSubmit","prompt":"list the files"'
check 'live shape: prompt, auto mode' is_true 's["state"] == "working" and s["mode"] == "Auto mode"'
send '"scratchpad_dir":"/tmp/session-scratch","prompt_id":"0d1e2f30-4a5b-4c6d-8e9f-a0b1c2d3e4f5","permission_mode":"auto","effort":{"level":"low"},"model":"claude-haiku-5-5","context_window":{"context_window_size":200000},"hook_event_name":"PreToolUse","tool_name":"Bash","tool_input":{"command":"ls","description":"List files in current directory"},"tool_use_id":"toolu_01AbCdEfGhIjKlMnOpQrStUv"'
check_state 'live shape: Bash tool call' working 'List files in current directory'
send '"scratchpad_dir":"/tmp/session-scratch","prompt_id":"0d1e2f30-4a5b-4c6d-8e9f-a0b1c2d3e4f5","permission_mode":"auto","effort":{"level":"low"},"model":"claude-haiku-5-5","context_window":{"context_window_size":200000},"hook_event_name":"Stop","stop_hook_active":false,"last_assistant_message":"done","background_tasks":[],"session_crons":[]'
check_state 'live shape: stop' idle Done
check 'live shape: one tool call, model kept' is_true 's["turn_tool_calls"] == 1 and s["model"] == "claude-haiku-5-5"'
send '"scratchpad_dir":"/tmp/session-scratch","prompt_id":"0d1e2f30-4a5b-4c6d-8e9f-a0b1c2d3e4f5","hook_event_name":"SessionEnd","reason":"prompt_input_exit"'
check 'live shape: session end' eq "$(val 's')" '<no file>'

# ---------------------------------------------------------------- Codex
# Codex runs the hook with "--agent codex". Payloads shaped like the ones Codex sent in a
# live session (made-up values): snake_case, model and turn_id on almost every event.
echo 'Codex'
hook_args=(--agent codex)
file=$state_dir/codex-$sid.json
plain_file=$state_dir/$sid.json
export CLAUDE_PROJECT_DIR=/work/claude-project   # inherited from a Claude Code session: ignored

send '"hook_event_name":"SessionStart","source":"startup","model":"gpt-6.3-astra","permission_mode":"default"'
check_state 'codex: session start -> idle, ready' idle Ready
check 'codex: own file name, prefixed' test -e "$file" -a ! -e "$plain_file"
check 'codex: agent field' eq "$(val 's["agent"]')" codex
check 'codex: model stored' eq "$(val 's["model"]')" gpt-6.3-astra
check 'codex: project from cwd, not CLAUDE_PROJECT_DIR' eq "$(val 's["project"]')" my-project
unset CLAUDE_PROJECT_DIR

send '"hook_event_name":"UserPromptSubmit","prompt":"secret","turn_id":"t1","model":"gpt-6.3-astra","permission_mode":"default"'
check_state 'codex: prompt -> working' working Thinking
turn=$(val 's["turn_started_at"]')
check 'codex: turn id stored as prompt_id' eq "$(val 's["prompt_id"]')" t1
check 'codex: prompt text not stored' eq "$(grep -c secret "$file")" 0
send '"hook_event_name":"PreModelRequest","turn_id":"t1","model":"gpt-6.3-astra","kind":"sampling","attempt_number":1'
check_state 'codex: model request leaves the state' working Thinking
send '"hook_event_name":"PreToolUse","turn_id":"t1","model":"gpt-6.3-astra","tool_name":"Bash","tool_input":{"command":"npm test\n--watch"}'
check_state 'codex: shell command' working 'Running npm test'
send '"hook_event_name":"PostModelRequest","turn_id":"t1","model":"gpt-6.3-astra","status":"completed","error":null'
check_state 'codex: completed model request changes nothing' working 'Running npm test'

send '"hook_event_name":"PreToolUse","turn_id":"t1","model":"gpt-6.3-astra","tool_name":"apply_patch","tool_input":{"command":"*** Begin Patch\n*** Update File: src/app.py\n@@\n-a\n+b\n*** End Patch"}'
check_state 'codex: patch on one file' working 'Editing app.py'
send '"hook_event_name":"PreToolUse","turn_id":"t1","model":"gpt-6.3-astra","tool_name":"apply_patch","tool_input":{"command":"*** Begin Patch\n*** Add File: notes.txt\n+hi\n*** End Patch"}'
check_state 'codex: patch adding a file' working 'Writing notes.txt'
send '"hook_event_name":"PreToolUse","turn_id":"t1","model":"gpt-6.3-astra","tool_name":"apply_patch","tool_input":{"command":"*** Begin Patch\n*** Update File: /work/my-project/src/app.py\n@@\n*** Delete File: old.txt\n*** End Patch"}'
check_state 'codex: patch on several files' working 'Editing 2 files'
check 'codex: every tool call counts' eq "$(val 's["turn_tool_calls"]')" 4
check 'codex: patched files counted once each (relative and full paths)' eq "$(val 'len(s["turn_files"])')" 3

# Permission: PreToolUse, then (maybe after a model-request event) PermissionRequest.
send '"hook_event_name":"PreToolUse","turn_id":"t1","model":"gpt-6.3-astra","tool_name":"Bash","tool_input":{"command":"curl https://example.com"}'
send '"hook_event_name":"PostModelRequest","turn_id":"t1","model":"gpt-6.3-astra","status":"completed"'
send '"hook_event_name":"PermissionRequest","turn_id":"t1","model":"gpt-6.3-astra","tool_name":"Bash","tool_input":{"command":"curl https://example.com"}'
check_state 'codex: permission request -> needs you' needs_you 'Needs permission'
check 'codex: wait start recorded' is_true '"needs_you_since" in s'
send '"hook_event_name":"PreModelRequest","turn_id":"t1","model":"gpt-6.3-astra","kind":"background_compaction"'
check_state 'codex: background compaction leaves a wait' needs_you 'Needs permission'
send '"hook_event_name":"PreModelRequest","turn_id":"t1","model":"gpt-6.3-astra","kind":"sampling","agent_id":"a1","agent_type":"worker"'
check_state 'codex: a sub-agent model request leaves a wait' needs_you 'Needs permission'
send '"hook_event_name":"UserPromptSubmit","prompt":"also","turn_id":"t1","model":"gpt-6.3-astra"'
check_state 'codex: mid-turn message (same turn id) changes nothing' needs_you 'Needs permission'
check 'codex: mid-turn message keeps the clock' eq "$(val 's["turn_started_at"]')" "$turn"
send '"hook_event_name":"PostToolUse","turn_id":"t1","model":"gpt-6.3-astra","tool_name":"Bash","tool_input":{"command":"curl https://example.com"},"tool_response":"ok"'
check_state 'codex: approved tool finished -> working' working 'Running curl https://example.com'
send '"hook_event_name":"PostToolUse","turn_id":"t1","model":"gpt-6.3-astra","tool_name":"Bash","tool_input":{"command":"ls"},"tool_response":"ok"'
check_state 'codex: other tool results change nothing' working 'Running curl https://example.com'

# A long approved command: Codex calls the model ~10 s in, before PostToolUse. And a request
# Codex's own reviewer rejects: no tool runs, the next model call is the only sign.
send '"hook_event_name":"PreToolUse","turn_id":"t1","model":"gpt-6.3-astra","tool_name":"Bash","tool_input":{"command":"sleep 20"}'
send '"hook_event_name":"PermissionRequest","turn_id":"t1","model":"gpt-6.3-astra","tool_name":"Bash","tool_input":{"command":"sleep 20"}'
send '"hook_event_name":"PreModelRequest","turn_id":"t1","model":"gpt-6.3-astra","kind":"sampling","attempt_number":1'
check_state 'codex: model request after a permission request ends the wait' working Thinking
check 'codex: no wait left' is_true '"needs_you_since" not in s'
send '"hook_event_name":"PostToolUse","turn_id":"t1","model":"gpt-6.3-astra","tool_name":"Bash","tool_input":{"command":"sleep 20"},"tool_response":"ok"'
check_state 'codex: its PostToolUse then changes nothing' working Thinking
send '"hook_event_name":"PreModelRequest","turn_id":"t1","model":"gpt-6.3-astra","kind":"sampling"'
check_state 'codex: a model request while working changes nothing' working Thinking

send '"hook_event_name":"Stop","turn_id":"t1","model":"gpt-6-luna","last_assistant_message":"All done"'
check_state 'codex: stop -> done' idle Done
check 'codex: model follows the events (no event on /model)' eq "$(val 's["model"]')" gpt-6-luna

# Denying a permission prompt and Esc both fire Interrupt.
send '"hook_event_name":"UserPromptSubmit","prompt":"delete it","turn_id":"t2","model":"gpt-6-luna"'
check 'codex: new turn resets the counts' eq "$(val 's["turn_tool_calls"]')" 0
send '"hook_event_name":"PreToolUse","turn_id":"t2","model":"gpt-6-luna","tool_name":"Bash","tool_input":{"command":"rm x"}'
send '"hook_event_name":"PermissionRequest","turn_id":"t2","model":"gpt-6-luna","tool_name":"Bash","tool_input":{"command":"rm x"}'
send '"hook_event_name":"Interrupt","turn_id":"t2","model":"gpt-6-luna"'
check_state 'codex: denied -> stopped' idle Stopped
check 'codex: no wait after stopping' is_true '"needs_you_since" not in s'
send '"hook_event_name":"UserPromptSubmit","prompt":"go","turn_id":"t3","model":"gpt-6-luna"'
send '"hook_event_name":"PostModelRequest","turn_id":"t3","model":"gpt-6-luna","status":"cancelled"'
check_state 'codex: cancelled model request alone changes nothing' working Thinking
send '"hook_event_name":"Interrupt","turn_id":"t3","model":"gpt-6-luna"'
check_state 'codex: Esc -> stopped' idle Stopped

# A failed model call is Codex's API error; a retry (another model request) clears it.
send '"hook_event_name":"UserPromptSubmit","prompt":"go","turn_id":"t4","model":"gpt-6-luna"'
send '"hook_event_name":"PostModelRequest","turn_id":"t4","model":"gpt-6-luna","status":"failed","error":"stream disconnected before completion"'
check_state 'codex: failed model call -> API error' needs_you 'API error: stream disconnected before completion'
send '"hook_event_name":"PreModelRequest","turn_id":"t4","model":"gpt-6-luna","attempt_number":2'
check_state 'codex: retry -> working again' working Thinking
send '"hook_event_name":"PostModelRequest","turn_id":"t4","model":"gpt-6-luna","status":"failed","error":{"message":"model not found"}'
check_state 'codex: error given as an object' needs_you 'API error: model not found'
send '"hook_event_name":"UserPromptSubmit","prompt":"again","turn_id":"t4","model":"gpt-6-luna"'
check_state 'codex: resend after an API error starts a turn, even with the same id' working Thinking
send '"hook_event_name":"PostModelRequest","turn_id":"t4","model":"gpt-6-luna","status":"failed"'
check_state 'codex: failed without text' needs_you 'API error'

# Claude Code-only events do nothing for Codex, and Codex-only ones nothing for Claude Code.
send '"hook_event_name":"Notification","notification_type":"permission_prompt","message":"permission"'
send '"hook_event_name":"Stop","turn_id":"t4"'
send '"hook_event_name":"PostModelSwitch","to_model":"claude-opus-5-5"'
check 'codex: ignores PostModelSwitch' eq "$(val 's["model"]')" gpt-6-luna

# The process: the nearest codex (on Linux Codex runs the hook itself, seen with 0.174).
export AGENTLINE_PROCESS_NAMES=$me_comm
send '"hook_event_name":"UserPromptSubmit","prompt":"hi","turn_id":"t5"'
check 'codex: records the process id' eq "$(val 's["agent_pid"]')" $$
unset AGENTLINE_PROCESS_NAMES

send '"hook_event_name":"SessionEnd","reason":"other"'
check 'codex: session end removes its file' test ! -e "$file"

# Shapes Codex 0.174 sent on Linux, TUI and "codex exec" alike (made-up values).
tid=019b4c2e-7f10-7a21-9c3d-4e5f6a7b8c9d
send '"transcript_path":null,"hook_event_name":"SessionStart","model":"gpt-6-luna","permission_mode":"default","source":"startup"'
check_state 'codex live shape: session start (null transcript_path)' idle Ready
send "\"turn_id\":\"$tid\",\"transcript_path\":null,\"hook_event_name\":\"UserPromptSubmit\",\"model\":\"gpt-6-luna\",\"permission_mode\":\"default\",\"prompt\":\"run ls\""
send "\"kind\":\"sampling\",\"request_id\":\"5a6b7c8d-9e0f-4a1b-8c2d-3e4f5a6b7c8d\",\"attempt_number\":1,\"thread_id\":\"$sid\",\"turn_id\":\"$tid\",\"transcript_path\":null,\"model\":\"gpt-6-luna\",\"hook_event_name\":\"PreModelRequest\""
send "\"kind\":\"sampling\",\"request_id\":\"5a6b7c8d-9e0f-4a1b-8c2d-3e4f5a6b7c8d\",\"attempt_number\":1,\"thread_id\":\"$sid\",\"turn_id\":\"$tid\",\"transcript_path\":null,\"model\":\"gpt-6-luna\",\"hook_event_name\":\"PostModelRequest\",\"status\":\"completed\",\"error\":null,\"token_usage\":{\"input_tokens\":3000,\"cached_input_tokens\":0,\"cache_write_input_tokens\":0,\"output_tokens\":20,\"reasoning_output_tokens\":5,\"total_tokens\":3025},\"response_id\":\"resp_0a1b2c3d\""
check_state 'codex live shape: completed model call' working Thinking
send "\"turn_id\":\"$tid\",\"transcript_path\":null,\"hook_event_name\":\"PreToolUse\",\"model\":\"gpt-6-luna\",\"permission_mode\":\"default\",\"tool_name\":\"Bash\",\"tool_input\":{\"command\":\"ls\"},\"tool_use_id\":\"exec-6f7a8b9c-0d1e-4f2a-9b3c-4d5e6f7a8b9c\""
check_state 'codex live shape: shell command' working 'Running ls'
send "\"turn_id\":\"$tid\",\"transcript_path\":null,\"hook_event_name\":\"PostToolUse\",\"model\":\"gpt-6-luna\",\"permission_mode\":\"default\",\"tool_name\":\"Bash\",\"tool_input\":{\"command\":\"ls\"},\"tool_response\":\"a.txt\n\",\"tool_use_id\":\"exec-6f7a8b9c-0d1e-4f2a-9b3c-4d5e6f7a8b9c\""
send "\"turn_id\":\"$tid\",\"transcript_path\":null,\"hook_event_name\":\"Stop\",\"model\":\"gpt-6-luna\",\"permission_mode\":\"default\",\"stop_hook_active\":false,\"last_assistant_message\":\"done\""
check_state 'codex live shape: stop' idle Done
tid2=019b4c2f-1a2b-7c3d-8e4f-5a6b7c8d9e0f
send "\"turn_id\":\"$tid2\",\"transcript_path\":null,\"hook_event_name\":\"UserPromptSubmit\",\"model\":\"gpt-6-luna\",\"permission_mode\":\"default\",\"prompt\":\"write a poem\""
send "\"kind\":\"sampling\",\"request_id\":\"6b7c8d9e-0f1a-4b2c-9d3e-4f5a6b7c8d9e\",\"attempt_number\":1,\"thread_id\":\"$sid\",\"turn_id\":\"$tid2\",\"transcript_path\":null,\"model\":\"gpt-6-luna\",\"hook_event_name\":\"PostModelRequest\",\"status\":\"cancelled\",\"error\":null,\"token_usage\":null,\"response_id\":null"
send "\"turn_id\":\"$tid2\",\"transcript_path\":\"/home/someone/.codex/sessions/x.jsonl\",\"hook_event_name\":\"Interrupt\",\"model\":\"gpt-6-luna\",\"permission_mode\":\"default\""
check_state 'codex live shape: Esc -> stopped' idle Stopped
send '"hook_event_name":"SessionEnd","reason":"other"'
check 'codex live shape: session end' test ! -e "$file"

# Codex 0.177 (Windows) runs hooks in a shared daemon, not in the terminal's codex, so the hook
# finds the terminal by elimination. Here this shell poses as the daemon (by its exe's folder)
# and copies of the shell named agentline-term pose as Codex terminals.
shell_exe=$(readlink /proc/$$/exe)
cp "$shell_exe" "$work/agentline-term"
export AGENTLINE_PROCESS_NAMES="$me_comm,agentline-term"
export AGENTLINE_DAEMON_PATH_PART="$(dirname "$shell_exe")/"
start_terminal() {
    "$work/agentline-term" -c 'sleep 60; :' &
    terminals+=($!)
    sleep 0.3
}
printf '{"version":1,"agent":"codex","session_id":"%s","state":"idle","action":"Done","agent_pid":%s,"agent_started_at":"2026-12-01T10:00:00.0000000Z"}\n' "$sid" $$ > "$file"
send '"hook_event_name":"UserPromptSubmit","prompt":"hi","turn_id":"d1"'
check 'codex daemon: no terminal open -> the stored daemon process is cleared' is_true '"agent_pid" not in s'

start_terminal
a=${terminals[-1]}
send '"hook_event_name":"PreToolUse","turn_id":"d1","tool_name":"Bash","tool_input":{"command":"ls"}'
check 'codex daemon: takes the open terminal, not the daemon' eq "$(val 's["agent_pid"]')" "$a"

start_terminal
b=${terminals[-1]}
printf '{"session_id":"second","cwd":"/work/other","hook_event_name":"SessionStart"}' | "$hook" --agent codex
check 'codex daemon: a second session takes the terminal nobody has' eq "$(file=$state_dir/codex-second.json val 's["agent_pid"]')" "$b"
send '"hook_event_name":"Stop","turn_id":"d1"'
check 'codex daemon: a session keeps its terminal' eq "$(val 's["agent_pid"]')" "$a"

# The clock stepped by an hour (see hour_off): a session still keeps its terminal, though a later
# one is free, and a terminal another session has is still taken.
mv "$state_dir/codex-second.json" "$work/second.json"
hour_off "$file"
send '"hook_event_name":"PreToolUse","turn_id":"d1","tool_name":"Bash","tool_input":{"command":"ls"}'
check 'codex daemon: after a clock step a session keeps its terminal' eq "$(val 's["agent_pid"]')" "$a"
without_ticks "$file"
send '"hook_event_name":"Stop","turn_id":"d1"'
check 'codex daemon: a file without ticks keeps it by its start time' eq "$(val 's["agent_pid"]')" "$a"
mv "$file" "$work/first.json"
mv "$work/second.json" "$state_dir/codex-second.json"
hour_off "$state_dir/codex-second.json"
printf '{"session_id":"third","cwd":"/work/x","hook_event_name":"SessionStart"}' | "$hook" --agent codex
check 'codex daemon: after a clock step a terminal another session has is not free' \
    eq "$(file=$state_dir/codex-third.json val 's["agent_pid"]')" "$a"
rm -f "$state_dir/codex-third.json"
mv "$work/first.json" "$file"

printf '{"session_id":"third","cwd":"/work/x","hook_event_name":"SessionStart"}' | "$hook" --agent codex
check 'codex daemon: none free (e.g. /new) -> shares the latest-started terminal' eq "$(file=$state_dir/codex-third.json val 's["agent_pid"]')" "$b"

kill "$a"
wait "$a" 2> /dev/null
sleep 0.2
start_terminal
c=${terminals[-1]}
send '"hook_event_name":"UserPromptSubmit","prompt":"resumed","turn_id":"d2"'
check 'codex daemon: its terminal gone (resumed elsewhere) -> takes a free one' eq "$(val 's["agent_pid"]')" "$c"
rm -f "$state_dir/codex-second.json" "$state_dir/codex-third.json"
for t in "${terminals[@]}"; do kill "$t" 2> /dev/null; wait "$t" 2> /dev/null; done
terminals=()
unset AGENTLINE_PROCESS_NAMES AGENTLINE_DAEMON_PATH_PART

# The first Codex of the day starts the daemon itself, so that terminal is the daemon's
# parent, above the hook. Here a copy of the shell named agentline-tty poses as that terminal,
# and a copy named agentline-dmn under .../app-server-daemon/ (the real check, no override)
# poses as the daemon, which runs the hook. Seen live with Codex 0.177 on Windows.
mkdir -p "$work/term" "$work/codex/packages/app-server-daemon"
cp "$shell_exe" "$work/term/agentline-tty"
cp "$shell_exe" "$work/codex/packages/app-server-daemon/agentline-dmn"
printf '{"session_id":"fourth","cwd":"/work/y","hook_event_name":"SessionStart"}' > "$work/payload.json"
# The trailing ':' keeps each shell from replacing itself with its last command.
printf '"$1" "$2" "$3" "$4" "$5"\n:\n' > "$work/terminal.sh"
printf 'echo $PPID > "$1"\n"$2" --agent codex < "$3"\n:\n' > "$work/daemon.sh"
AGENTLINE_PROCESS_NAMES=agentline-tty,agentline-dmn "$work/term/agentline-tty" "$work/terminal.sh" \
    "$work/codex/packages/app-server-daemon/agentline-dmn" "$work/daemon.sh" \
    "$work/terminal-pid.txt" "$hook" "$work/payload.json"
check 'codex daemon: the terminal that started the daemon (above the hook) counts' \
    eq "$(file=$state_dir/codex-fourth.json val 's["agent_pid"]')" "$(cat "$work/terminal-pid.txt")"
rm -f "$state_dir/codex-fourth.json"
send '"hook_event_name":"SessionEnd","reason":"other"'

hook_args=(--agent claude-code)
file=$plain_file
send '"hook_event_name":"UserPromptSubmit","prompt":"hi"'
send '"hook_event_name":"PostModelRequest","status":"failed"'
check_state 'claude code ignores Codex-only events (--agent claude-code works too)' working Thinking
send '"hook_event_name":"SessionEnd","reason":"exit"'

# ---------------------------------------------------------------- Antigravity
# Antigravity's CLI runs "--agent antigravity --event <Event>": camelCase payloads, the tool in
# toolCall (shaped like agy 1.6.4's on Windows; made-up values). It must print an answer.
echo 'Antigravity'
cid=aaaaaaaa-1111-2222-3333-444444444444
child=bbbbbbbb-1111-2222-3333-444444444444
file=$state_dir/antigravity-$cid.json
agy_out=$work/agy-out
# send_agy EVENT FIELDS [CONVERSATION [ROOT]]
send_agy() {
    local conv=${3:-$cid}
    printf '{"conversationId":"%s","rootConversationId":"%s","cwd":"%s","workspacePaths":["%s"],"modelName":"gemini-helium-low","lastUserInput":"secret prompt text","transcriptPath":"/home/someone/ignored.jsonl","hookEventName":"%s"%s}' \
        "$conv" "${4:-$conv}" "$cwd" "$cwd" "$1" "${2:+,$2}" | "$hook" --agent antigravity --event "$1" > "$agy_out"
    local rc=$?
    if [ $rc -ne 0 ]; then echo "hook exited with $rc"; exit 1; fi
}
agy_stop() { echo '"executionNum":0,"terminationReason":"'"$1"'","error":"'"${3:-}"'","fullyIdle":'"${2:-true}"',"continuationActive":false'; }

send_agy PreToolUse '"toolCall":{"id":"c1","name":"read_file","args":{"Path":"/work/my-project/a.py"}}'
check 'agy: PreToolUse prints allow' eq "$(cat "$agy_out")" '{"decision":"allow"}'
rm -f "$file"
check 'agy: garbage input still prints allow' eq "$(echo 'not json' | "$hook" --agent antigravity --event PreToolUse)" '{"decision":"allow"}'
check 'agy: other events print {}' eq "$(echo '' | "$hook" --agent antigravity --event Stop)" '{}'

export AGENTLINE_PROCESS_NAMES=$me_comm
send_agy SessionStart ''
check_state 'agy: session start -> idle, ready' idle Ready
check 'agy: agent, model, project' is_true 's["agent"] == "antigravity" and s["model"] == "gemini-helium-low" and s["project"] == "my-project"'
check 'agy: records the process id' eq "$(val 's["agent_pid"]')" $$
check 'agy: prompt text and transcript path not stored' eq "$(grep -c 'secret\|ignored' "$file")" 0
send_agy PreInvocation '"invocationNum":0'
check_state 'agy: first model call -> working' working Thinking
turn=$(val 's["turn_started_at"]')
send_agy PreToolUse '"toolCall":{"id":"c2","name":"edit_file","args":{"Path":"/work/my-project/src/app.py","Target":"a","Replacement":"b"}}'
check_state 'agy: edit_file' working 'Editing app.py'
send_agy PreToolUse '"toolCall":{"id":"c3","name":"run_command","args":{"CommandLine":"python3 -m unittest","toolSummary":"Run unit tests"}}'
check_state 'agy: run_command with its summary' working 'Run unit tests'
send_agy PreInvocation '"invocationNum":1'
check_state 'agy: a later model call changes nothing' working 'Run unit tests'
send_agy PreToolUse '"toolCall":{"id":"c4","name":"ask_question","args":{"questions":[{"question":"Which?"}]}}'
check_state 'agy: ask_question -> needs you' needs_you 'Has a question'
send_agy PostToolUse '"toolCall":{"id":"c4","name":"ask_question","args":{}},"result":"the answer","error":""'
check_state 'agy: question answered -> working' working Thinking
send_agy PreToolUse '"toolCall":{"id":"c5","name":"invoke_subagent","args":{"Prompt":"secret","Role":"README Reader"}}'
send_agy Stop "$(agy_stop NO_TOOL_CALL false)"
check_state 'agy: a Stop while a subagent runs keeps working' working 'Agent: README Reader'
send_agy SessionStart '' "$child" "$cid"
send_agy PreToolUse '"toolCall":{"id":"c6","name":"read_file","args":{"Path":"/work/my-project/README.md"}}' "$child" "$cid"
check 'agy: a subagent gets no file of its own' test ! -e "$state_dir/antigravity-$child.json"
check_state 'agy: subagent tool shows on the session' working 'Reading README.md'
send_agy Stop "$(agy_stop NO_TOOL_CALL)" "$child" "$cid"
send_agy PreInvocation '"invocationNum":0'
check 'agy: session resumes after its subagent in the same turn' is_true 's["turn_started_at"] == "'"$turn"'" and s["turn_tool_calls"] == 5'
send_agy Stop "$(agy_stop NO_TOOL_CALL)"
check_state 'agy: stop -> done' idle Done
# The session's last Stop not final, the subagent's Stop the turn's last event: that ends it.
send_agy PreInvocation '"invocationNum":0'
send_agy Stop "$(agy_stop NO_TOOL_CALL false)"
send_agy Stop "$(agy_stop NO_TOOL_CALL)" "$child" "$cid"
check_state 'agy: a subagent Stop ends a turn that waits only for it' idle Done
# The other way round: the subagent's Stop first, then the session's still says fullyIdle false.
send_agy PreInvocation '"invocationNum":0'
send_agy Stop "$(agy_stop NO_TOOL_CALL)" "$child" "$cid"
check_state 'agy: subagent done while the session works: no change yet' working Thinking
send_agy Stop "$(agy_stop NO_TOOL_CALL false)"
check_state 'agy: then the session Stop counts as final' idle Done
# A subagent killed in /agents fires nothing: the next prompt, a while later, is a new turn.
send_agy PreInvocation '"invocationNum":0'
send_agy PreToolUse '"toolCall":{"name":"invoke_subagent","args":{"Role":"Sleeper"}}'
send_agy Stop "$(agy_stop NO_TOOL_CALL false)"
sed -i 's/"updated_at":"[^"]*"/"updated_at":"2026-01-01T00:00:00.000Z"/' "$file"
send_agy PreInvocation '"invocationNum":0'
check 'agy: next prompt after a killed subagent -> new turn' is_true 's["state"] == "working" and s["turn_tool_calls"] == 0'
send_agy Stop "$(agy_stop ERROR true 'quota exceeded')"
check_state 'agy: error -> API error' needs_you 'API error: quota exceeded'
send_agy Stop "$(agy_stop MAX_INVOCATIONS)"
check_state 'agy: step limit' needs_you 'Stopped: step limit reached'
send_agy Stop "$(agy_stop USER_CANCELED)"
check_state 'agy: cancelled -> stopped' idle Stopped
# /new: a new conversation in the same agy drops the old one.
send_agy SessionStart '' cccccccc-1111-2222-3333-444444444444
check 'agy: a new conversation in the same agy drops the old one' test ! -e "$file" -a -e "$state_dir/antigravity-cccccccc-1111-2222-3333-444444444444.json"
unset AGENTLINE_PROCESS_NAMES
rm -f "$state_dir"/antigravity-*.json

hook_args=(--agent codex)
file=$state_dir/codex-$sid.json
spaces=$(printf '%40000s' '')
SECONDS=0
send '"hook_event_name":"PreToolUse","turn_id":"t9","tool_name":"apply_patch","tool_input":{"command":"*** Begin Patch\n*** Add File: a'"$spaces"'b.txt  \r\n+x\n*** End Patch"}'
check_state 'codex: patch file name with 40,000 spaces' working 'Writing a b.txt'
check 'and it is quick' [ $SECONDS -lt 5 ]
send '"hook_event_name":"SessionEnd"'
hook_args=()
file=$state_dir/$sid.json
long=$(printf '%100000s' '' | tr ' ' x)
send '"hook_event_name":"PreToolUse","prompt_id":"'"$long"'","permission_mode":"'"$long"'","cwd":"/'"$long"'","tool_name":"Write","tool_input":{"file_path":"/'"$long"'/end.txt"}'
check 'very long texts are cut' eq "$(val 'len(json.dumps(s)) < 5000 and len(s["project"]) <= 120 and len(s["cwd"]) <= 1024')" true
check 'a cut path keeps the file name' eq "$(val 's["turn_files"][0].endswith("/end.txt")')" true
send '"hook_event_name":"SessionEnd","reason":"exit"'

hook_args=(--agent someone-else)
send '"hook_event_name":"UserPromptSubmit","prompt":"hi"'
check 'unknown agent writes nothing' eq "$(count_files '*.json')" 0
hook_args=()

echo
if [ $failures -eq 0 ]; then echo 'All tests passed.'; exit 0; fi
echo "$failures test(s) failed."
exit 1
