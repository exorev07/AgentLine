#!/bin/sh
# A stand-in for xfce4-panel, for test.sh: run under the name the tests give in
# AGENTLINE_PANEL_PROGRAM, so its processes carry that name and a real panel is never counted,
# restarted or started. Each run is logged to $FAKE_PANEL_LOG; $FAKE_PANEL_PIDS lists the running
# ones.
#   (no options)  a running panel, until it is killed
#   -r            a restart: the running panel ends and a new one starts, or, with
#                 FAKE_PANEL_LOSE set, none does (XFCE's restart sometimes loses the panel)
echo "${1:-start}" >> "$FAKE_PANEL_LOG"
if [ "$1" = -r ]; then
    for pid in $(cat "$FAKE_PANEL_PIDS" 2> /dev/null); do kill -9 "$pid" 2> /dev/null; done
    : > "$FAKE_PANEL_PIDS"
    [ -n "${FAKE_PANEL_LOSE:-}" ] || setsid "$0" < /dev/null > /dev/null 2>&1 &
    exit 0
fi
echo $$ >> "$FAKE_PANEL_PIDS"
# A loop, not exec sleep: the process must keep this script's name.
while :; do sleep 1; done
