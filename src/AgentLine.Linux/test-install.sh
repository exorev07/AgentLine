#!/usr/bin/env bash
# Tests install.sh (the Linux installer) end to end, only ever with a temporary HOME (and
# XDG_DATA_HOME inside it), never the real one: declining the prompt, a fresh install, a
# reinstall, an uninstall, uninstalling twice, with and without ~/.codex and ~/.local/bin, and a
# launcher that isn't AgentLine's. Each install really builds the hook and the app.
#
#   src/AgentLine.Linux/test-install.sh
#   DOTNET=/path/to/dotnet src/AgentLine.Linux/test-install.sh
#
# Needs bash, python3, the .NET 10 SDK and clang or gcc.

set -u
here=$(cd "$(dirname "$0")" && pwd)
root=$(cd "$here/../.." && pwd)
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 AVALONIA_TELEMETRY_OPTOUT=1
dotnet=${DOTNET:-dotnet}
dotnet_path=$(command -v "$dotnet") || { echo 'dotnet not found (set DOTNET).'; exit 1; }
# The builds reuse this machine's package cache instead of downloading into each temporary HOME.
nuget_cache=${NUGET_PACKAGES:-$HOME/.nuget/packages}

tmp=$(mktemp -d "${TMPDIR:-/tmp}/agentline-install-test-XXXXXX")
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
has() { grep -qF -- "$2" "$1"; }

# xfconf-query is a stand-in, and the panel goes by a name no process has, so a real panel is
# never changed or restarted (test.sh tests the restart).
mkdir -p "$tmp/bin"
ln -s "$here/test-xfconf-query.py" "$tmp/bin/xfconf-query"
export PATH="$tmp/bin:$PATH" FAKE_XFCONF="$tmp/xfconf.json" AGENTLINE_PANEL_PROGRAM=al-test-panel

# Runs install.sh with HOME=$home (which must be inside this test's folder), XDG_DATA_HOME in
# it, and no CODEX_HOME. Output goes to $tmp/out.txt; the exit code is returned.
install_sh() {
    case "$home" in "$tmp"/*) ;; *) echo "refusing to run with HOME=$home"; exit 1 ;; esac
    # Its own runtime folder and no display: the real AgentLine (its socket) is never reached,
    # and no app is started.
    mkdir -p "$tmp/run"
    env -u CODEX_HOME -u CLAUDE_CONFIG_DIR -u DOTNET_ROOT -u DISPLAY -u WAYLAND_DISPLAY -u XDG_CONFIG_HOME -u XDG_CACHE_HOME -u XDG_CURRENT_DESKTOP \
        HOME="$home" XDG_DATA_HOME="$home/data" XDG_RUNTIME_DIR="$tmp/run" \
        NUGET_PACKAGES="$nuget_cache" DOTNET="$dotnet_path" "$root/install.sh" "$@" > "$tmp/out.txt" 2>&1
}

# py FILE EXPR: a Python expression on the JSON in FILE (as j), printed.
py() {
    python3 -c '
import json, os, sys
j = json.load(open(sys.argv[1], encoding="utf-8"))
v = eval(sys.argv[2])
print(v if isinstance(v, str) else json.dumps(v))' "$1" "$2"
}

# Every file under a folder with its checksum and link target, to show nothing changed.
snapshot() {
    (cd "$1" && find . -printf '%p %y %l\n' | sort && find . -type f -exec md5sum {} + | sort)
}

echo 'install.sh'

home="$tmp/home one"
mkdir -p "$home/.claude" "$home/.local/bin"
cat > "$home/.claude/settings.json" << 'EOF'
{"model": "opus", "hooks": {"Stop": [{"hooks": [{"type": "command", "command": "notify-send done"}]}]}}
EOF
cp "$home/.claude/settings.json" "$tmp/original.json"
install_dir=$home/data/AgentLine
hook=$install_dir/agentline-hook
launcher=$home/.local/bin/agentline
want="'$hook'"

# Saying no changes nothing.
echo n | install_sh
check 'declined: exit code 1' eq $? 1
check 'declined: says so' has "$tmp/out.txt" 'Nothing changed.'
check 'declined: the plan named every change first' eq "$(grep -cE "Build and copy hook to: $hook|Add hooks to: +$home/.claude/settings.json \(backed up|Build the app to: +$install_dir/app|Command: +$launcher|Font for the widget: +$home/data/fonts/AgentLine|Start at login: +$home/.config/autostart/agentline.desktop$|runs on the .NET 10 runtime" "$tmp/out.txt")" 7
check 'declined: nothing written' eq "$(test -e "$home/data" && echo data)$(test -e "$home/.config" && echo config)$(cmp -s "$tmp/original.json" "$home/.claude/settings.json" && echo same)" same

# A fresh install.
install_sh -y
check 'install: exit code 0' eq $? 0
check 'install: the hook is in place and runs natively' eq "$(test -x "$hook" && file -b "$hook" | cut -d, -f1)" 'ELF 64-bit LSB pie executable'
check 'install: the app is in place' test -x "$install_dir/app/agentline"
check 'install: hooks added with the installed hook path' \
    eq "$(py "$home/.claude/settings.json" '[h["command"] for g in j["hooks"]["PreToolUse"] for h in g["hooks"]]')" "[\"$want\"]"
check 'install: other settings and hooks kept' eq "$(py "$home/.claude/settings.json" 'j["model"] == "opus" and j["hooks"]["Stop"][0]["hooks"][0]["command"] == "notify-send done" and len(j["hooks"]) == 10')" true
check 'install: settings backed up first' eq "$(ls "$home/.claude" | grep -c '^settings.json.agentline-backup-')" 1
check 'install: no ~/.codex created (Codex not installed)' test ! -e "$home/.codex"
check 'install: no Codex message' eq "$(grep -c 'Codex asks once' "$tmp/out.txt")" 0
check 'install: launcher made in ~/.local/bin' has "$launcher" '# AgentLine launcher, made by install.sh'
check 'install: the tip gives the full path while agentline is not on PATH' has "$tmp/out.txt" "Try: '$launcher' status"
# The installed pieces work together: the hook writes a session, the launcher shows it.
printf '{"session_id":"s1","cwd":"/work/demo","hook_event_name":"UserPromptSubmit","prompt":"hi"}' \
    | env -u AGENTLINE_STATE_DIR -u XDG_DATA_HOME HOME="$home" XDG_DATA_HOME="$home/data" "$hook"
check 'install: the hook writes to the installed state folder' test -e "$install_dir/state/s1.json"
status=$(env -u DOTNET_ROOT -u AGENTLINE_STATE_DIR -u XDG_CONFIG_HOME -u XDG_CACHE_HOME HOME="$home" XDG_DATA_HOME="$home/data" "$launcher" status)
check "install: the launcher runs agentline status ($status)" eq "${status%% *}" Thinking
rm -f "$install_dir/state/s1.json"
autostart=$home/.config/autostart/agentline.desktop
check 'install: starts at login (an autostart entry running the launcher)' \
    eq "$(grep -cxF "Exec=\"$launcher\"" "$autostart")$(grep -c '^Hidden=false$' "$autostart")" 11   # quoted: the path has a space
check 'install: the font for the widget' test -f "$home/data/fonts/AgentLine/JetBrainsMono-Regular.ttf"
menu_entry=$home/data/applications/agentline.desktop
check 'install: an applications menu entry that opens the settings, with the logo' \
    eq "$(grep -cxF "Exec=\"$launcher\" settings" "$menu_entry")$(grep -cxF "Icon=$install_dir/agentline.svg" "$menu_entry")" 11
check 'install: no app started without a display' eq "$(grep -c 'Started AgentLine' "$tmp/out.txt")" 0
# The launcher prints the running app's ready answer for the panel widget while it's fresh. When
# it's stale or missing (AgentLine isn't running) it prints an empty widget, without starting the
# app: here the app is swapped for a script that would leave a mark.
mv "$install_dir/app/agentline" "$tmp/real-app"
printf '#!/bin/sh\necho "$@" >> "%s"\necho from the app\n' "$tmp/app-ran" > "$install_dir/app/agentline"
chmod +x "$install_dir/app/agentline"
widget() { env -u XDG_CONFIG_HOME -u XDG_CACHE_HOME XDG_RUNTIME_DIR="$tmp/run" HOME="$home" XDG_DATA_HOME="$home/data" "$launcher" status --genmon; }
mkdir -p "$tmp/run/agentline"
echo '<txt>ready</txt>' > "$tmp/run/agentline/genmon.txt"
check 'launcher: a fresh widget answer is printed as it is' eq "$(widget)" '<txt>ready</txt>'
touch -d '10 seconds ago' "$tmp/run/agentline/genmon.txt"
check 'launcher: a stale one is not: an empty widget' eq "$(widget)" '<txt></txt>'
rm -rf "$tmp/run/agentline"
check 'launcher: none there: an empty widget' eq "$(widget)" '<txt></txt>'
# Without XDG_RUNTIME_DIR, or with one that isn't a full path, the app keeps it in its data
# folder (Instance.SocketPath), and the launcher looks there too.
mkdir -p "$home/data/AgentLine/run" "$home/.local/share/AgentLine/run"
echo '<txt>data</txt>' > "$home/data/AgentLine/run/genmon.txt"
echo '<txt>share</txt>' > "$home/.local/share/AgentLine/run/genmon.txt"
check 'launcher: no XDG_RUNTIME_DIR: the data folder' eq "$(env -u XDG_RUNTIME_DIR -u XDG_CONFIG_HOME HOME="$home" XDG_DATA_HOME="$home/data" "$launcher" status --genmon)" '<txt>data</txt>'
check 'launcher: a relative XDG_RUNTIME_DIR: the same' eq "$(env -u XDG_CONFIG_HOME XDG_RUNTIME_DIR=run HOME="$home" XDG_DATA_HOME="$home/data" "$launcher" status --genmon)" '<txt>data</txt>'
check 'launcher: no XDG_DATA_HOME either: ~/.local/share' eq "$(env -u XDG_RUNTIME_DIR -u XDG_DATA_HOME -u XDG_CONFIG_HOME HOME="$home" "$launcher" status --genmon)" '<txt>share</txt>'
rm -rf "$home/data/AgentLine/run" "$home/.local/share/AgentLine/run"
check 'launcher: none of these started the app' test ! -e "$tmp/app-ran"
# In a terminal (script gives it one) the command itself runs.
export -f widget
export tmp home launcher
check 'launcher: in a terminal the app answers' has <(SHELL=$(command -v bash) script -qec widget /dev/null < /dev/null) 'from the app'
mv -f "$tmp/real-app" "$install_dir/app/agentline"
# Turned off before a reinstall: it stays off.
env -u DOTNET_ROOT -u XDG_CONFIG_HOME -u XDG_CACHE_HOME HOME="$home" XDG_DATA_HOME="$home/data" "$launcher" --start-at-login off

# Reinstall: hooks already there, nothing in the settings changes.
cp "$home/.claude/settings.json" "$tmp/installed.json"
cp "$launcher" "$tmp/launcher"
sleep 1.1
PATH="$home/.local/bin:$PATH" install_sh -y
check 'reinstall: exit code 0' eq $? 0
check 'reinstall: the tip is plain agentline once it is on PATH' has "$tmp/out.txt" 'Try: agentline status'
check 'reinstall: settings unchanged, no new backup' \
    eq "$(cmp -s "$tmp/installed.json" "$home/.claude/settings.json" && echo same)$(ls "$home/.claude" | grep -c agentline-backup)" same1
check 'reinstall: same launcher' cmp -s "$tmp/launcher" "$launcher"
check 'reinstall: hook and app still there' test -x "$hook" -a -x "$install_dir/app/agentline"
check 'reinstall: start at login stays off' eq "$(grep -c '^Hidden=true$' "$autostart")$(grep -c 'kept as it is set' "$tmp/out.txt")" 11

# An uninstall that can't edit the hooks (settings that aren't valid JSON) stops there, and says
# what it had done by then.
mkdir -p "$home/.cache/AgentLine"
touch "$home/.cache/AgentLine/widget-0123456789ab.png"
cp "$home/.claude/settings.json" "$tmp/with-hooks.json"
echo '{ "agentline-hook": not json' > "$home/.claude/settings.json"
cat > "$FAKE_XFCONF" << EOF
{"/panels": [1], "/panels/panel-1/plugin-ids": [1, 2], "/plugins/plugin-1": "clock", "/plugins/plugin-2": "genmon",
 "/plugins/plugin-2/command": "'$launcher' status --genmon"}
EOF
install_sh --uninstall -y
check 'failed uninstall: exit code 1' eq $? 1
check 'failed uninstall: says what was done' has "$tmp/out.txt" 'AgentLine was closed if it was running and its widget was taken out of the panel; the rest of AgentLine is still installed.'
check 'failed uninstall: and that is so' eq "$(grep -c genmon "$FAKE_XFCONF")$(test -x "$install_dir/app/agentline" && test -x "$launcher" && test -e "$autostart" && test -e "$home/.cache/AgentLine" && echo there)" 0there
install_sh --uninstall -y
check 'failed uninstall: no widget there: none mentioned' has "$tmp/out.txt" 'AgentLine was closed if it was running; the rest'
cp "$tmp/with-hooks.json" "$home/.claude/settings.json"

# Uninstall, with the widget in the panel as genmon 4.2 and later know it: in xfconf, no rc file.
cat > "$FAKE_XFCONF" << EOF
{"/panels": [1], "/panels/panel-1/plugin-ids": [1, 2], "/plugins/plugin-1": "clock", "/plugins/plugin-2": "genmon",
 "/plugins/plugin-2/command": "'$launcher' status --genmon"}
EOF
sleep 1.1
install_sh --uninstall -y
check 'uninstall: exit code 0' eq $? 0
check 'uninstall: the widget found in xfconf and taken out of the panel' \
    eq "$(grep -c 'Remove the widget from the panel' "$tmp/out.txt") $(tr -d ' \n' < "$FAKE_XFCONF")" \
    '1 {"/panels":[1],"/panels/panel-1/plugin-ids":[1],"/plugins/plugin-1":"clock"}'
check 'uninstall: hooks gone, settings as they were (as JSON)' \
    eq "$(py "$home/.claude/settings.json" "j == json.load(open('$tmp/original.json'))")" true
check 'uninstall: AgentLine folder gone' test ! -e "$install_dir"
check 'uninstall: launcher gone, ~/.local/bin kept' eq "$(test -e "$launcher" && echo launcher)$(test -d "$home/.local/bin" && echo bin)" bin
check 'uninstall: the backups are kept' eq "$(ls "$home/.claude" | grep -c agentline-backup)" 2
check 'uninstall: the cached pictures gone' test ! -e "$home/.cache/AgentLine"
check 'uninstall: login entry, menu entry and font gone' eq "$(test -e "$autostart" && echo autostart)$(test -e "$menu_entry" && echo menu)$(test -e "$home/data/fonts/AgentLine" && echo font)" ''
check 'uninstall: says to restart sessions' has "$tmp/out.txt" 'Restart any running Claude Code, Codex or Antigravity sessions.'

# Uninstalling again changes nothing.
snapshot "$home" > "$tmp/before.txt"
install_sh --uninstall -y
check 'uninstall twice: exit code 0' eq $? 0
check 'uninstall twice: says there is nothing to do' has "$tmp/out.txt" 'nothing to do'
snapshot "$home" > "$tmp/after.txt"
check 'uninstall twice: nothing changed' cmp -s "$tmp/before.txt" "$tmp/after.txt"

# With Codex installed (~/.codex exists) and no ~/.local/bin: no launcher.
home="$tmp/home codex"
mkdir -p "$home/.claude" "$home/.codex"
install_dir=$home/data/AgentLine
install_sh -y
check 'codex: exit code 0' eq $? 0
check 'codex: the plan named both files' has "$tmp/out.txt" "Add hooks to:           $home/.claude/settings.json and $home/.codex/hooks.json"
export WANT_CODEX="'$install_dir/agentline-hook' --agent codex"
check 'codex: hooks.json written with all 10 events and the installed hook path' \
    eq "$(py "$home/.codex/hooks.json" 'sorted(j["hooks"]) == sorted(["SessionStart","UserPromptSubmit","PreToolUse","PermissionRequest","PostToolUse","PreModelRequest","PostModelRequest","Stop","Interrupt","SessionEnd"]) and j["hooks"]["Stop"][0]["hooks"][0]["command"] == os.environ["WANT_CODEX"]')" true
check 'codex: asks to trust the hooks' has "$tmp/out.txt" 'Codex asks once to trust the new hooks: choose Trust all.'
check 'no ~/.local/bin: no launcher, and the plan said so' \
    eq "$(test -e "$home/.local/bin" && echo bin)$(grep -c "Command:                none ($home/.local/bin doesn't exist)" "$tmp/out.txt")" 1
install_sh --uninstall -y
check 'codex: uninstall exit code 0' eq $? 0
check 'codex: AgentLine entries gone from hooks.json, ~/.codex kept' \
    eq "$(py "$home/.codex/hooks.json" '"agentline-hook" in json.dumps(j)')$(test -d "$home/.codex" && echo dir)" falsedir
install_sh --uninstall -y
check 'codex: uninstall twice says nothing to do' eq "$?$(grep -c 'nothing to do' "$tmp/out.txt")" 01

# With Antigravity's CLI installed (~/.gemini/antigravity-cli exists): its hooks file too, in
# AgentLine's own group; another group in that file is kept.
home="$tmp/home antigravity"
mkdir -p "$home/.claude" "$home/.gemini/antigravity-cli" "$home/.gemini/config"
cat > "$home/.gemini/config/hooks.json" << 'EOF'
{"other": {"Stop": [{"type": "command", "command": "echo other"}]}}
EOF
install_dir=$home/data/AgentLine
install_sh -y
check 'antigravity: exit code 0' eq $? 0
check 'antigravity: the plan named both files' has "$tmp/out.txt" "Add hooks to:           $home/.claude/settings.json and $home/.gemini/config/hooks.json"
export WANT_AGY="'$install_dir/agentline-hook' --agent antigravity --event Stop"
check 'antigravity: hooks.json has the agentline group with all 5 events, other group kept' \
    eq "$(py "$home/.gemini/config/hooks.json" 'sorted(j["agentline"]) == sorted(["SessionStart","PreInvocation","PreToolUse","PostToolUse","Stop"]) and j["agentline"]["Stop"][0]["command"] == os.environ["WANT_AGY"] and j["other"]["Stop"][0]["command"] == "echo other"')" true
install_sh --uninstall -y
check 'antigravity: uninstall exit code 0' eq $? 0
check 'antigravity: agentline group gone, other group kept' \
    eq "$(py "$home/.gemini/config/hooks.json" '"agentline-hook" not in json.dumps(j) and "other" in j')" true

# A ~/.local/bin/agentline that isn't AgentLine's is never touched.
home="$tmp/home other launcher"
mkdir -p "$home/.claude" "$home/.local/bin"
printf '#!/bin/sh\necho somebody else\n' > "$home/.local/bin/agentline"
cp "$home/.local/bin/agentline" "$tmp/other"
install_sh -y
check 'foreign launcher: install exit code 0, said it was left alone' eq "$?$(grep -c "isn't AgentLine's; left alone" "$tmp/out.txt")" 01
check 'foreign launcher: untouched by install' cmp -s "$tmp/other" "$home/.local/bin/agentline"
install_sh --uninstall -y
check 'foreign launcher: untouched by uninstall' cmp -s "$tmp/other" "$home/.local/bin/agentline"

echo
if [ $failures -eq 0 ]; then echo 'All tests passed.'; exit 0; fi
echo "$failures test(s) failed."
exit 1
