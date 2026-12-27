#!/usr/bin/env bash
# Installs (or removes) AgentLine on Linux from source: its hooks for Claude Code, Codex and Antigravity and
# the agentline command. The Linux counterpart of install.ps1.
#
#   1. Builds the hook (hooks/linux: the .NET 10 SDK compiles it ahead of time to one native
#      file) and copies it to ~/.local/share/AgentLine/agentline-hook ($XDG_DATA_HOME/AgentLine
#      when that is set), so the hooks keep working even if this repo is moved or deleted.
#   2. Publishes the app (src/AgentLine.Linux) to ~/.local/share/AgentLine/app/ and, when
#      ~/.local/bin exists, puts an agentline launcher there. The app runs on the .NET 10
#      runtime, which comes with the SDK that builds it; the launcher points at that runtime.
#      (The hook needs no runtime.) Its font for the panel widget, JetBrains Mono, goes to
#      ~/.local/share/fonts/AgentLine/. It starts at login (~/.config/autostart/agentline.desktop;
#      a reinstall keeps it off if you turned it off) and is started at the end, taking over
#      from one already running. An "AgentLine" entry in the applications menu opens its
#      settings (~/.local/share/applications/agentline.desktop).
#   3. Adds AgentLine's hook entries to ~/.claude/settings.json, when Codex is installed
#      (CODEX_HOME or ~/.codex exists) to ~/.codex/hooks.json, and when Antigravity is
#      installed (~/.gemini/antigravity, antigravity-cli or antigravity-ide exists) to
#      ~/.gemini/config/hooks.json, leaving every other setting and every other hook as it is. The app does this (agentline --install-hooks, see
#      src/AgentLine/HookSetup.cs), the same code as on Windows. When a file changes, the
#      original is backed up next to it first (<file>.agentline-backup-<time>); when
#      AgentLine's hooks are already in place it is left alone. A settings file that is a
#      symlink stays one. Codex asks once to trust the new hooks: choose Trust all.
#
# The widget in the XFCE panel is a Generic Monitor plugin: `agentline panel-widget add` puts
# it there (this script doesn't change the panel, it says how).
# It shows what it will change and asks before writing.
# Running it again is safe: old AgentLine entries are replaced, never duplicated.
#
# Options:
#   --uninstall              Close AgentLine, remove its hook entries, its login entry, the
#                            agentline launcher, its widget from the panel, its font, its
#                            pictures in ~/.cache/AgentLine and the whole AgentLine folder
#                            (hook, app, settings and session state).
#                            The .agentline-backup-* copies next to the settings files are kept.
#   -y, --yes                Don't ask for confirmation.
#   --settings-path FILE     Claude Code settings file to edit. Defaults to settings.json in
#                            CLAUDE_CONFIG_DIR or ~/.claude; mainly for testing.
#   --codex-hooks-path FILE  Codex hooks file to edit. Defaults to hooks.json in CODEX_HOME or
#                            ~/.codex; mainly for testing. Only edited when its folder exists
#                            (install) or the file exists (uninstall).
#   --antigravity-hooks-path FILE
#                            Antigravity hooks file to edit. Defaults to
#                            ~/.gemini/config/hooks.json; mainly for testing. Only edited when
#                            Antigravity is installed (one of its folders two levels up)
#                            or the file exists (uninstall).
# Environment: DOTNET=/path/to/dotnet for a dotnet that isn't on PATH.
#
#   ./install.sh
#   ./install.sh --uninstall

set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)

uninstall=0
yes=0
settings_path=${CLAUDE_CONFIG_DIR:-$HOME/.claude}/settings.json
codex_hooks_path=${CODEX_HOME:-$HOME/.codex}/hooks.json
antigravity_hooks_path=$HOME/.gemini/config/hooks.json
while [ $# -gt 0 ]; do
    case $1 in
        --uninstall) uninstall=1 ;;
        -y | --yes) yes=1 ;;
        --settings-path) settings_path=${2:?--settings-path needs a file}; shift ;;
        --codex-hooks-path) codex_hooks_path=${2:?--codex-hooks-path needs a file}; shift ;;
        --antigravity-hooks-path) antigravity_hooks_path=${2:?--antigravity-hooks-path needs a file}; shift ;;
        -h | --help) sed -n '2,/^$/s/^# \{0,1\}//p' "$0"; exit 0 ;;
        *) echo "Unknown option: $1 (see the top of install.sh)" >&2; exit 2 ;;
    esac
    shift
done

# Where AgentLine keeps its files: where .NET puts LocalApplicationData on Linux, which is
# where the app and the hook look. XDG_DATA_HOME counts only as an absolute path, as in .NET.
case ${XDG_DATA_HOME:-} in
    /*) data_home=$XDG_DATA_HOME ;;
    *) data_home=$HOME/.local/share ;;
esac
install_dir=$data_home/AgentLine
installed_hook=$install_dir/agentline-hook
app_dir=$install_dir/app
app_exe=$app_dir/agentline
bin_dir=$HOME/.local/bin
launcher=$bin_dir/agentline
config_home=$HOME/.config
case ${XDG_CONFIG_HOME:-} in /*) config_home=$XDG_CONFIG_HOME ;; esac
autostart_file=$config_home/autostart/agentline.desktop
font_dir=$data_home/fonts/AgentLine
# The pictures the app draws (the widget, the logos): Logos.cs, CacheFolder.
cache_home=$HOME/.cache
case ${XDG_CACHE_HOME:-} in /*) cache_home=$XDG_CACHE_HOME ;; esac
cache_dir=$cache_home/AgentLine
app_menu_file=$data_home/applications/agentline.desktop
# The launcher's second line; how this script knows a launcher is its own.
launcher_mark='# AgentLine launcher, made by install.sh (./install.sh --uninstall removes it).'

case $install_dir in
    /*/AgentLine) ;;
    *) echo "Error: odd install folder '$install_dir' (is HOME set?)." >&2; exit 1 ;;
esac

# ---------------------------------------------------------------- helpers

die() { echo "Error: $*" >&2; exit 1; }

# Whether to edit Codex's hooks file: when Codex is installed (its folder exists), or, to
# remove, when the file is there. The same rule as HookSetup.cs uses on its own.
codex_applies() {
    if [ "$1" = install ]; then [ -d "$(dirname "$codex_hooks_path")" ]; else [ -e "$codex_hooks_path" ]; fi
}

# Whether to edit Antigravity's hooks file: when Antigravity is installed (one of the folders
# its CLI, app or IDE keep in ~/.gemini, two levels above config/hooks.json), or, to remove,
# when the file is there. The same rule as HookSetup.cs uses on its own.
antigravity_applies() {
    if [ "$1" = install ]; then
        local gemini_home
        gemini_home=$(dirname "$(dirname "$antigravity_hooks_path")")
        [ -d "$gemini_home/antigravity" ] || [ -d "$gemini_home/antigravity-cli" ] \
            || [ -d "$gemini_home/antigravity-ide" ]
    else
        [ -e "$antigravity_hooks_path" ]
    fi
}

# The hook files this run edits, for the messages: "a", "a and b" or "a, b and c".
hook_files() {
    local files=("$settings_path")
    if codex_applies "$1"; then files+=("$codex_hooks_path"); fi
    if antigravity_applies "$1"; then files+=("$antigravity_hooks_path"); fi
    case ${#files[@]} in
        1) echo "${files[0]}" ;;
        2) echo "${files[0]} and ${files[1]}" ;;
        *) echo "${files[0]}, ${files[1]} and ${files[2]}" ;;
    esac
}

# Runs the app to add or remove the hooks (HookSetup.cs). Naming the files makes the app edit
# only those, so Codex's and Antigravity's are passed only when they apply. On failure the reason is in error.log.
hook_setup() {
    local exe=$1 mode=$2
    local args=("--$mode-hooks" --settings-path "$settings_path")
    if codex_applies "$mode"; then args+=(--codex-hooks-path "$codex_hooks_path"); fi
    if antigravity_applies "$mode"; then args+=(--antigravity-hooks-path "$antigravity_hooks_path"); fi
    DOTNET_ROOT=$dotnet_root "$exe" "${args[@]}"
}

launcher_is_ours() { [ -f "$launcher" ] && grep -qxF "$launcher_mark" "$launcher"; }

# Whether the widget is in the panel: a Generic Monitor with our command, in its rc file (genmon
# up to 4.1) or in xfconf (from 4.2). The same rule as PanelWidget.cs.
panel_widget_there() {
    grep -lsE 'agentline.*status --genmon' "$config_home"/xfce4/panel/genmon-*.rc > /dev/null 2>&1 && return 0
    command -v xfconf-query > /dev/null 2>&1 || return 1
    # No grep -q: it stops reading early, which pipefail would count as a failure.
    xfconf-query -c xfce4-panel -lv 2> /dev/null \
        | grep -E '^/plugins/plugin-[0-9]+/command .*agentline.*status --genmon' > /dev/null
}

# A path as one shell word: in single quotes, each ' written as '\''.
quoted() { printf "'%s'" "${1//\'/\'\\\'\'}"; }

confirm() {
    [ $yes -eq 1 ] && return 0
    local answer=''
    read -r -p "$1 [y/N] " answer || true
    [[ $answer =~ ^([yY]|[yY][eE][sS])$ ]]
}

# ---------------------------------------------------------------- uninstall

if [ $uninstall -eq 1 ]; then
    hooks_there=0
    for f in "$settings_path" "$codex_hooks_path" "$antigravity_hooks_path"; do
        if [ -f "$f" ] && grep -qF agentline-hook "$f"; then hooks_there=1; fi
    done
    panel_widget=0
    if panel_widget_there; then panel_widget=1; fi
    if [ ! -e "$install_dir" ] && ! launcher_is_ours && [ $hooks_there -eq 0 ] \
        && [ ! -e "$autostart_file" ] && [ ! -e "$font_dir" ] && [ ! -e "$app_menu_file" ] \
        && [ ! -e "$cache_dir" ] && [ $panel_widget -eq 0 ]; then
        echo 'AgentLine is not installed here; nothing to do.'
        exit 0
    fi

    echo 'AgentLine uninstall'
    echo '  Close AgentLine if it is running'
    echo "  Remove AgentLine's hooks from: $(hook_files remove) (backed up first)"
    if [ -e "$autostart_file" ]; then echo "  Remove the login entry:        $autostart_file"; fi
    if [ -e "$app_menu_file" ]; then echo "  Remove the menu entry:         $app_menu_file"; fi
    if [ $panel_widget -eq 1 ]; then echo '  Remove the widget from the panel'; fi
    if [ -e "$font_dir" ]; then echo "  Remove the font:               $font_dir"; fi
    if [ -e "$cache_dir" ]; then echo "  Remove its cached pictures:    $cache_dir"; fi
    if launcher_is_ours; then echo "  Remove the command:            $launcher"; fi
    echo "  Folder to delete:              $install_dir (app, hook, settings and session state)"
    echo "  Kept:                          the .agentline-backup-* copies next to the settings files"
    if ! confirm 'Go ahead?'; then echo 'Nothing changed.'; exit 1; fi

    # The runtime the app was built with (written at install); else whatever dotnet is around.
    dotnet_root=${DOTNET_ROOT:-}
    if [ -f "$app_dir/dotnet-root" ]; then dotnet_root=$(cat "$app_dir/dotnet-root"); fi
    so_far='AgentLine was closed if it was running'   # what is done, should a later step fail
    if [ -x "$app_exe" ]; then
        DOTNET_ROOT=$dotnet_root "$app_exe" --exit || true
        if [ $panel_widget -eq 1 ]; then
            if DOTNET_ROOT=$dotnet_root "$app_exe" panel-widget remove; then
                so_far="$so_far and its widget was taken out of the panel"
                panel_widget=0
            fi
        fi
    fi
    if [ $panel_widget -eq 1 ]; then
        echo "Warning: the widget is still in the panel: remove it there by hand (right-click it)." >&2
    fi
    if [ ! -x "$app_exe" ]; then
        if [ $hooks_there -eq 1 ]; then
            echo "Warning: the app isn't at $app_exe, so its hooks were not removed: delete the entries naming agentline-hook from $(hook_files remove) by hand." >&2
        fi
    else
        files=$(hook_files remove)   # before the removal, while Codex's file still counts
        if hook_setup "$app_exe" remove; then
            echo "Removed the hooks from $files (if any were there)."
        else
            die "Could not remove all the hooks from $files (reason in $install_dir/error.log). $so_far; the rest of AgentLine is still installed. Fix that and run this again."
        fi
    fi
    if launcher_is_ours; then rm -f -- "$launcher"; fi
    rm -f -- "$autostart_file" "$app_menu_file"
    rm -rf -- "$font_dir" "$cache_dir"
    rm -rf -- "$install_dir"
    echo 'Done. Restart any running Claude Code, Codex or Antigravity sessions.'
    exit 0
fi

# ---------------------------------------------------------------- install

dotnet=${DOTNET:-dotnet}
command -v "$dotnet" > /dev/null 2>&1 \
    || die 'dotnet was not found. Install the .NET 10 SDK to build AgentLine, then run this again.'
"$dotnet" --list-sdks 2> /dev/null | grep -q '^10\.' \
    || die 'The .NET 10 SDK was not found. Install it to build AgentLine, then run this again.'
dotnet_root=$(dirname "$(readlink -f "$(command -v "$dotnet")")")
case $(uname -m) in
    x86_64) rid=linux-x64 ;;
    aarch64 | arm64) rid=linux-arm64 ;;
    *) die "No build set up for $(uname -m)." ;;
esac
# Compiling the hook ahead of time links it with clang, or gcc when there is no clang.
linker=()
if ! command -v clang > /dev/null 2>&1; then
    command -v gcc > /dev/null 2>&1 || die 'Building the hook needs clang or gcc. Install one, then run this again.'
    linker=(-p:CppCompilerAndLinker=gcc)
fi

make_launcher=0
echo 'AgentLine install'
echo "  Build and copy hook to: $installed_hook"
echo "  Add hooks to:           $(hook_files install) (backed up first; left as is if already there)"
echo "  Build the app to:       $app_dir"
if [ ! -d "$bin_dir" ]; then
    echo "  Command:                none ($bin_dir doesn't exist); run $app_exe"
elif [ -e "$launcher" ] && ! launcher_is_ours; then
    echo "  Command:                none ($launcher is there and isn't AgentLine's; left alone)"
else
    make_launcher=1
    echo "  Command:                $launcher"
fi
echo "  Font for the widget:    $font_dir"
if [ -e "$autostart_file" ]; then
    echo "  Start at login:         $autostart_file (kept as it is set)"
else
    echo "  Start at login:         $autostart_file"
fi
echo "  Applications menu:      $app_menu_file (opens the settings)"
if [ -n "${DISPLAY:-}${WAYLAND_DISPLAY:-}" ]; then echo '  Then start AgentLine (closing one already running)'; fi
echo "  The app runs on the .NET 10 runtime in $dotnet_root"
echo '  (part of the SDK that builds it; keep it installed). The hook needs no runtime.'
echo ''
if ! confirm 'Go ahead?'; then echo 'Nothing changed.'; exit 1; fi

# Avalonia's build step sends its makers usage data unless told not to.
export AVALONIA_TELEMETRY_OPTOUT=1

# Build first, into a temporary folder, so a failed build changes nothing.
staging=$(mktemp -d "${TMPDIR:-/tmp}/agentline-publish-XXXXXX")
trap 'rm -rf -- "$staging"' EXIT
echo 'Building the app...'
# BaseOutputPath moves the build's bin folder into the temporary folder too. For this machine's
# architecture only: without -r the app carries every platform's native libraries (563 MB, not 24).
"$dotnet" publish "$here/src/AgentLine.Linux" -c Release -r "$rid" --self-contained false -o "$staging/app" \
    "-p:BaseOutputPath=$staging/bin/app" --nologo -v quiet \
    || die "dotnet publish failed (exit code $?). Nothing was installed."
echo 'Building the hook...'
"$dotnet" publish "$here/hooks/linux/agentline-hook.csproj" -c Release -r "$rid" ${linker[@]+"${linker[@]}"} \
    -o "$staging/hook" "-p:BaseOutputPath=$staging/bin/hook" --nologo -v quiet \
    || die "dotnet publish failed for the hook (exit code $?). Nothing was installed."

# Copied in under another name, then renamed over the old one: a hook running right now keeps
# its file, and no agent ever finds half a file.
mkdir -p "$install_dir"
cp "$staging/hook/agentline-hook" "$installed_hook.new"
chmod 755 "$installed_hook.new"
mv -f "$installed_hook.new" "$installed_hook"

if ! hook_setup "$staging/app/agentline" install; then
    die "Could not add the hooks to $(hook_files install) (reason in $install_dir/error.log). The app was not replaced."
fi

rm -rf -- "$app_dir"
cp -R "$staging/app" "$app_dir"
# Where the runtime is, for the launcher and for --uninstall.
printf '%s\n' "$dotnet_root" > "$app_dir/dotnet-root"

if [ $make_launcher -eq 1 ]; then
    {
        echo '#!/bin/sh'
        echo "$launcher_mark"
        echo "# Runs agentline from $app_dir on the .NET runtime it was built with."
        echo '# The panel widget asks for "status --genmon" every second. While AgentLine runs it'
        echo '# keeps the answer ready (in memory, $XDG_RUNTIME_DIR, or its data folder without one),'
        echo '# so print that. With no fresh answer AgentLine is not running: show nothing. Neither'
        echo '# starts .NET. In a terminal the command always runs.'
        echo 'if [ "$#" -eq 2 ] && [ "$1" = status ] && [ "$2" = --genmon ] && [ ! -t 1 ]; then'
        echo '    # The same folder the app picks (Instance.SocketPath, and .NET'"'"'s data folder).'
        echo '    case ${XDG_RUNTIME_DIR:-} in'
        echo '        /*) f=$XDG_RUNTIME_DIR/agentline/genmon.txt ;;'
        echo '        *) case ${XDG_DATA_HOME:-} in /*) d=$XDG_DATA_HOME ;; *) d=$HOME/.local/share ;; esac'
        echo '           f=$d/AgentLine/run/genmon.txt ;;'
        echo '    esac'
        echo '    if [ -n "$(find "$f" -newermt "3 seconds ago" 2> /dev/null)" ]; then cat "$f"; else echo "<txt></txt>"; fi'
        echo '    exit 0'
        echo 'fi'
        echo "DOTNET_ROOT=$(quoted "$dotnet_root") exec $(quoted "$app_exe") \"\$@\""
    } > "$launcher.new"
    chmod 755 "$launcher.new"
    mv -f "$launcher.new" "$launcher"
fi

mkdir -p "$font_dir"
cp "$here/src/AgentLine/Assets/Fonts/JetBrainsMono-Regular.ttf" "$here/src/AgentLine/Assets/Licenses/JetBrainsMono-OFL.txt" "$font_dir/"
if command -v fc-cache > /dev/null 2>&1; then fc-cache "$font_dir" > /dev/null 2>&1 || true; fi

# On unless it was turned off before (the entry says Hidden=true): a reinstall keeps the choice.
login=on
if [ -f "$autostart_file" ] && grep -qx 'Hidden=true' "$autostart_file"; then login=off; fi
DOTNET_ROOT=$dotnet_root "$app_exe" --start-at-login $login

# The applications menu's entry (opens the settings), with AgentLine's logo.
cp "$here/src/AgentLine/Assets/Icons/logo.svg" "$install_dir/agentline.svg"
DOTNET_ROOT=$dotnet_root "$app_exe" --app-menu-entry on

started=0
if [ -n "${DISPLAY:-}${WAYLAND_DISPLAY:-}" ]; then
    # Detached from this terminal; a running AgentLine hands over to it.
    DOTNET_ROOT=$dotnet_root setsid "$app_exe" > /dev/null 2>&1 < /dev/null &
    started=1
fi

echo 'Installed AgentLine.'
if [ $started -eq 1 ]; then
    if [ $login = on ]; then echo 'Started AgentLine. It starts at login (turn that off in its menu or settings).'
    else echo "Started AgentLine. It doesn't start at login (turn that on in its menu or settings)."; fi
fi
echo 'New Claude Code, Codex and Antigravity sessions will pick up the hooks (restart running ones).'
if codex_applies install; then echo 'Codex asks once to trust the new hooks: choose Trust all.'; fi
echo "State files appear in: $install_dir/state"
# The command to type for the tips below. Plain agentline only when this terminal finds the
# launcher: ~/.local/bin, when it was only just made, is not on PATH until the next login.
if [ $make_launcher -eq 0 ]; then
    command="DOTNET_ROOT=$(quoted "$dotnet_root") $(quoted "$app_exe")"
elif [ "$(command -v agentline || true)" -ef "$launcher" ]; then
    command=agentline
else
    command=$(quoted "$launcher")
fi
if [ -n "${XDG_CURRENT_DESKTOP:-}" ] && [[ ${XDG_CURRENT_DESKTOP} == *XFCE* ]]; then
    echo "To show the widget in the panel (with xfce4-genmon-plugin): $command panel-widget add"
fi
echo "Try: $command status   (add --json for Waybar)"
