# Builds agentline-hook.exe, runs it against sample Claude Code, Codex and Antigravity events and checks
# the state files it writes. Uses a temporary state folder, so it never touches real state.
#
#   powershell -ExecutionPolicy Bypass -File hooks\test-hook.ps1

$ErrorActionPreference = 'Stop'
# Pipe text to the hook as UTF-8, the way Claude Code does. (Windows PowerShell 5.1
# would otherwise send it as ASCII and turn non-English characters into '?'.)
$OutputEncoding = New-Object Text.UTF8Encoding $false

& (Join-Path $PSScriptRoot 'build.ps1')
$hook = Join-Path $PSScriptRoot 'bin\agentline-hook.exe'
$stateDir = Join-Path ([IO.Path]::GetTempPath()) "agentline-test-$PID"
$env:AGENTLINE_STATE_DIR = $stateDir
$env:CLAUDE_PROJECT_DIR = $null

$sid = '11111111-2222-3333-4444-555555555555'
$cwd = 'C:\work\my-project'
$file = Join-Path $stateDir "$sid.json"
$failures = 0
$hookArgs = @()   # '--agent', 'codex' for the Codex tests

function Send-Event([hashtable]$evt) {
    $base = @{ session_id = $sid; cwd = $cwd; transcript_path = 'C:\ignored.jsonl' }
    foreach ($k in $evt.Keys) { $base[$k] = $evt[$k] }
    $json = $base | ConvertTo-Json -Depth 5 -Compress
    $json | & $hook @hookArgs
    if ($LASTEXITCODE -ne 0) { throw "hook exited with $LASTEXITCODE" }
}

function Get-State { if (Test-Path $file) { Get-Content $file -Raw -Encoding UTF8 | ConvertFrom-Json } }

function Assert-State([string]$name, [string]$state, [string]$action) {
    $s = Get-State
    $ok = $s -and $s.state -eq $state -and $s.action -eq $action
    if ($ok) { Write-Host "  ok    $name" -ForegroundColor Green }
    else {
        $script:failures++
        $got = if ($s) { "$($s.state) / $($s.action)" } else { '(no file)' }
        Write-Host "  FAIL  $name  expected '$state / $action', got '$got'" -ForegroundColor Red
    }
}

function Assert-True([string]$name, [bool]$cond) {
    if ($cond) { Write-Host "  ok    $name" -ForegroundColor Green }
    else { $script:failures++; Write-Host "  FAIL  $name" -ForegroundColor Red }
}

try {
    Write-Host 'AgentLine hook tests'

    Send-Event @{ hook_event_name = 'UserPromptSubmit'; prompt = 'secret prompt text' }
    Assert-State 'prompt submit -> working' 'working' 'Thinking'
    $first = Get-State
    Assert-True 'project is the folder name' ($first.project -eq 'my-project')
    Assert-True 'prompt text is not stored' (-not ((Get-Content $file -Raw).Contains('secret prompt')))
    Assert-True 'transcript path is not stored' (-not ((Get-Content $file -Raw).Contains('ignored.jsonl')))

    Start-Sleep -Milliseconds 50
    Send-Event @{ hook_event_name = 'PreToolUse'; tool_name = 'Edit'; tool_input = @{ file_path = 'C:\work\my-project\src\auth.ts' } }
    Assert-State 'Edit' 'working' 'Editing auth.ts'
    Assert-True 'turn start kept across tool calls' ((Get-State).turn_started_at -eq $first.turn_started_at)

    Send-Event @{ hook_event_name = 'PreToolUse'; tool_name = 'Read'; tool_input = @{ file_path = '/home/x/README.md' } }
    Assert-State 'Read (forward slashes)' 'working' 'Reading README.md'

    Send-Event @{ hook_event_name = 'PreToolUse'; tool_name = 'Bash'; tool_input = @{ command = "npm test`n--watch" } }
    Assert-State 'Bash without description' 'working' 'Running npm test'

    Send-Event @{ hook_event_name = 'PreToolUse'; tool_name = 'Bash'; tool_input = @{ command = 'npm test'; description = 'Run unit tests' } }
    Assert-State 'Bash with description' 'working' 'Run unit tests'

    # Secrets are hidden in the action (all made up). The last ones must stay as they are.
    $secrets = @(
        @('curl -H ''Authorization: Bearer abc.def'' https://x.io', 'curl -H ''Authorization: Bearer ***'' https://x.io'),
        @('curl -H "Authorization: Basic dXNlcg==" https://x.io', 'curl -H "Authorization: Basic ***" https://x.io'),
        @('curl -H "X-Api-Key: abc" https://x.io', 'curl -H "X-Api-Key: ***" https://x.io'),
        @('curl -H "Authorization: Bearer $TOKEN" https://x.io', 'curl -H "Authorization: Bearer $TOKEN" https://x.io'),
        @('DB_PASSWORD=hunter2 npm start', 'DB_PASSWORD=*** npm start'),
        @('$env:API_KEY = "a b c"; npm start', '$env:API_KEY = ***; npm start'),
        @('deploy --token abc --region eu', 'deploy --token *** --region eu'),
        @('deploy --password=abc --region eu', 'deploy --password=*** --region eu'),
        @('curl -u bob:hunter2 https://x.io', 'curl -u bob:*** https://x.io'),
        @('git clone https://bob:hunter2@x.io/a.git', 'git clone https://bob:***@x.io/a.git'),
        @('curl https://x.io/a?key=abc&n=1', 'curl https://x.io/a?key=***&n=1'),
        @('echo sk-made-up-0000000000000000', 'echo ***'),
        @('echo ghp_madeup00000000000000', 'echo ***'),
        @('TOKEN=$(gh auth token) npm test', 'TOKEN=$(gh auth token) npm test'),
        @('docker login --password-stdin ghcr.io', 'docker login --password-stdin ghcr.io'),
        @('grep "password=" config.txt', 'grep "password=" config.txt'),
        @('pytest tests/test_token.py -k bearer', 'pytest tests/test_token.py -k bearer'),
        @('git log --author=bob task-1234567890123456789', 'git log --author=bob task-1234567890123456789')
    )
    foreach ($pair in $secrets) {
        Send-Event @{ hook_event_name = 'PreToolUse'; tool_name = 'Bash'; tool_input = @{ command = $pair[0] } }
        Assert-State "secrets: $($pair[1])" 'working' "Running $($pair[1])"
    }
    Send-Event @{ hook_event_name = 'PreToolUse'; tool_name = 'Bash'; tool_input = @{ command = 'x'; description = 'Test bearer authentication and token refresh' } }
    Assert-State 'secrets: a plain description stays' 'working' 'Test bearer authentication and token refresh'
    Send-Event @{ hook_event_name = 'PreToolUse'; tool_name = 'Bash'; tool_input = @{ command = ('y' * 100) + ' --token ' + ('z' * 5000) } }
    Assert-True 'secrets: hidden before the text is cut' ((Get-State).action.EndsWith('--token ***'))
    $watch = [Diagnostics.Stopwatch]::StartNew()
    foreach ($odd in ('-' * 100000), ('token' * 20000), ('://a' * 25000), ('eyJ' * 30000), ('-u ' * 30000)) {
        Send-Event @{ hook_event_name = 'PreToolUse'; tool_name = 'Bash'; tool_input = @{ command = $odd } }
    }
    Assert-True 'secrets: odd commands are quick' ($watch.Elapsed.TotalSeconds -lt 5)

    Send-Event @{ hook_event_name = 'PreToolUse'; tool_name = 'Bash'; tool_input = @{ command = ('x' * 200) } }
    $long = (Get-State).action
    Assert-True 'long action cut to 120 chars' ($long.Length -eq 120 -and $long.EndsWith([string][char]0x2026))

    Send-Event @{ hook_event_name = 'PreToolUse'; tool_name = 'Grep'; tool_input = @{ pattern = 'TODO' } }
    Assert-State 'Grep' 'working' 'Searching for TODO'

    Send-Event @{ hook_event_name = 'PreToolUse'; tool_name = 'WebFetch'; tool_input = @{ url = 'https://example.com/a/b' } }
    Assert-State 'WebFetch' 'working' 'Fetching example.com'

    Send-Event @{ hook_event_name = 'PreToolUse'; tool_name = 'mcp__github__create_issue'; tool_input = @{} }
    Assert-State 'MCP tool' 'working' 'Using github: create_issue'

    Send-Event @{ hook_event_name = 'PreToolUse'; tool_name = 'Write'; tool_input = @{ file_path = 'C:\p\caf' + [char]0xE9 + '.md' } }
    Assert-State 'non-ASCII file name' 'working' ('Writing caf' + [char]0xE9 + '.md')

    Send-Event @{ hook_event_name = 'Notification'; message = 'Claude needs your permission to use Bash' }
    Assert-State 'permission notification -> needs you' 'needs_you' 'Needs permission'

    Send-Event @{ hook_event_name = 'PreToolUse'; tool_name = 'Write'; tool_input = @{ file_path = 'x.txt' } }
    Send-Event @{ hook_event_name = 'PermissionRequest'; tool_name = 'Write'; tool_input = @{ file_path = 'x.txt' } }
    Assert-State 'permission request -> needs you at once' 'needs_you' 'Needs permission'

    Send-Event @{ hook_event_name = 'PreToolUse'; tool_name = 'Read'; tool_input = @{ file_path = 'y.txt' } }
    Send-Event @{ hook_event_name = 'Notification'; notification_type = 'auth_success'; message = 'Signed in' }
    Assert-State 'unrelated notification changes nothing' 'working' 'Reading y.txt'

    Send-Event @{ hook_event_name = 'Notification'; notification_type = 'permission_prompt'; message = 'Claude needs your permission to use Bash' }
    Assert-State 'permission_prompt notification -> needs you' 'needs_you' 'Needs permission'

    Send-Event @{ hook_event_name = 'Notification'; notification_type = 'elicitation_dialog'; message = 'An MCP server is asking for input' }
    Assert-State 'input request -> needs you' 'needs_you' 'Needs your input'

    Send-Event @{ hook_event_name = 'PreToolUse'; tool_name = 'AskUserQuestion'; tool_input = @{} }
    Assert-State 'AskUserQuestion -> needs you' 'needs_you' 'Has a question'

    Send-Event @{ hook_event_name = 'Stop'; stop_hook_active = $false }
    Assert-State 'stop -> idle' 'idle' 'Done'

    Send-Event @{ hook_event_name = 'Notification'; message = 'Claude is waiting for your input' }
    Assert-State 'idle reminder stays idle (no type field)' 'idle' 'Done'
    Send-Event @{ hook_event_name = 'Notification'; notification_type = 'idle_prompt'; message = 'Claude is waiting for your input' }
    Assert-State 'idle_prompt stays idle' 'idle' 'Done'

    # Parallel tool calls: several hooks at once must leave one valid file and no temp files.
    $jobs = 1..6 | ForEach-Object {
        $json = (@{ session_id = $sid; cwd = $cwd; hook_event_name = 'PreToolUse'; tool_name = 'Read'; tool_input = @{ file_path = "f$_.txt" } } | ConvertTo-Json -Compress)
        $in = Join-Path ([IO.Path]::GetTempPath()) "agentline-test-$PID-in$_.json"
        [IO.File]::WriteAllText($in, $json)
        Start-Process $hook -RedirectStandardInput $in -NoNewWindow -PassThru
    }
    $jobs | Wait-Process
    Remove-Item (Join-Path ([IO.Path]::GetTempPath()) "agentline-test-$PID-in*.json")
    $parsed = $null; try { $parsed = Get-State } catch { }
    Assert-True 'parallel writes leave a valid file' ($parsed -and $parsed.action -like 'Reading f*.txt')
    Assert-True 'no temp files left behind' (@(Get-ChildItem $stateDir -Filter *.tmp).Count -eq 0)

    # Bad input must never fail the hook (a PreToolUse failure could block Claude).
    'not json' | & $hook
    Assert-True 'garbage input exits 0' ($LASTEXITCODE -eq 0)
    Send-Event @{ hook_event_name = 'Stop'; session_id = '..\..\evil' }
    Assert-True 'path-like session id is ignored' (-not (Test-Path (Join-Path $stateDir '..\..\evil.json')))

    # Timing: what one hook call costs Claude.
    $ms = (Measure-Command {
        Send-Event @{ hook_event_name = 'PreToolUse'; tool_name = 'Read'; tool_input = @{ file_path = 'x.txt' } }
    }).TotalMilliseconds
    Write-Host ("  info  one hook call took {0:N0} ms" -f $ms)

    Send-Event @{ hook_event_name = 'SessionEnd'; reason = 'exit' }
    Assert-True 'session end removes the file' (-not (Test-Path $file))

    # Model: SessionStart and PostModelSwitch set it, every other event carries it.
    Send-Event @{ hook_event_name = 'SessionStart'; source = 'startup'; model = 'claude-opus-5-5' }
    Assert-State 'session start -> idle, ready' 'idle' 'Ready'
    Assert-True 'session start stores the model' ((Get-State).model -eq 'claude-opus-5-5')

    Send-Event @{ hook_event_name = 'UserPromptSubmit'; prompt = 'hi' }
    Send-Event @{ hook_event_name = 'PreToolUse'; tool_name = 'Read'; tool_input = @{ file_path = 'a.txt' } }
    Assert-True 'model carried across events' ((Get-State).model -eq 'claude-opus-5-5')

    Send-Event @{ hook_event_name = 'SessionStart'; source = 'compact'; model = 'claude-opus-5-5' }
    Assert-State 'compaction mid-turn keeps the state' 'working' 'Reading a.txt'

    Send-Event @{ hook_event_name = 'PostModelSwitch'; from_model = 'claude-opus-5-5'; to_model = 'claude-sonnet-5-5'; source = 'command' }
    Assert-True 'model switch updates the model' ((Get-State).model -eq 'claude-sonnet-5-5')
    Assert-State 'model switch keeps the state' 'working' 'Reading a.txt'

    Send-Event @{ hook_event_name = 'SessionStart'; source = 'clear' }
    Assert-True 'session start without model keeps the last one' ((Get-State).model -eq 'claude-sonnet-5-5')

    Send-Event @{ hook_event_name = 'Stop' }
    Assert-True 'model kept after stop' ((Get-State).model -eq 'claude-sonnet-5-5')
    Send-Event @{ hook_event_name = 'SessionEnd'; reason = 'exit' }

    Send-Event @{ hook_event_name = 'UserPromptSubmit'; prompt = 'hi' }
    Assert-True 'no model known -> empty model field' ((Get-State).model -eq '')
    Send-Event @{ hook_event_name = 'SessionEnd'; reason = 'exit' }

    # A message sent while Claude is working (or a background agent's report) fires
    # UserPromptSubmit with the running prompt's id: it must not restart the turn's clock.
    Send-Event @{ hook_event_name = 'UserPromptSubmit'; prompt = 'hi'; prompt_id = 'p1' }
    $turn = (Get-State).turn_started_at
    Start-Sleep -Milliseconds 50
    Send-Event @{ hook_event_name = 'PreToolUse'; tool_name = 'Read'; tool_input = @{ file_path = 'a.txt' }; prompt_id = 'p1' }
    Send-Event @{ hook_event_name = 'UserPromptSubmit'; prompt = 'also this'; prompt_id = 'p1' }
    Assert-State 'mid-turn message keeps the state' 'working' 'Reading a.txt'
    Assert-True 'mid-turn message keeps the turn clock' ((Get-State).turn_started_at -eq $turn)
    Assert-True 'no waiting time while working' ($null -eq (Get-State).PSObject.Properties['needs_you_since'])
    Send-Event @{ hook_event_name = 'PermissionRequest'; tool_name = 'Bash'; prompt_id = 'p1' }
    $since = (Get-Content $file -Raw | ConvertFrom-Json).needs_you_since
    Assert-True 'needs-you records when the wait started' ($null -ne $since)
    Start-Sleep -Milliseconds 50
    Send-Event @{ hook_event_name = 'Notification'; notification_type = 'permission_prompt'; message = 'Claude needs your permission'; prompt_id = 'p1' }
    Assert-True 'later permission notification keeps the wait start' ((Get-State).needs_you_since -eq $since)
    Send-Event @{ hook_event_name = 'UserPromptSubmit'; prompt = 'and this'; prompt_id = 'p1' }
    Assert-State 'mid-turn message keeps needs-you' 'needs_you' 'Needs permission'
    Send-Event @{ hook_event_name = 'PreToolUse'; tool_name = 'Read'; tool_input = @{ file_path = 'a.txt' }; prompt_id = 'p1' }
    Assert-True 'back to working drops the wait start' ($null -eq (Get-State).PSObject.Properties['needs_you_since'])
    Assert-True 'back to working keeps the turn clock' ((Get-State).turn_started_at -eq $turn)
    Start-Sleep -Milliseconds 50
    Send-Event @{ hook_event_name = 'PermissionRequest'; tool_name = 'Bash'; prompt_id = 'p1' }
    Assert-True 'a second wait starts its own clock' ((Get-State).needs_you_since -ne $since)

    # After Esc no hook fires, so the file still says working; the next prompt has a new id.
    Start-Sleep -Milliseconds 50
    Send-Event @{ hook_event_name = 'UserPromptSubmit'; prompt = 'next'; prompt_id = 'p2' }
    Assert-State 'new prompt id -> new turn' 'working' 'Thinking'
    Assert-True 'new prompt id restarts the clock' ((Get-State).turn_started_at -ne $turn)
    Assert-True 'prompt id is stored' ((Get-State).prompt_id -eq 'p2')

    # Same id after the turn finished (shouldn't happen, but must not get stuck): new turn.
    Send-Event @{ hook_event_name = 'Stop'; prompt_id = 'p2' }
    Send-Event @{ hook_event_name = 'UserPromptSubmit'; prompt = 'again'; prompt_id = 'p2' }
    Assert-State 'same id after stop -> new turn' 'working' 'Thinking'
    Send-Event @{ hook_event_name = 'SessionEnd'; reason = 'exit' }

    # API errors: StopFailure ends the turn instead of Stop, and the user has to resend.
    Send-Event @{ hook_event_name = 'UserPromptSubmit'; prompt = 'go'; prompt_id = 'p3' }
    Send-Event @{ hook_event_name = 'StopFailure'; error = 'unknown'; prompt_id = 'p3'
        last_assistant_message = "API Error: Connection lost mid-response.`nThe response above may be incomplete." }
    Assert-State 'API error -> needs you with its text' 'needs_you' 'API error: Connection lost mid-response.'
    Assert-True 'API error starts a wait' ($null -ne (Get-State).PSObject.Properties['needs_you_since'])
    Send-Event @{ hook_event_name = 'UserPromptSubmit'; prompt = 'try again'; prompt_id = 'p3' }
    Assert-State 'resend after an API error starts a turn, even with the same id' 'working' 'Thinking'
    Send-Event @{ hook_event_name = 'UserPromptSubmit'; prompt = 'try again'; prompt_id = 'p4' }
    Assert-State 'resending after an API error -> working' 'working' 'Thinking'
    Send-Event @{ hook_event_name = 'StopFailure'; error = 'rate_limit'; error_details = '429 Too Many Requests'; prompt_id = 'p4' }
    Assert-State 'API error without text uses the error type' 'needs_you' 'API error: rate limit reached'
    Send-Event @{ hook_event_name = 'UserPromptSubmit'; prompt = 'again'; prompt_id = 'p5' }
    Send-Event @{ hook_event_name = 'StopFailure'; error = 'something_new'; prompt_id = 'p5' }
    Assert-State 'unknown API error type' 'needs_you' 'API error'
    Send-Event @{ hook_event_name = 'StopFailure'; error = 'server_error'; prompt_id = 'p5'
        last_assistant_message = 'API Error: ' + ('x' * 300) }
    $long = (Get-State).action
    Assert-True 'long API error cut to 120 chars' ($long.Length -eq 120 -and $long.StartsWith('API error: x'))
    Send-Event @{ hook_event_name = 'SessionEnd'; reason = 'exit' }

    # Interrupt (Claude Code 2.1.335+): a denied permission prompt or Esc ends the turn.
    Send-Event @{ hook_event_name = 'UserPromptSubmit'; prompt = 'delete it'; prompt_id = 'p6' }
    Send-Event @{ hook_event_name = 'PreToolUse'; tool_name = 'Bash'; tool_input = @{ command = 'rm x' } }
    Send-Event @{ hook_event_name = 'PermissionRequest'; tool_name = 'Bash'; tool_input = @{ command = 'rm x' } }
    Assert-State 'permission prompt -> needs you' 'needs_you' 'Needs permission'
    Send-Event @{ hook_event_name = 'Interrupt'; source = 'user'; reason = 'permission_denied'; via = 'terminal' }
    Assert-State 'denied -> stopped' 'idle' 'Stopped'
    Assert-True 'no wait after a denial' ($null -eq (Get-State).PSObject.Properties['needs_you_since'])
    Send-Event @{ hook_event_name = 'UserPromptSubmit'; prompt = 'go on'; prompt_id = 'p7' }
    Assert-State 'prompt after a denial -> working' 'working' 'Thinking'
    Send-Event @{ hook_event_name = 'Interrupt'; source = 'user'; reason = 'stop'; via = 'terminal' }
    Assert-State 'Esc -> stopped' 'idle' 'Stopped'
    Send-Event @{ hook_event_name = 'SessionEnd'; reason = 'exit' }

    # Stats for the hover panel: tool calls and distinct edited files this turn, and the mode.
    Send-Event @{ hook_event_name = 'SessionStart'; source = 'startup' }
    $s = Get-State
    Assert-True 'new session: no tool calls, no files' ($s.turn_tool_calls -eq 0 -and @($s.turn_files).Count -eq 0)
    Assert-True 'no mode known -> empty mode' ($s.mode -eq '')
    Send-Event @{ hook_event_name = 'UserPromptSubmit'; prompt = 'go'; prompt_id = 's1'; permission_mode = 'acceptEdits' }
    Assert-True 'mode stored as display text' ((Get-State).mode -eq 'Accept edits')
    Send-Event @{ hook_event_name = 'PreToolUse'; tool_name = 'Read'; tool_input = @{ file_path = 'C:\p\a.ts' }; prompt_id = 's1' }
    Send-Event @{ hook_event_name = 'PreToolUse'; tool_name = 'Edit'; tool_input = @{ file_path = 'C:\p\a.ts' }; prompt_id = 's1' }
    Send-Event @{ hook_event_name = 'PreToolUse'; tool_name = 'Edit'; tool_input = @{ file_path = 'c:/P/A.ts' }; prompt_id = 's1' }
    Send-Event @{ hook_event_name = 'PreToolUse'; tool_name = 'Write'; tool_input = @{ file_path = 'C:\p\b.ts' }; prompt_id = 's1' }
    Send-Event @{ hook_event_name = 'PreToolUse'; tool_name = 'NotebookEdit'; tool_input = @{ notebook_path = 'C:\p\n.ipynb' }; prompt_id = 's1' }
    Send-Event @{ hook_event_name = 'PreToolUse'; tool_name = 'AskUserQuestion'; tool_input = @{}; prompt_id = 's1' }
    $s = Get-State
    Assert-True 'every tool call counts' ($s.turn_tool_calls -eq 6)
    Assert-True 'edited files counted once each (case, slashes)' (@($s.turn_files).Count -eq 3)
    Send-Event @{ hook_event_name = 'Notification'; notification_type = 'permission_prompt'; message = 'x'; prompt_id = 's1' }
    Assert-True 'event without permission_mode keeps the mode' ((Get-State).mode -eq 'Accept edits')
    Send-Event @{ hook_event_name = 'UserPromptSubmit'; prompt = 'also'; prompt_id = 's1'; permission_mode = 'plan' }
    $s = Get-State
    Assert-True 'mid-turn message keeps the counts' ($s.turn_tool_calls -eq 6 -and @($s.turn_files).Count -eq 3)
    Send-Event @{ hook_event_name = 'Stop'; prompt_id = 's1'; permission_mode = 'default' }
    $s = Get-State
    Assert-True 'counts kept after the turn ends' ($s.turn_tool_calls -eq 6 -and @($s.turn_files).Count -eq 3)
    Assert-True 'default mode -> empty mode' ($s.mode -eq '')
    Send-Event @{ hook_event_name = 'UserPromptSubmit'; prompt = 'next'; prompt_id = 's2'; permission_mode = 'someNewMode' }
    $s = Get-State
    Assert-True 'new turn resets the counts' ($s.turn_tool_calls -eq 0 -and @($s.turn_files).Count -eq 0)
    Assert-True 'unknown mode shown by its own name' ($s.mode -eq 'Some new mode')
    1..205 | ForEach-Object {
        Send-Event @{ hook_event_name = 'PreToolUse'; tool_name = 'Write'; tool_input = @{ file_path = "C:\p\f$_.txt" }; prompt_id = 's2' }
    }
    $s = Get-State
    Assert-True 'edited files capped at 200, calls still counted' (@($s.turn_files).Count -eq 200 -and $s.turn_tool_calls -eq 205)
    Send-Event @{ hook_event_name = 'SessionEnd'; reason = 'exit' }

    # Claude Code process: the hook walks up its parents to the first one with a matching
    # name. Here the hook's parent is this PowerShell, so pretend that is Claude Code.
    $me = Get-Process -Id $PID
    $env:AGENTLINE_PROCESS_NAMES = "no-such-thing.exe,$($me.ProcessName).exe"
    Send-Event @{ hook_event_name = 'SessionStart'; source = 'startup' }
    $s = Get-State
    Assert-True 'records the Claude Code process id' ($s.agent_pid -eq $PID)
    Assert-True 'Claude Code file says its agent' ($s.agent -eq 'claude-code')
    # Compared as text: PowerShell 7's ConvertFrom-Json turns dates into less precise values.
    $expected = '"agent_started_at":"' + $me.StartTime.ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ss.fffffffZ') + '"'
    Assert-True 'records its exact start time' ((Get-Content $file -Raw).Contains($expected))

    $env:AGENTLINE_PROCESS_NAMES = 'no-such-thing.exe'
    Send-Event @{ hook_event_name = 'UserPromptSubmit'; prompt = 'hi' }
    Assert-True 'process id kept when the lookup finds nothing' ((Get-State).agent_pid -eq $PID)
    Send-Event @{ hook_event_name = 'SessionEnd'; reason = 'exit' }

    Send-Event @{ hook_event_name = 'UserPromptSubmit'; prompt = 'hi' }
    Assert-True 'no process found -> no process fields' ($null -eq (Get-State).PSObject.Properties['agent_pid'])
    Send-Event @{ hook_event_name = 'SessionEnd'; reason = 'exit' }

    # A file from before 1.2.0 named the process fields claude_pid / claude_started_at.
    New-Item -ItemType Directory -Force $stateDir | Out-Null
    Set-Content $file -Encoding UTF8 -Value ('{"version":1,"session_id":"' + $sid + '","state":"idle","action":"Done",' +
        '"claude_pid":4242,"claude_started_at":"2026-12-01T10:00:00.0000000Z"}')
    Send-Event @{ hook_event_name = 'UserPromptSubmit'; prompt = 'hi' }
    $s = Get-State
    $raw = Get-Content $file -Raw
    Assert-True 'old process fields carried over under the new names' ($s.agent_pid -eq 4242 -and $raw.Contains('"agent_started_at":"2026-12-01T10:00:00.0000000Z"'))
    Assert-True 'old field names not written again' (-not $raw.Contains('claude_pid'))
    Send-Event @{ hook_event_name = 'SessionEnd'; reason = 'exit' }

    # /clear: SessionEnd (reason "clear") then a new session's SessionStart without a model,
    # in the same process. The model carries over; only in that same process.
    $env:AGENTLINE_PROCESS_NAMES = "$($me.ProcessName).exe"
    $carryFile = Join-Path $stateDir "clear-$PID.model"
    Send-Event @{ hook_event_name = 'SessionStart'; source = 'startup'; model = 'claude-opus-5-5' }
    Send-Event @{ hook_event_name = 'SessionEnd'; reason = 'exit' }
    Assert-True 'normal exit leaves no model file' (-not (Test-Path $carryFile))
    Send-Event @{ hook_event_name = 'SessionStart'; source = 'startup'; model = 'claude-opus-5-5' }
    Send-Event @{ hook_event_name = 'SessionEnd'; reason = 'clear' }
    Assert-True '/clear keeps the model aside' (Test-Path $carryFile)
    Assert-True 'the app sees no session meanwhile' (@(Get-ChildItem $stateDir -Filter '*.json').Count -eq 0)
    Send-Event @{ hook_event_name = 'SessionStart'; source = 'clear' }
    Assert-State 'after /clear: ready' 'idle' 'Ready'
    Assert-True 'after /clear: model carried over' ((Get-State).model -eq 'claude-opus-5-5')
    Assert-True 'after /clear: model file used up' (-not (Test-Path $carryFile))
    Send-Event @{ hook_event_name = 'PostModelSwitch'; to_model = 'claude-sonnet-5-5' }
    Assert-True '/model after /clear still switches' ((Get-State).model -eq 'claude-sonnet-5-5')

    Send-Event @{ hook_event_name = 'SessionEnd'; reason = 'clear' }
    Send-Event @{ hook_event_name = 'SessionStart'; source = 'clear'; model = 'claude-haiku-5-5' }
    Assert-True 'a model in SessionStart wins over the kept one' ((Get-State).model -eq 'claude-haiku-5-5')
    Assert-True 'kept model removed then too' (-not (Test-Path $carryFile))
    Send-Event @{ hook_event_name = 'SessionEnd'; reason = 'exit' }

    # A kept model from another process that once had this pid (other start time) is ignored.
    Set-Content $carryFile -NoNewline -Encoding ASCII -Value "2020-01-01T00:00:00.0000000Z`nclaude-opus-5-5"
    Send-Event @{ hook_event_name = 'SessionStart'; source = 'startup' }
    Assert-True 'kept model of another process not used' ((Get-State).model -eq '')
    Assert-True 'stale model file removed' (-not (Test-Path $carryFile))
    Send-Event @{ hook_event_name = 'SessionEnd'; reason = 'exit' }
    $env:AGENTLINE_PROCESS_NAMES = $null

    # ---------------------------------------------------------------- Codex
    # Codex runs the hook with "--agent codex". Payloads shaped like the ones Codex sent in a
    # live session (made-up values): snake_case, model and turn_id on almost every event.
    Write-Host 'Codex'
    $hookArgs = @('--agent', 'codex')
    $file = Join-Path $stateDir "codex-$sid.json"
    $plainFile = Join-Path $stateDir "$sid.json"
    $env:AGENTLINE_PROCESS_NAMES = $null
    $env:CLAUDE_PROJECT_DIR = 'C:\work\claude-project'   # inherited from a Claude Code session: ignored

    Send-Event @{ hook_event_name = 'SessionStart'; source = 'startup'; model = 'gpt-6.3-astra'; permission_mode = 'default' }
    Assert-State 'codex: session start -> idle, ready' 'idle' 'Ready'
    $s = Get-State
    Assert-True 'codex: own file name, prefixed' ((Test-Path $file) -and -not (Test-Path $plainFile))
    Assert-True 'codex: agent field' ($s.agent -eq 'codex')
    Assert-True 'codex: model stored' ($s.model -eq 'gpt-6.3-astra')
    Assert-True 'codex: project from cwd, not CLAUDE_PROJECT_DIR' ($s.project -eq 'my-project')
    $env:CLAUDE_PROJECT_DIR = $null

    Send-Event @{ hook_event_name = 'UserPromptSubmit'; prompt = 'secret'; turn_id = 't1'; model = 'gpt-6.3-astra'; permission_mode = 'default' }
    Assert-State 'codex: prompt -> working' 'working' 'Thinking'
    $turn = (Get-State).turn_started_at
    Assert-True 'codex: turn id stored as prompt_id' ((Get-State).prompt_id -eq 't1')
    Assert-True 'codex: prompt text not stored' (-not ((Get-Content $file -Raw).Contains('secret')))
    Send-Event @{ hook_event_name = 'PreModelRequest'; turn_id = 't1'; model = 'gpt-6.3-astra'; kind = 'sampling'; attempt_number = 1 }
    Assert-State 'codex: model request leaves the state' 'working' 'Thinking'
    Send-Event @{ hook_event_name = 'PreToolUse'; turn_id = 't1'; model = 'gpt-6.3-astra'; tool_name = 'Bash'; tool_input = @{ command = "npm test`n--watch" } }
    Assert-State 'codex: shell command' 'working' 'Running npm test'
    Send-Event @{ hook_event_name = 'PostModelRequest'; turn_id = 't1'; model = 'gpt-6.3-astra'; status = 'completed'; error = $null }
    Assert-State 'codex: completed model request changes nothing' 'working' 'Running npm test'

    Send-Event @{ hook_event_name = 'PreToolUse'; turn_id = 't1'; model = 'gpt-6.3-astra'; tool_name = 'apply_patch'
        tool_input = @{ command = "*** Begin Patch`n*** Update File: src/app.py`n@@`n-a`n+b`n*** End Patch" } }
    Assert-State 'codex: patch on one file' 'working' 'Editing app.py'
    Send-Event @{ hook_event_name = 'PreToolUse'; turn_id = 't1'; model = 'gpt-6.3-astra'; tool_name = 'apply_patch'
        tool_input = @{ command = "*** Begin Patch`n*** Add File: notes.txt`n+hi`n*** End Patch" } }
    Assert-State 'codex: patch adding a file' 'working' 'Writing notes.txt'
    Send-Event @{ hook_event_name = 'PreToolUse'; turn_id = 't1'; model = 'gpt-6.3-astra'; tool_name = 'apply_patch'
        tool_input = @{ command = "*** Begin Patch`n*** Update File: C:/work/my-project/src/app.py`n@@`n*** Delete File: old.txt`n*** End Patch" } }
    Assert-State 'codex: patch on several files' 'working' 'Editing 2 files'
    $s = Get-State
    Assert-True 'codex: every tool call counts' ($s.turn_tool_calls -eq 4)
    Assert-True 'codex: patched files counted once each (relative and full paths)' (@($s.turn_files).Count -eq 3)

    # Permission: PreToolUse, then (maybe after a model-request event) PermissionRequest.
    Send-Event @{ hook_event_name = 'PreToolUse'; turn_id = 't1'; model = 'gpt-6.3-astra'; tool_name = 'Bash'; tool_input = @{ command = 'curl https://example.com' } }
    Send-Event @{ hook_event_name = 'PostModelRequest'; turn_id = 't1'; model = 'gpt-6.3-astra'; status = 'completed' }
    Send-Event @{ hook_event_name = 'PermissionRequest'; turn_id = 't1'; model = 'gpt-6.3-astra'; tool_name = 'Bash'; tool_input = @{ command = 'curl https://example.com' } }
    Assert-State 'codex: permission request -> needs you' 'needs_you' 'Needs permission'
    Assert-True 'codex: wait start recorded' ($null -ne (Get-State).PSObject.Properties['needs_you_since'])
    Send-Event @{ hook_event_name = 'PreModelRequest'; turn_id = 't1'; model = 'gpt-6.3-astra'; kind = 'background_compaction' }
    Assert-State 'codex: background compaction leaves a wait' 'needs_you' 'Needs permission'
    Send-Event @{ hook_event_name = 'PreModelRequest'; turn_id = 't1'; model = 'gpt-6.3-astra'; kind = 'sampling'; agent_id = 'a1'; agent_type = 'worker' }
    Assert-State 'codex: a sub-agent model request leaves a wait' 'needs_you' 'Needs permission'
    Send-Event @{ hook_event_name = 'UserPromptSubmit'; prompt = 'also'; turn_id = 't1'; model = 'gpt-6.3-astra' }
    Assert-State 'codex: mid-turn message (same turn id) changes nothing' 'needs_you' 'Needs permission'
    Assert-True 'codex: mid-turn message keeps the clock' ((Get-State).turn_started_at -eq $turn)
    Send-Event @{ hook_event_name = 'PostToolUse'; turn_id = 't1'; model = 'gpt-6.3-astra'; tool_name = 'Bash'; tool_input = @{ command = 'curl https://example.com' }; tool_response = 'ok' }
    Assert-State 'codex: approved tool finished -> working' 'working' 'Running curl https://example.com'
    Send-Event @{ hook_event_name = 'PostToolUse'; turn_id = 't1'; model = 'gpt-6.3-astra'; tool_name = 'Bash'; tool_input = @{ command = 'ls' }; tool_response = 'ok' }
    Assert-State 'codex: other tool results change nothing' 'working' 'Running curl https://example.com'

    # A long approved command: Codex calls the model ~10 s in, before PostToolUse. And a request
    # Codex's own reviewer rejects: no tool runs, the next model call is the only sign.
    Send-Event @{ hook_event_name = 'PreToolUse'; turn_id = 't1'; model = 'gpt-6.3-astra'; tool_name = 'Bash'; tool_input = @{ command = 'Start-Sleep 20' } }
    Send-Event @{ hook_event_name = 'PermissionRequest'; turn_id = 't1'; model = 'gpt-6.3-astra'; tool_name = 'Bash'; tool_input = @{ command = 'Start-Sleep 20' } }
    Send-Event @{ hook_event_name = 'PreModelRequest'; turn_id = 't1'; model = 'gpt-6.3-astra'; kind = 'sampling'; attempt_number = 1 }
    Assert-State 'codex: model request after a permission request ends the wait' 'working' 'Thinking'
    Assert-True 'codex: no wait left' ($null -eq (Get-State).PSObject.Properties['needs_you_since'])
    Send-Event @{ hook_event_name = 'PostToolUse'; turn_id = 't1'; model = 'gpt-6.3-astra'; tool_name = 'Bash'; tool_input = @{ command = 'Start-Sleep 20' }; tool_response = 'ok' }
    Assert-State 'codex: its PostToolUse then changes nothing' 'working' 'Thinking'
    Send-Event @{ hook_event_name = 'PreModelRequest'; turn_id = 't1'; model = 'gpt-6.3-astra'; kind = 'sampling' }
    Assert-State 'codex: a model request while working changes nothing' 'working' 'Thinking'

    Send-Event @{ hook_event_name = 'Stop'; turn_id = 't1'; model = 'gpt-6-luna'; last_assistant_message = 'All done' }
    Assert-State 'codex: stop -> done' 'idle' 'Done'
    Assert-True 'codex: model follows the events (no event on /model)' ((Get-State).model -eq 'gpt-6-luna')

    # Denying a permission prompt and Esc both fire Interrupt.
    Send-Event @{ hook_event_name = 'UserPromptSubmit'; prompt = 'delete it'; turn_id = 't2'; model = 'gpt-6-luna' }
    Assert-True 'codex: new turn resets the counts' ((Get-State).turn_tool_calls -eq 0)
    Send-Event @{ hook_event_name = 'PreToolUse'; turn_id = 't2'; model = 'gpt-6-luna'; tool_name = 'Bash'; tool_input = @{ command = 'rm x' } }
    Send-Event @{ hook_event_name = 'PermissionRequest'; turn_id = 't2'; model = 'gpt-6-luna'; tool_name = 'Bash'; tool_input = @{ command = 'rm x' } }
    Send-Event @{ hook_event_name = 'Interrupt'; turn_id = 't2'; model = 'gpt-6-luna' }
    Assert-State 'codex: denied -> stopped' 'idle' 'Stopped'
    Assert-True 'codex: no wait after stopping' ($null -eq (Get-State).PSObject.Properties['needs_you_since'])
    Send-Event @{ hook_event_name = 'UserPromptSubmit'; prompt = 'go'; turn_id = 't3'; model = 'gpt-6-luna' }
    Send-Event @{ hook_event_name = 'PostModelRequest'; turn_id = 't3'; model = 'gpt-6-luna'; status = 'cancelled' }
    Assert-State 'codex: cancelled model request alone changes nothing' 'working' 'Thinking'
    Send-Event @{ hook_event_name = 'Interrupt'; turn_id = 't3'; model = 'gpt-6-luna' }
    Assert-State 'codex: Esc -> stopped' 'idle' 'Stopped'

    # A failed model call is Codex's API error; a retry (another model request) clears it.
    Send-Event @{ hook_event_name = 'UserPromptSubmit'; prompt = 'go'; turn_id = 't4'; model = 'gpt-6-luna' }
    Send-Event @{ hook_event_name = 'PostModelRequest'; turn_id = 't4'; model = 'gpt-6-luna'; status = 'failed'; error = 'stream disconnected before completion' }
    Assert-State 'codex: failed model call -> API error' 'needs_you' 'API error: stream disconnected before completion'
    Send-Event @{ hook_event_name = 'PreModelRequest'; turn_id = 't4'; model = 'gpt-6-luna'; attempt_number = 2 }
    Assert-State 'codex: retry -> working again' 'working' 'Thinking'
    Send-Event @{ hook_event_name = 'PostModelRequest'; turn_id = 't4'; model = 'gpt-6-luna'; status = 'failed'; error = @{ message = 'model not found' } }
    Assert-State 'codex: error given as an object' 'needs_you' 'API error: model not found'
    Send-Event @{ hook_event_name = 'UserPromptSubmit'; prompt = 'again'; turn_id = 't4'; model = 'gpt-6-luna' }
    Assert-State 'codex: resend after an API error starts a turn, even with the same id' 'working' 'Thinking'
    Send-Event @{ hook_event_name = 'PostModelRequest'; turn_id = 't4'; model = 'gpt-6-luna'; status = 'failed' }
    Assert-State 'codex: failed without text' 'needs_you' 'API error'

    # Claude Code-only events do nothing for Codex, and Codex-only ones nothing for Claude Code.
    Send-Event @{ hook_event_name = 'Notification'; notification_type = 'permission_prompt'; message = 'permission' }
    Send-Event @{ hook_event_name = 'Stop'; turn_id = 't4' }
    Send-Event @{ hook_event_name = 'PostModelSwitch'; to_model = 'claude-opus-5-5' }
    Assert-True 'codex: ignores PostModelSwitch' ((Get-State).model -eq 'gpt-6-luna')

    # The process: the nearest codex.exe (an npm install starts it from node.exe).
    $me = Get-Process -Id $PID
    $env:AGENTLINE_PROCESS_NAMES = "$($me.ProcessName).exe"
    Send-Event @{ hook_event_name = 'UserPromptSubmit'; prompt = 'hi'; turn_id = 't5' }
    Assert-True 'codex: records the process id' ((Get-State).agent_pid -eq $PID)
    $env:AGENTLINE_PROCESS_NAMES = $null

    Send-Event @{ hook_event_name = 'SessionEnd'; reason = 'other' }
    Assert-True 'codex: session end removes its file' (-not (Test-Path $file))

    # Codex 0.177 runs hooks in a shared daemon, not in the terminal's codex.exe, so the hook
    # finds the terminal by elimination. Here this PowerShell poses as the daemon (by its exe
    # path) and hidden waitfor.exe processes pose as Codex terminals.
    $env:AGENTLINE_PROCESS_NAMES = "$($me.ProcessName).exe,waitfor.exe"
    $env:AGENTLINE_DAEMON_PATH_PART = Split-Path $me.Path -Parent
    $terminals = @()
    # Each waits on its own signal name: a second waitfor on a name already in use exits at once.
    function Start-Terminal { $t = Start-Process waitfor.exe -ArgumentList '/t', '60', "AgentLineTest$($PID)x$($script:terminals.Count)" -WindowStyle Hidden -PassThru; $script:terminals += $t; Start-Sleep -Milliseconds 300; $t }
    try {
        New-Item -ItemType Directory -Force $stateDir | Out-Null
        Set-Content $file -Encoding UTF8 -Value ('{"version":1,"agent":"codex","session_id":"' + $sid + '","state":"idle","action":"Done",' +
            '"agent_pid":' + $PID + ',"agent_started_at":"2026-12-01T10:00:00.0000000Z"}')
        Send-Event @{ hook_event_name = 'UserPromptSubmit'; prompt = 'hi'; turn_id = 'd1' }
        Assert-True 'codex daemon: no terminal open -> the stored daemon process is cleared' ($null -eq (Get-State).PSObject.Properties['agent_pid'])

        $a = Start-Terminal
        Send-Event @{ hook_event_name = 'PreToolUse'; turn_id = 'd1'; tool_name = 'Bash'; tool_input = @{ command = 'ls' } }
        Assert-True 'codex daemon: takes the open terminal, not the daemon' ((Get-State).agent_pid -eq $a.Id)

        $b = Start-Terminal
        $file2 = Join-Path $stateDir 'codex-second.json'
        '{"session_id":"second","cwd":"C:\\work\\other","hook_event_name":"SessionStart"}' | & $hook --agent codex
        $s2 = Get-Content $file2 -Raw | ConvertFrom-Json
        Assert-True 'codex daemon: a second session takes the terminal nobody has' ($s2.agent_pid -eq $b.Id)
        Send-Event @{ hook_event_name = 'Stop'; turn_id = 'd1' }
        Assert-True 'codex daemon: a session keeps its terminal' ((Get-State).agent_pid -eq $a.Id)

        $file3 = Join-Path $stateDir 'codex-third.json'
        '{"session_id":"third","cwd":"C:\\work\\x","hook_event_name":"SessionStart"}' | & $hook --agent codex
        $s3 = Get-Content $file3 -Raw | ConvertFrom-Json
        Assert-True 'codex daemon: none free (e.g. /new) -> shares the latest-started terminal' ($s3.agent_pid -eq $b.Id)

        $a.Kill(); Start-Sleep -Milliseconds 200
        $c = Start-Terminal
        Send-Event @{ hook_event_name = 'UserPromptSubmit'; prompt = 'resumed'; turn_id = 'd2' }
        Assert-True 'codex daemon: its terminal gone (resumed elsewhere) -> takes a free one' ((Get-State).agent_pid -eq $c.Id)
        Remove-Item $file2, $file3 -ErrorAction SilentlyContinue
    }
    finally {
        $terminals | ForEach-Object { if (-not $_.HasExited) { $_.Kill() } }
        $env:AGENTLINE_DAEMON_PATH_PART = $null
        $env:AGENTLINE_PROCESS_NAMES = $null
    }

    # The first Codex of the day starts the daemon itself, so that terminal is the daemon's
    # parent, above the hook. Here cmd.exe poses as that terminal and a Windows PowerShell it
    # starts poses as the daemon, which runs the hook. Seen live (Codex 0.177): it used to get
    # no terminal at all.
    $env:AGENTLINE_PROCESS_NAMES = 'cmd.exe,powershell.exe'
    $env:AGENTLINE_DAEMON_PATH_PART = '\WindowsPowerShell\'
    $payloadFile = Join-Path $stateDir 'payload.json'
    $pidFile = Join-Path $stateDir 'terminal-pid.txt'
    try {
        '{"session_id":"fourth","cwd":"C:\\work\\y","hook_event_name":"SessionStart"}' | Set-Content $payloadFile -Encoding ASCII
        # A script file, so the command needs no nested quoting.
        $innerFile = Join-Path $stateDir 'daemon.ps1'
        Set-Content $innerFile -Encoding ASCII -Value @(
            "(Get-CimInstance Win32_Process -Filter ('ProcessId=' + `$PID)).ParentProcessId | Set-Content '$pidFile'",
            "Get-Content '$payloadFile' | & '$hook' --agent codex")
        $p = Start-Process cmd.exe -ArgumentList '/c', "powershell -NoProfile -ExecutionPolicy Bypass -File `"$innerFile`"" -WindowStyle Hidden -PassThru
        $p.WaitForExit()
        $file4 = Join-Path $stateDir 'codex-fourth.json'
        $s4 = Get-Content $file4 -Raw | ConvertFrom-Json
        Assert-True 'codex daemon: the terminal that started the daemon (above the hook) counts' ($s4.agent_pid -eq [int](Get-Content $pidFile))
        Remove-Item $file4, $payloadFile, $pidFile, $innerFile -ErrorAction SilentlyContinue
    }
    finally {
        $env:AGENTLINE_DAEMON_PATH_PART = $null
        $env:AGENTLINE_PROCESS_NAMES = $null
    }
    Send-Event @{ hook_event_name = 'SessionEnd'; reason = 'other' }

    $hookArgs = @('--agent', 'claude-code')
    $file = $plainFile
    Send-Event @{ hook_event_name = 'UserPromptSubmit'; prompt = 'hi' }
    Send-Event @{ hook_event_name = 'PostModelRequest'; status = 'failed' }
    Assert-State 'claude code ignores Codex-only events (--agent claude-code works too)' 'working' 'Thinking'
    Send-Event @{ hook_event_name = 'SessionEnd'; reason = 'exit' }

    # ---------------------------------------------------------------- Antigravity
    # Antigravity's CLI runs "--agent antigravity --event <Event>". Payloads shaped like the ones
    # agy 1.6.4 sent in a live session (made-up values): camelCase, the tool in toolCall.
    Write-Host 'Antigravity'
    $hookArgs = @()
    $cid = 'aaaaaaaa-1111-2222-3333-444444444444'
    $file = Join-Path $stateDir "antigravity-$cid.json"
    $script:agyOut = ''
    function Send-Agy([string]$event, [hashtable]$evt = @{}, [string]$conversation = $cid, [string]$root = '') {
        if ($root -eq '') { $root = $conversation }
        $base = @{ conversationId = $conversation; rootConversationId = $root; cwd = $cwd; workspacePaths = @($cwd)
            modelName = 'gemini-helium-low'; hookEventName = $event; lastUserInput = 'secret prompt text'
            transcriptPath = 'C:\ignored.jsonl'; artifactDirectoryPath = 'C:\ignored-artifacts' }
        foreach ($k in $evt.Keys) { $base[$k] = $evt[$k] }
        $json = $base | ConvertTo-Json -Depth 6 -Compress
        $script:agyOut = ($json | & $hook --agent antigravity --event $event) -join ''
        if ($LASTEXITCODE -ne 0) { throw "hook exited with $LASTEXITCODE" }
    }
    function New-AgyTool([string]$name, [hashtable]$toolArgs = @{}) { @{ toolCall = @{ id = 'call_1'; name = $name; args = $toolArgs }; stepIdx = 2 } }
    function New-AgyStop([string]$reason = 'NO_TOOL_CALL', [bool]$fullyIdle = $true, [string]$err = '') {
        @{ executionNum = 0; terminationReason = $reason; error = $err; fullyIdle = $fullyIdle; continuationActive = $false }
    }

    # It must answer on stdout every time, before anything else: old agy builds blocked the
    # tool when a PreToolUse hook printed nothing or {}.
    Send-Agy 'PreToolUse' (New-AgyTool 'read_file' @{ Path = 'C:\work\my-project\a.py' })
    Assert-True 'agy: PreToolUse prints allow' ($script:agyOut -eq '{"decision":"allow"}')
    Remove-Item $file
    $out = ('not json' | & $hook --agent antigravity --event PreToolUse) -join ''
    Assert-True 'agy: garbage input still prints allow and exits 0' ($out -eq '{"decision":"allow"}' -and $LASTEXITCODE -eq 0)
    $out = ('' | & $hook --agent antigravity --event Stop) -join ''
    Assert-True 'agy: empty input prints {} for other events' ($out -eq '{}')
    $out = ('{}' | & $hook --agent claude-code) -join ''
    Assert-True 'claude code: still prints nothing' ($out -eq '')

    Send-Agy 'SessionStart'
    Assert-True 'agy: SessionStart prints {}' ($script:agyOut -eq '{}')
    Assert-State 'agy: session start -> idle, ready' 'idle' 'Ready'
    $s = Get-State
    Assert-True 'agy: own file name, prefixed' (Test-Path $file)
    Assert-True 'agy: agent field' ($s.agent -eq 'antigravity')
    Assert-True 'agy: model stored' ($s.model -eq 'gemini-helium-low')
    Assert-True 'agy: project from cwd' ($s.project -eq 'my-project')
    $raw = Get-Content $file -Raw
    Assert-True 'agy: prompt text, transcript and artifact paths not stored' (-not ($raw.Contains('secret') -or $raw.Contains('ignored')))

    Send-Agy 'PreInvocation' @{ invocationNum = 0; initialNumSteps = 1 }
    Assert-State 'agy: first model call -> working' 'working' 'Thinking'
    $turn = (Get-State).turn_started_at
    Start-Sleep -Milliseconds 50
    Send-Agy 'PreToolUse' (New-AgyTool 'read_file' @{ Path = 'C:\work\my-project\README.md'; StartLine = '1' })
    Assert-State 'agy: read_file' 'working' 'Reading README.md'
    Send-Agy 'PostToolUse' ((New-AgyTool 'read_file' @{ Path = 'C:\work\my-project\README.md' }) + @{ result = 'file text'; error = '' })
    Assert-State 'agy: PostToolUse changes nothing' 'working' 'Reading README.md'
    Send-Agy 'PreInvocation' @{ invocationNum = 1; initialNumSteps = 1 }
    Assert-State 'agy: a later model call changes nothing' 'working' 'Reading README.md'
    Assert-True 'agy: turn clock kept within the turn' ((Get-State).turn_started_at -eq $turn)
    Send-Agy 'PreToolUse' (New-AgyTool 'edit_file' @{ Path = 'C:\work\my-project\src\app.py'; Target = 'a'; Replacement = 'b' })
    Assert-State 'agy: edit_file' 'working' 'Editing app.py'
    Send-Agy 'PreToolUse' (New-AgyTool 'edit_file' @{ Path = 'c:/work/my-project/SRC/app.py'; Target = 'c'; Replacement = 'd' })
    Send-Agy 'PreToolUse' (New-AgyTool 'write_to_file' @{ TargetFile = 'C:\work\my-project\notes.md' })
    Assert-State 'agy: write_to_file (docs name)' 'working' 'Writing notes.md'
    Send-Agy 'PreToolUse' (New-AgyTool 'run_command' @{ CommandLine = 'python -m unittest'; WaitMsBeforeAsync = 500; toolSummary = 'Run unit tests' })
    Assert-State 'agy: run_command with its summary' 'working' 'Run unit tests'
    Send-Agy 'PreToolUse' (New-AgyTool 'run_command' @{ CommandLine = 'deploy --token abc' })
    Assert-State 'agy: run_command without a summary, secrets hidden' 'working' 'Running deploy --token ***'
    Send-Agy 'PreToolUse' (New-AgyTool 'browser_click' @{ toolSummary = 'Click sign in' })
    Assert-State 'agy: browser tools' 'working' 'Using the browser'
    Send-Agy 'PreToolUse' (New-AgyTool 'grep_search' @{ toolSummary = 'Search for TODO' })
    Assert-State 'agy: other tools show their summary' 'working' 'Search for TODO'
    Send-Agy 'PreToolUse' (New-AgyTool 'list_dir' @{})
    Assert-State 'agy: other tools without a summary' 'working' 'Using list_dir'
    $s = Get-State
    Assert-True 'agy: every tool call counts' ($s.turn_tool_calls -eq 9)
    Assert-True 'agy: edited files counted once each (case, slashes)' (@($s.turn_files).Count -eq 2)

    Send-Agy 'PreToolUse' (New-AgyTool 'ask_question' @{ questions = @(@{ question = 'Which one?' }) })
    Assert-State 'agy: ask_question -> needs you' 'needs_you' 'Has a question'
    Assert-True 'agy: wait start recorded' ($null -ne (Get-State).PSObject.Properties['needs_you_since'])
    Send-Agy 'PostToolUse' ((New-AgyTool 'ask_question' @{}) + @{ result = 'the secret answer'; error = '' })
    Assert-State 'agy: question answered -> working' 'working' 'Thinking'
    Assert-True 'agy: the answer is not stored' (-not ((Get-Content $file -Raw).Contains('answer')))

    Send-Agy 'Stop' (New-AgyStop)
    Assert-True 'agy: Stop prints {}' ($script:agyOut -eq '{}')
    Assert-State 'agy: stop -> done' 'idle' 'Done'
    Assert-True 'agy: counts kept after the turn ends' ((Get-State).turn_tool_calls -eq 10)

    # The next prompt: PreInvocation 0 again (no SessionStart), with another model after /model.
    Send-Agy 'PreInvocation' @{ invocationNum = 0; modelName = 'gemini-4-hydrogen-medium' }
    Assert-State 'agy: next prompt -> new turn' 'working' 'Thinking'
    $s = Get-State
    Assert-True 'agy: new turn resets the counts' ($s.turn_tool_calls -eq 0 -and @($s.turn_files).Count -eq 0)
    Assert-True 'agy: model follows the events (no event on /model)' ($s.model -eq 'gemini-4-hydrogen-medium')

    # Esc or a denied prompt fire nothing: the next prompt's first model call starts a turn.
    Send-Agy 'PreToolUse' (New-AgyTool 'run_command' @{ CommandLine = 'rm x' })
    $turn = (Get-State).turn_started_at
    Start-Sleep -Milliseconds 50
    Send-Agy 'PreInvocation' @{ invocationNum = 0 }
    Assert-State 'agy: after a denial, the next prompt starts a turn' 'working' 'Thinking'
    Assert-True 'agy: and restarts the clock' ((Get-State).turn_started_at -ne $turn)

    # A subagent: its own conversation id, rootConversationId = the session's.
    $child = 'bbbbbbbb-1111-2222-3333-444444444444'
    $childFile = Join-Path $stateDir "antigravity-$child.json"
    Send-Agy 'PreToolUse' (New-AgyTool 'invoke_subagent' @{ Prompt = 'secret instructions'; Role = 'README Reader'; TypeName = 'research' })
    Assert-State 'agy: invoke_subagent shows its role' 'working' 'Agent: README Reader'
    $turn = (Get-State).turn_started_at
    Send-Agy 'Stop' (New-AgyStop 'NO_TOOL_CALL' $false)
    Assert-State 'agy: a Stop while a subagent runs keeps working' 'working' 'Agent: README Reader'
    Send-Agy 'SessionStart' @{ modelName = 'gemini-other' } $child $cid
    Send-Agy 'PreInvocation' @{ invocationNum = 0 } $child $cid
    Assert-True 'agy: a subagent gets no file of its own' (-not (Test-Path $childFile))
    Assert-State 'agy: subagent start and model calls change nothing' 'working' 'Agent: README Reader'
    Send-Agy 'PreToolUse' ((New-AgyTool 'read_file' @{ Path = 'C:\work\my-project\README.md' }) + @{ modelName = 'gemini-other' }) $child $cid
    Assert-True 'agy: subagent tools print allow too' ($script:agyOut -eq '{"decision":"allow"}')
    Assert-State 'agy: subagent tool shows on the session' 'working' 'Reading README.md'
    Assert-True 'agy: not the subagent model' ((Get-State).model -ne 'gemini-other')
    Send-Agy 'PreToolUse' (New-AgyTool 'send_message' @{ Message = 'secret findings'; Recipient = $cid }) $child $cid
    Assert-State 'agy: subagent reporting back' 'working' 'Agent reporting back'
    Send-Agy 'PreInvocation' @{ invocationNum = 0 }
    Assert-State 'agy: session resumes after its subagent' 'working' 'Thinking'
    $s = Get-State
    Assert-True 'agy: same prompt, so the same turn (clock and counts kept)' ($s.turn_started_at -eq $turn -and $s.turn_tool_calls -eq 3)
    Assert-True 'agy: secrets of the subagent not stored' (-not ((Get-Content $file -Raw).Contains('secret')))
    Send-Agy 'Stop' (New-AgyStop) $child $cid
    Assert-State 'agy: subagent Stop while the session works changes nothing' 'working' 'Thinking'
    Send-Agy 'Stop' (New-AgyStop)
    Assert-State 'agy: then the final Stop -> done' 'idle' 'Done'

    # The other way round: the subagent's final Stop just before the session's, which then says
    # fullyIdle false. Seen live.
    Send-Agy 'PreInvocation' @{ invocationNum = 0 }
    Send-Agy 'PreToolUse' (New-AgyTool 'invoke_subagent' @{ Role = 'Checker' })
    Send-Agy 'Stop' (New-AgyStop 'NO_TOOL_CALL' $false)
    Send-Agy 'PreToolUse' (New-AgyTool 'send_message' @{}) $child $cid
    Send-Agy 'PreInvocation' @{ invocationNum = 0 }
    Send-Agy 'Stop' (New-AgyStop) $child $cid
    Assert-State 'agy: subagent done while the session still works: no change yet' 'working' 'Thinking'
    Send-Agy 'PreInvocation' @{ invocationNum = 1 }
    Send-Agy 'Stop' (New-AgyStop 'NO_TOOL_CALL' $false)
    Assert-State 'agy: then the session''s Stop counts as final' 'idle' 'Done'
    # But a tool call of the session's own in between: its Stop must be the final one.
    Send-Agy 'PreInvocation' @{ invocationNum = 0 }
    Send-Agy 'Stop' (New-AgyStop) $child $cid
    Send-Agy 'PreToolUse' (New-AgyTool 'invoke_subagent' @{ Role = 'Second' })
    Send-Agy 'Stop' (New-AgyStop 'NO_TOOL_CALL' $false)
    Assert-State 'agy: a not-final Stop after other work keeps working' 'working' 'Agent: Second'
    Send-Agy 'Stop' (New-AgyStop) $child $cid
    Assert-State 'agy: until its subagent stops' 'idle' 'Done'
    Send-Agy 'PreInvocation' @{ invocationNum = 0 }
    Send-Agy 'Stop' (New-AgyStop 'NO_TOOL_CALL' $true)
    Send-Agy 'PreInvocation' @{ invocationNum = 0 }
    Send-Agy 'Stop' (New-AgyStop) $child $cid
    Send-Agy 'Stop' @{ executionNum = 0; terminationReason = 'NO_TOOL_CALL'; error = ''; fullyIdle = $false; continuationActive = $true }
    Assert-State 'agy: a continuation keeps working even after a subagent stopped' 'working' 'Thinking'
    Send-Agy 'Stop' (New-AgyStop)
    # Seen live: the session's last Stop is not final (its subagent is still finishing), and
    # the subagent's Stop is the turn's last event. That one ends the turn.
    Send-Agy 'PreInvocation' @{ invocationNum = 0 }
    Send-Agy 'PreToolUse' (New-AgyTool 'invoke_subagent' @{ Role = 'Checker' })
    Send-Agy 'Stop' (New-AgyStop 'NO_TOOL_CALL' $false)
    Send-Agy 'PreToolUse' (New-AgyTool 'send_message' @{}) $child $cid
    Send-Agy 'PreInvocation' @{ invocationNum = 0 }
    Send-Agy 'Stop' (New-AgyStop 'NO_TOOL_CALL' $false)
    Assert-State 'agy: session stopped while its subagent finishes' 'working' 'Thinking'
    Send-Agy 'Stop' (New-AgyStop 'NO_TOOL_CALL' $false) $child $cid
    Assert-State 'agy: a subagent Stop that is not final changes nothing' 'working' 'Thinking'
    Send-Agy 'Stop' (New-AgyStop) $child $cid
    Assert-State 'agy: then the subagent''s final Stop -> done' 'idle' 'Done'
    $turn = (Get-State).turn_started_at
    $calls = (Get-State).turn_tool_calls
    # Should the subagent stop just before the session goes on, the session's next model call
    # continues the same turn.
    Send-Agy 'PreInvocation' @{ invocationNum = 0 }
    $s = Get-State
    Assert-True 'agy: session going on at once after that -> same turn' ($s.state -eq 'working' -and $s.turn_started_at -eq $turn -and $s.turn_tool_calls -eq $calls)
    Send-Agy 'Stop' (New-AgyStop)
    # A new prompt later starts a new turn (the time is set back here to stand for "later").
    Send-Agy 'PreInvocation' @{ invocationNum = 0 }
    Send-Agy 'PreToolUse' (New-AgyTool 'invoke_subagent' @{ Role = 'Checker' })
    Send-Agy 'Stop' (New-AgyStop 'NO_TOOL_CALL' $false)
    Send-Agy 'Stop' (New-AgyStop) $child $cid
    Assert-True 'agy: (ended by the subagent''s Stop)' ((Get-State).event -eq 'SubagentStop' -and (Get-State).turn_tool_calls -eq 1)
    $raw = (Get-Content $file -Raw) -replace '"updated_at":"[^"]+"', '"updated_at":"2026-01-01T00:00:00.000Z"'
    [IO.File]::WriteAllText($file, $raw)
    Send-Agy 'PreInvocation' @{ invocationNum = 0 }
    Assert-True 'agy: a later prompt after that -> new turn' ((Get-State).turn_tool_calls -eq 0)
    Send-Agy 'Stop' (New-AgyStop)
    # A subagent killed in /agents fires nothing (seen live): the session's not-final Stop is its
    # last event. The next prompt, a while later, is a new turn; right after its subagent's
    # report it is the same turn (tested above).
    Send-Agy 'PreInvocation' @{ invocationNum = 0 }
    Send-Agy 'PreToolUse' (New-AgyTool 'invoke_subagent' @{ Role = 'Sleeper' })
    Send-Agy 'Stop' (New-AgyStop 'NO_TOOL_CALL' $false)
    Send-Agy 'PreToolUse' (New-AgyTool 'run_command' @{ CommandLine = 'sleep 120'; toolSummary = 'Sleep' }) $child $cid
    Assert-State 'agy: (subagent running, then killed)' 'working' 'Sleep'
    $raw = (Get-Content $file -Raw) -replace '"updated_at":"[^"]+"', '"updated_at":"2026-01-01T00:00:00.000Z"'
    [IO.File]::WriteAllText($file, $raw)
    Send-Agy 'PreInvocation' @{ invocationNum = 0 }
    $s = Get-State
    Assert-True 'agy: next prompt after a killed subagent -> new turn' ($s.state -eq 'working' -and $s.action -eq 'Thinking' -and $s.turn_tool_calls -eq 0 -and $s.turn_started_at -ne '2026-01-01T00:00:00.000Z')
    Send-Agy 'Stop' (New-AgyStop)
    Assert-State 'agy: and its Stop ends it' 'idle' 'Done'
    Remove-Item $file
    Send-Agy 'PreToolUse' (New-AgyTool 'read_file' @{ Path = 'x.py' }) $child $cid
    Assert-True 'agy: a subagent never creates the session file' (@(Get-ChildItem $stateDir -Filter 'antigravity-*.json').Count -eq 0)

    # Resumed (agy -c): no SessionStart, so any event can create the file.
    Send-Agy 'PreInvocation' @{ invocationNum = 2 }
    Assert-State 'agy: resumed conversation -> working' 'working' 'Thinking'

    # Stop reasons.
    Send-Agy 'Stop' (New-AgyStop 'ERROR' $true "RESOURCE_EXHAUSTED: quota exceeded`nretry later")
    Assert-State 'agy: error -> API error' 'needs_you' 'API error: RESOURCE_EXHAUSTED: quota exceeded'
    # Seen live (agy 1.6.4 behind a proxy that refused): the URL goes, so the cause fits.
    Send-Agy 'Stop' (New-AgyStop 'ERROR' $true 'generating and executing: request failed: Post "https://example.googleapis.com/v1internal:streamGenerateContent?alt=sse": Bad Gateway')
    Assert-State 'agy: URL left out of an error' 'needs_you' 'API error: generating and executing: request failed: Post: Bad Gateway'
    Send-Agy 'Stop' (New-AgyStop 'ERROR' $true 'error sending request for url (https://example.com/v1/responses)')
    Assert-State 'agy: URL in brackets left out too' 'needs_you' 'API error: error sending request for url'
    Send-Agy 'PreInvocation' @{ invocationNum = 0 }
    Assert-State 'agy: resending after an error starts a turn' 'working' 'Thinking'
    Send-Agy 'Stop' (New-AgyStop 'ERROR')
    Assert-State 'agy: error without text' 'needs_you' 'API error'
    Send-Agy 'Stop' (New-AgyStop 'MAX_INVOCATIONS')
    Assert-State 'agy: step limit' 'needs_you' 'Stopped: step limit reached'
    Send-Agy 'Stop' (New-AgyStop 'MAX_TOKEN_BUDGET_EXCEEDED')
    Assert-State 'agy: token budget' 'needs_you' 'Stopped: token budget reached'
    Send-Agy 'Stop' (New-AgyStop 'USER_CANCELED')
    Assert-State 'agy: cancelled -> stopped' 'idle' 'Stopped'
    Send-Agy 'Stop' (New-AgyStop 'SOMETHING_NEW')
    Assert-State 'agy: an unknown reason -> done' 'idle' 'Done'
    Send-Agy 'PostInvocation' @{ invocationNum = 0 }
    Assert-State 'agy: PostInvocation changes nothing' 'idle' 'Done'
    Remove-Item $file

    # No cwd (no workspace): the first workspace folder.
    Send-Agy 'SessionStart' @{ cwd = ''; workspacePaths = @('C:\work\other-project') }
    Assert-True 'agy: project from workspacePaths when cwd is empty' ((Get-State).project -eq 'other-project')
    Remove-Item $file

    # The process: agy.exe, the hook's grandparent (agy -> cmd.exe -> hook). /new starts a new
    # conversation in the same agy.exe, firing nothing for the old one: SessionStart drops it.
    $env:AGENTLINE_PROCESS_NAMES = "$($me.ProcessName).exe"
    Send-Agy 'SessionStart'
    Send-Agy 'PreInvocation' @{ invocationNum = 0 }
    Assert-True 'agy: records the process id' ((Get-State).agent_pid -eq $PID)
    $otherFile = Join-Path $stateDir 'antigravity-other-agy.json'
    Set-Content $otherFile -Encoding UTF8 -Value '{"version":1,"agent":"antigravity","session_id":"other-agy","state":"idle","action":"Done","agent_pid":4242,"agent_started_at":"2026-12-01T10:00:00.0000000Z"}'
    $codexFile = Join-Path $stateDir "codex-$sid.json"
    Copy-Item $file $codexFile
    $new = 'cccccccc-1111-2222-3333-444444444444'
    Send-Agy 'SessionStart' @{} $new
    Assert-True 'agy: a new conversation in the same agy.exe drops the old one' (-not (Test-Path $file))
    Assert-True 'agy: the new one gets its file' (Test-Path (Join-Path $stateDir "antigravity-$new.json"))
    Assert-True 'agy: other agy processes and other agents are left alone' ((Test-Path $otherFile) -and (Test-Path $codexFile))
    $env:AGENTLINE_PROCESS_NAMES = $null
    Remove-Item $otherFile, $codexFile, (Join-Path $stateDir "antigravity-$new.json")

    Write-Host 'Hostile input'
    $hookArgs = @('--agent', 'codex')
    $file = Join-Path $stateDir "codex-$sid.json"
    $watch = [Diagnostics.Stopwatch]::StartNew()
    Send-Event @{ hook_event_name = 'PreToolUse'; turn_id = 't9'; tool_name = 'apply_patch'
        tool_input = @{ command = "*** Begin Patch`n*** Add File: a$(' ' * 40000)b.txt  `r`n+x`n*** End Patch" } }
    Assert-State 'codex: patch file name with 40,000 spaces' 'working' 'Writing a b.txt'
    Assert-True 'and it is quick' ($watch.Elapsed.TotalSeconds -lt 5)
    Send-Event @{ hook_event_name = 'SessionEnd' }
    $hookArgs = @()
    $file = Join-Path $stateDir "$sid.json"
    $long = 'x' * 100000
    Send-Event @{ hook_event_name = 'PreToolUse'; prompt_id = $long; permission_mode = $long; cwd = "C:\$long"
        tool_name = 'Write'; tool_input = @{ file_path = "C:\$long\end.txt" } }
    $s = Get-State
    Assert-True 'very long texts are cut' ((Get-Item $file).Length -lt 5000 -and $s.project.Length -le 120 -and $s.cwd.Length -le 1024)
    Assert-True 'a cut path keeps the file name' (@($s.turn_files)[0].EndsWith('\end.txt'))
    Send-Event @{ hook_event_name = 'SessionEnd'; reason = 'exit' }

    $hookArgs = @('--agent', 'someone-else')
    Send-Event @{ hook_event_name = 'UserPromptSubmit'; prompt = 'hi' }
    Assert-True 'unknown agent writes nothing' (@(Get-ChildItem $stateDir -Filter *.json).Count -eq 0)
    $hookArgs = @()
}
finally {
    $env:AGENTLINE_PROCESS_NAMES = $null
    Remove-Item $stateDir -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host ''
if ($failures -eq 0) { Write-Host 'All tests passed.' -ForegroundColor Green; exit 0 }
Write-Host "$failures test(s) failed." -ForegroundColor Red
exit 1
