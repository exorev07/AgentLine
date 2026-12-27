# Tests `AgentLine.exe --install-hooks` / `--remove-hooks` (src/AgentLine/HookSetup.cs) on
# scratch settings files in a temp folder, for Claude Code (settings.json), Codex (hooks.json)
# and Antigravity (~/.gemini/config/hooks.json). The real ~/.claude/settings.json is only read,
# to check that an install on a copy of it changes nothing when the hooks are already in place;
# the real Codex and Antigravity hooks.json must come out byte-identical.
#
#   powershell -ExecutionPolicy Bypass -File installer\test-hook-setup.ps1 [-Exe <AgentLine.exe>]
#
# Without -Exe it builds the app into a temp folder first.
param([string]$Exe)

$ErrorActionPreference = 'Stop'
$failed = 0

if (-not $Exe) {
    $build = Join-Path ([IO.Path]::GetTempPath()) 'agentline-test-build'
    & dotnet build (Join-Path $PSScriptRoot '..\src\AgentLine') -c Release -o $build --nologo -v quiet | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
    $Exe = Join-Path $build 'AgentLine.exe'
}

$dir = Join-Path ([IO.Path]::GetTempPath()) ('agentline-hooktest-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $dir | Out-Null
$file = Join-Path $dir 'settings.json'

# The broken-file cases below write to AgentLine's real error.log; put it back as it was after.
$errorLog = Join-Path $env:LOCALAPPDATA 'AgentLine\error.log'
$errorLogBefore = if (Test-Path -LiteralPath $errorLog) { [IO.File]::ReadAllBytes($errorLog) } else { $null }

# The app is a GUI exe, so wait for it explicitly and read its exit code.
function Invoke-Setup([string]$mode, [string]$path = $file) {
    $p = Start-Process -FilePath $Exe -ArgumentList "--$mode-hooks", '--settings-path', "`"$path`"" -Wait -PassThru
    return $p.ExitCode
}
function Invoke-CodexSetup([string]$mode, [string]$path) {
    $p = Start-Process -FilePath $Exe -ArgumentList "--$mode-hooks", '--codex-hooks-path', "`"$path`"" -Wait -PassThru
    return $p.ExitCode
}
function Invoke-AgySetup([string]$mode, [string]$path) {
    $p = Start-Process -FilePath $Exe -ArgumentList "--$mode-hooks", '--antigravity-hooks-path', "`"$path`"" -Wait -PassThru
    return $p.ExitCode
}
function Assert-True([string]$name, [bool]$ok) {
    if ($ok) { Write-Host "  ok    $name" } else { Write-Host "  FAIL  $name" -ForegroundColor Red; $script:failed++ }
}
function Get-Backups { @(Get-ChildItem -LiteralPath $dir -Filter 'settings.json.agentline-backup-*') }
function Get-Ours($json) {
    $n = 0
    foreach ($evt in $json.hooks.PSObject.Properties) {
        foreach ($g in @($evt.Value)) { foreach ($h in @($g.hooks)) { if ($h.command -like '*agentline-hook*') { $n++ } } }
    }
    return $n
}

$realCodex = Join-Path $(if ($env:CODEX_HOME) { $env:CODEX_HOME } else { Join-Path $HOME '.codex' }) 'hooks.json'
$realCodexBefore = if (Test-Path -LiteralPath $realCodex) { [IO.File]::ReadAllBytes($realCodex) } else { $null }
$realAgy = Join-Path $HOME '.gemini\config\hooks.json'
$realAgyBefore = if (Test-Path -LiteralPath $realAgy) { [IO.File]::ReadAllBytes($realAgy) } else { $null }

try {
    Write-Host 'No settings file'
    Assert-True 'exit code 0' ((Invoke-Setup install) -eq 0)
    $j = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
    Assert-True 'one entry per event (10)' ((Get-Ours $j) -eq 10)
    Assert-True 'tool events have matcher *' ($j.hooks.PreToolUse[0].matcher -eq '*' -and $j.hooks.PermissionRequest[0].matcher -eq '*')
    Assert-True 'other events have no matcher' ($null -eq $j.hooks.Stop[0].PSObject.Properties['matcher'])
    Assert-True 'quoted path with forward slashes' ($j.hooks.Stop[0].hooks[0].command -match '^"[^\\]+/AgentLine/agentline-hook\.exe"$')
    Assert-True 'no backup of a missing file' ((Get-Backups).Count -eq 0)

    Write-Host 'Existing settings and hooks'
    $original = @'
{
  "model": "opus",
  "statusLine": { "type": "command", "command": "echo <ok> & 'fine' \u00e9" },
  "hooks": {
    "PreToolUse": [ { "matcher": "Bash", "hooks": [ { "type": "command", "command": "my-check.exe" } ] } ],
    "Stop": [ { "hooks": [ { "type": "command", "command": "C:/old/place/agentline-hook.exe" } ] } ]
  },
  "big": 12345678901234567890
}
'@
    Set-Content -LiteralPath $file -Value $original -Encoding UTF8
    $originalText = Get-Content -LiteralPath $file -Raw
    Assert-True 'exit code 0' ((Invoke-Setup install) -eq 0)
    $text = Get-Content -LiteralPath $file -Raw -Encoding UTF8   # written without a BOM
    $j = $text | ConvertFrom-Json
    Assert-True 'backup made' ((Get-Backups).Count -eq 1)
    Assert-True 'backup is the original' ((Get-Content -LiteralPath (Get-Backups)[0].FullName -Raw) -eq $originalText)
    Assert-True 'other settings kept' ($j.model -eq 'opus')
    Assert-True 'text kept readable' ($text.Contains("echo <ok> & 'fine' " + [char]0xe9))
    Assert-True 'big number kept exactly' ($text.Contains('12345678901234567890'))
    Assert-True 'user hook kept, ours after it' ($j.hooks.PreToolUse[0].hooks[0].command -eq 'my-check.exe' -and $j.hooks.PreToolUse[1].hooks[0].command -like '*agentline-hook*')
    Assert-True 'old AgentLine entry replaced' ((Get-Ours $j) -eq 10 -and -not $text.Contains('C:/old/place'))

    Write-Host 'Install again'
    $before = Get-Content -LiteralPath $file -Raw
    Start-Sleep -Seconds 1   # backups are named by the second
    Assert-True 'exit code 0' ((Invoke-Setup install) -eq 0)
    Assert-True 'file not rewritten' ((Get-Content -LiteralPath $file -Raw) -eq $before)
    Assert-True 'no new backup' ((Get-Backups).Count -eq 1)

    Write-Host 'Install again with another tool''s hook after ours'
    $j = $before | ConvertFrom-Json
    $j.hooks.Stop = @($j.hooks.Stop) + [pscustomobject]@{ hooks = @([pscustomobject]@{ type = 'command'; command = 'later.exe' }) }
    [IO.File]::WriteAllText($file, ($j | ConvertTo-Json -Depth 10))
    $later = Get-Content -LiteralPath $file -Raw
    Assert-True 'exit code 0' ((Invoke-Setup install) -eq 0)
    Assert-True 'file not rewritten' ((Get-Content -LiteralPath $file -Raw) -eq $later)
    $changed = $later.Replace('"timeout":  10', '"timeout":  9').Replace('"timeout": 10', '"timeout": 9')
    [IO.File]::WriteAllText($file, $changed)
    $code = Invoke-Setup install
    $j = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
    Assert-True 'an entry that differs is put right where it stands' ($code -eq 0 -and $changed -ne $later -and
        $j.hooks.Stop[0].hooks[0].timeout -eq 10 -and $j.hooks.Stop[1].hooks[0].command -eq 'later.exe' -and @($j.hooks.Stop).Count -eq 2)
    Get-Backups | Select-Object -Skip 1 | Remove-Item

    Write-Host 'Places kept (Codex trusts a hook by its event and place in the list)'
    $placed = @'
{
  "hooks": {
    "Stop": [
      { "hooks": [ { "type": "command", "command": "first.exe" } ] },
      { "hooks": [ { "type": "command", "command": "C:/old/agentline-hook.exe", "timeout": 10 } ] },
      { "hooks": [ { "type": "command", "command": "last.exe" } ] }
    ],
    "SessionStart": [
      { "hooks": [ { "type": "command", "command": "C:/old/agentline-hook.exe" } ] },
      { "hooks": [ { "type": "command", "command": "herdr.exe" } ] }
    ],
    "PreToolUse": [
      { "matcher": "*", "hooks": [ { "type": "command", "command": "C:/old/agentline-hook.exe" }, { "type": "command", "command": "mixed.exe" } ] }
    ],
    "Elsewhere": [
      { "hooks": [ { "type": "command", "command": "C:/old/agentline-hook.exe" } ] },
      { "hooks": [ { "type": "command", "command": "keep.exe" } ] }
    ]
  }
}
'@
    [IO.File]::WriteAllText($file, $placed)
    Assert-True 'exit code 0' ((Invoke-Setup install) -eq 0)
    $j = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
    Assert-True 'ours replaced in the middle, theirs before and after it stay' ((@($j.hooks.Stop | ForEach-Object { $_.hooks[0].command }) -join ',') -eq
        ('first.exe,' + $j.hooks.Stop[1].hooks[0].command + ',last.exe') -and $j.hooks.Stop[1].hooks[0].command -like '*AgentLine/agentline-hook.exe"')
    Assert-True 'ours first stays first, the next tool''s stays second' ($j.hooks.SessionStart[0].hooks[0].command -like '*AgentLine/agentline-hook.exe"' -and
        $j.hooks.SessionStart[1].hooks[0].command -eq 'herdr.exe')
    Assert-True 'ours taken out of a shared entry, which stays first; ours added after it' ($j.hooks.PreToolUse[0].hooks[0].command -eq 'mixed.exe' -and
        @($j.hooks.PreToolUse[0].hooks).Count -eq 1 -and $j.hooks.PreToolUse[1].hooks[0].command -like '*agentline-hook*')
    Assert-True 'ours taken out of an event we don''t use, theirs kept' (@($j.hooks.Elsewhere).Count -eq 1 -and $j.hooks.Elsewhere[0].hooks[0].command -eq 'keep.exe')
    Assert-True 'events keep their order, new ones after them' ((@($j.hooks.PSObject.Properties.Name) | Select-Object -First 4) -join ',' -eq 'Stop,SessionStart,PreToolUse,Elsewhere' -and
        (Get-Ours $j) -eq 10)
    Get-Backups | Select-Object -Skip 1 | Remove-Item

    Write-Host 'Line endings kept'
    foreach ($nl in @(@('LF', "`n"), @('CRLF', "`r`n"))) {
        [IO.File]::WriteAllText($file, ('{' + $nl[1] + '  "model": "opus"' + $nl[1] + '}' + $nl[1]))
        Invoke-Setup install | Out-Null
        $text = [IO.File]::ReadAllText($file)
        $other = if ($nl[0] -eq 'LF') { $text.Contains("`r") } else { ($text -replace "`r`n", '').Contains("`n") }
        Assert-True "$($nl[0]) file stays $($nl[0])" ((Get-Ours ($text | ConvertFrom-Json)) -eq 10 -and $text.EndsWith('}' + $nl[1]) -and -not $other)
    }
    Get-Backups | Select-Object -Skip 1 | Remove-Item

    Write-Host 'Install over an older version''s hooks (no Interrupt yet)'
    $j = $before | ConvertFrom-Json
    $j.hooks.PSObject.Properties.Remove('Interrupt')
    $olderText = $j | ConvertTo-Json -Depth 10
    [IO.File]::WriteAllText($file, $olderText)
    Assert-True 'exit code 0' ((Invoke-Setup install) -eq 0)
    $j = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
    Assert-True 'Interrupt added, nothing doubled' ((Get-Ours $j) -eq 10 -and @($j.hooks.Interrupt).Count -eq 1)
    $older = $olderText | ConvertFrom-Json
    Assert-True 'everything else as it was, Interrupt last' (((@($j.hooks.PSObject.Properties.Name) -join ',') -eq ((@($older.hooks.PSObject.Properties.Name) + 'Interrupt') -join ',')) -and
        (($j.hooks.PSObject.Properties | Where-Object Name -ne 'Interrupt' | ForEach-Object { $_.Value | ConvertTo-Json -Depth 9 -Compress }) -join '|') -eq
        (($older.hooks.PSObject.Properties | ForEach-Object { $_.Value | ConvertTo-Json -Depth 9 -Compress }) -join '|'))
    Get-Backups | Select-Object -Skip 1 | Remove-Item
    [IO.File]::WriteAllText($file, $before)

    Write-Host 'Remove'
    Start-Sleep -Seconds 1
    Assert-True 'exit code 0' ((Invoke-Setup remove) -eq 0)
    $j = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
    Assert-True 'no AgentLine entries left' ((Get-Ours $j) -eq 0)
    Assert-True 'user hook kept' ($j.hooks.PreToolUse[0].hooks[0].command -eq 'my-check.exe')
    Assert-True 'emptied events removed' ($null -eq $j.hooks.PSObject.Properties['Stop'])
    Assert-True 'backup made' ((Get-Backups).Count -eq 2)

    Write-Host 'Remove when only ours were there'
    Remove-Item -LiteralPath $file
    Invoke-Setup install | Out-Null
    Invoke-Setup remove | Out-Null
    $j = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
    Assert-True 'empty hooks object removed' ($null -eq $j.PSObject.Properties['hooks'])

    Write-Host 'Remove with nothing to remove'
    Set-Content -LiteralPath $file -Value '{ "model": "opus" }' -Encoding UTF8
    $before = Get-Content -LiteralPath $file -Raw
    Assert-True 'exit code 0' ((Invoke-Setup remove) -eq 0)
    Assert-True 'file not rewritten' ((Get-Content -LiteralPath $file -Raw) -eq $before)
    # A user's own empty "hooks", or empty event list, isn't tidied away when nothing of ours was there.
    foreach ($empty in '{ "hooks": {} }', '{ "hooks": { "Stop": [] } }', '{ "hooks": null }') {
        Set-Content -LiteralPath $file -Value $empty -Encoding UTF8
        $before = Get-Content -LiteralPath $file -Raw
        $backups = (Get-Backups).Count
        Assert-True "$empty`: exit code 0, not rewritten, no backup" ((Invoke-Setup remove) -eq 0 -and
            (Get-Content -LiteralPath $file -Raw) -eq $before -and (Get-Backups).Count -eq $backups)
    }

    Write-Host 'Broken files are left alone'
    foreach ($bad in '{ "model": ', '[1, 2]', '{ "hooks": [] }', '{ "hooks": { "Stop": 5 } }') {
        Set-Content -LiteralPath $file -Value $bad -Encoding UTF8
        $before = Get-Content -LiteralPath $file -Raw
        $code = Invoke-Setup install
        Assert-True "exit code 1 and untouched: $bad" ($code -eq 1 -and (Get-Content -LiteralPath $file -Raw) -eq $before)
    }

    $real = Join-Path $HOME '.claude\settings.json'
    if (Test-Path -LiteralPath $real) {
        Write-Host 'Copy of the real settings file'
        $copyDir = Join-Path $dir 'real'
        New-Item -ItemType Directory -Path $copyDir | Out-Null
        $copy = Join-Path $copyDir 'settings.json'
        Copy-Item -LiteralPath $real -Destination $copy
        $hasOurs = (Get-Ours (Get-Content -LiteralPath $copy -Raw | ConvertFrom-Json)) -eq 10
        $before = Get-Content -LiteralPath $copy -Raw
        Assert-True 'exit code 0' ((Invoke-Setup install $copy) -eq 0)
        if ($hasOurs) {
            Assert-True 'already installed: unchanged' ((Get-Content -LiteralPath $copy -Raw) -eq $before)
        } else {
            Assert-True 'hooks added' ((Get-Ours (Get-Content -LiteralPath $copy -Raw | ConvertFrom-Json)) -eq 10)
        }
    }

    Write-Host 'Codex hooks.json'
    $codexFile = Join-Path $dir 'codex\hooks.json'
    $claudeBefore = Get-Content -LiteralPath $file -Raw
    Assert-True 'exit code 0, file and folder made' ((Invoke-CodexSetup install $codexFile) -eq 0 -and (Test-Path -LiteralPath $codexFile))
    Assert-True 'Claude Code file not touched by a Codex-only run' ((Get-Content -LiteralPath $file -Raw) -eq $claudeBefore)
    $j = Get-Content -LiteralPath $codexFile -Raw | ConvertFrom-Json
    Assert-True 'one entry per event (10)' ((Get-Ours $j) -eq 10)
    Assert-True 'Codex events' ($null -ne $j.hooks.Interrupt -and $null -ne $j.hooks.PostModelRequest -and $null -eq $j.hooks.PSObject.Properties['Notification'])
    Assert-True 'tool events have matcher .*' ($j.hooks.PreToolUse[0].matcher -eq '.*' -and $j.hooks.PostToolUse[0].matcher -eq '.*')
    Assert-True 'other events have no matcher' ($null -eq $j.hooks.Stop[0].PSObject.Properties['matcher'])
    Assert-True 'timeouts: 3 s for SessionEnd and Interrupt, else 10' ($j.hooks.SessionEnd[0].hooks[0].timeout -eq 3 -and $j.hooks.Interrupt[0].hooks[0].timeout -eq 3 -and $j.hooks.Stop[0].hooks[0].timeout -eq 10)
    $command = $j.hooks.Stop[0].hooks[0].command
    Assert-True 'PowerShell command with --agent codex' ($command -match "^& '.+\\agentline-hook\.exe' --agent codex$")

    # The command must really run in PowerShell, as Codex runs it: try it with the hook just
    # built in hooks\bin (if there) in place of the installed one, on a scratch state folder.
    $builtHook = Join-Path $PSScriptRoot '..\hooks\bin\agentline-hook.exe'
    if (Test-Path -LiteralPath $builtHook) {
        $installed = ($command -replace "^& '(.+)' --agent codex$", '$1') -replace "''", "'"
        $tryCommand = $command.Replace("'" + $installed.Replace("'", "''") + "'", "'" + (Resolve-Path $builtHook).Path.Replace("'", "''") + "'")
        $env:AGENTLINE_STATE_DIR = Join-Path $dir 'state'
        '{"session_id":"abc","cwd":"C:\\x\\demo","hook_event_name":"SessionStart","model":"gpt-6.3-astra"}' |
            powershell -NoProfile -NonInteractive -Command $tryCommand
        $env:AGENTLINE_STATE_DIR = $null
        Assert-True 'command runs in PowerShell and writes a Codex state file' (Test-Path -LiteralPath (Join-Path $dir 'state\codex-abc.json'))
    }

    $codexBefore = Get-Content -LiteralPath $codexFile -Raw
    Assert-True 'install again: unchanged' ((Invoke-CodexSetup install $codexFile) -eq 0 -and (Get-Content -LiteralPath $codexFile -Raw) -eq $codexBefore)
    $codexUser = @'
{
  "hooks": {
    "Stop": [ { "hooks": [ { "type": "command", "command": "notify.exe", "timeout": 5 } ] } ]
  }
}
'@
    Set-Content -LiteralPath $codexFile -Value $codexUser -Encoding UTF8
    Assert-True 'user hooks kept' ((Invoke-CodexSetup install $codexFile) -eq 0 -and ((Get-Content -LiteralPath $codexFile -Raw | ConvertFrom-Json).hooks.Stop[0].hooks[0].command -eq 'notify.exe'))
    Assert-True 'remove: exit code 0' ((Invoke-CodexSetup remove $codexFile) -eq 0)
    $j = Get-Content -LiteralPath $codexFile -Raw | ConvertFrom-Json
    Assert-True 'remove: only ours gone' ((Get-Ours $j) -eq 0 -and $j.hooks.Stop[0].hooks[0].command -eq 'notify.exe')
    Set-Content -LiteralPath $codexFile -Value '{ "hooks": ' -Encoding UTF8
    Assert-True 'broken Codex file: exit code 1, untouched' ((Invoke-CodexSetup install $codexFile) -eq 1 -and (Get-Content -LiteralPath $codexFile -Raw).Trim() -eq '{ "hooks":')

    Write-Host 'Antigravity hooks.json'
    $agyFile = Join-Path $dir 'gemini\config\hooks.json'
    $codexBefore = Get-Content -LiteralPath $codexFile -Raw
    Assert-True 'exit code 0, file and folder made' ((Invoke-AgySetup install $agyFile) -eq 0 -and (Test-Path -LiteralPath $agyFile))
    Assert-True 'other agents'' files not touched by an Antigravity-only run' ((Get-Content -LiteralPath $file -Raw) -eq $claudeBefore -and (Get-Content -LiteralPath $codexFile -Raw) -eq $codexBefore)
    $j = Get-Content -LiteralPath $agyFile -Raw | ConvertFrom-Json
    $g = $j.agentline
    Assert-True 'one group, "agentline", with the five events' (@($j.PSObject.Properties).Count -eq 1 -and
        (@($g.PSObject.Properties.Name) -join ',') -eq 'SessionStart,PreInvocation,PreToolUse,PostToolUse,Stop')
    Assert-True 'tool events wrapped with matcher *' ($g.PreToolUse[0].matcher -eq '*' -and $g.PostToolUse[0].hooks[0].command -like '*--event PostToolUse')
    Assert-True 'other events: plain handlers' ($null -eq $g.Stop[0].PSObject.Properties['matcher'] -and $g.Stop[0].type -eq 'command' -and $g.Stop[0].timeout -eq 10)
    $command = $g.Stop[0].command
    Assert-True 'cmd command: call, quoted path, agent and event' ($command -match '^call ".+\\agentline-hook\.exe" --agent antigravity --event Stop$')

    # The command must really run in cmd.exe, as Antigravity runs it, and print its answer:
    # try it with the hook just built in hooks\bin (if there), from a folder with ( ) & in its
    # name, on a scratch state folder.
    if (Test-Path -LiteralPath $builtHook) {
        $oddDir = Join-Path $dir 'odd (x) & y'
        New-Item -ItemType Directory -Path $oddDir | Out-Null
        Copy-Item -LiteralPath $builtHook -Destination $oddDir
        $tryCommand = ($g.PreToolUse[0].hooks[0].command -replace '"[^"]+"', ('"' + (Join-Path $oddDir 'agentline-hook.exe') + '"'))
        $env:AGENTLINE_STATE_DIR = Join-Path $dir 'state'
        $in = Join-Path $dir 'agy-event.json'
        [IO.File]::WriteAllText($in, '{"conversationId":"agy1","cwd":"C:\\x\\demo","toolCall":{"name":"read_file","args":{"Path":"C:\\x\\demo\\a.py"}}}')
        # The three ways a program may hand cmd.exe a command line.
        foreach ($how in @(@('/c', "/c $tryCommand"), @('/c in quotes', "/c `"$tryCommand`""), @('/s /c', "/s /c `"$tryCommand`""))) {
            $psi = New-Object Diagnostics.ProcessStartInfo 'cmd.exe', $how[1]
            $psi.UseShellExecute = $false; $psi.RedirectStandardInput = $true; $psi.RedirectStandardOutput = $true
            $p = [Diagnostics.Process]::Start($psi)
            $p.StandardInput.Write([IO.File]::ReadAllText($in)); $p.StandardInput.Close()
            $out = $p.StandardOutput.ReadToEnd(); $p.WaitForExit()
            Assert-True "command runs in cmd.exe $($how[0]) and prints allow" ($out -eq '{"decision":"allow"}')
        }
        $env:AGENTLINE_STATE_DIR = $null
        Assert-True 'and writes an Antigravity state file' (Test-Path -LiteralPath (Join-Path $dir 'state\antigravity-agy1.json'))
    }

    $agyBefore = Get-Content -LiteralPath $agyFile -Raw
    Assert-True 'install again: unchanged, no backup' ((Invoke-AgySetup install $agyFile) -eq 0 -and (Get-Content -LiteralPath $agyFile -Raw) -eq $agyBefore -and
        @(Get-ChildItem -LiteralPath (Split-Path $agyFile) -Filter 'hooks.json.agentline-backup-*').Count -eq 0)
    $agyUser = @'
{
  "notify": {
    "Stop": [ { "type": "command", "command": "notify.exe", "timeout": 5 } ]
  },
  "off": {
    "enabled": false,
    "PreToolUse": [ { "matcher": "run_command", "hooks": [ { "command": "guard.exe" } ] } ]
  },
  "copied": {
    "Stop": [ { "type": "command", "command": "\"C:\\old\\agentline-hook.exe\" --agent antigravity --event Stop" } ],
    "PreToolUse": [ { "matcher": "*", "hooks": [ { "command": "\"C:\\old\\agentline-hook.exe\" --agent antigravity --event PreToolUse" }, { "command": "mine.exe" } ] } ]
  }
}
'@
    Set-Content -LiteralPath $agyFile -Value $agyUser -Encoding UTF8
    $userBefore = (Get-Content -LiteralPath $agyFile -Raw | ConvertFrom-Json)
    Assert-True 'install into a file with other groups: exit code 0' ((Invoke-AgySetup install $agyFile) -eq 0)
    $j = Get-Content -LiteralPath $agyFile -Raw | ConvertFrom-Json
    Assert-True 'their groups kept as they were' (($j.notify | ConvertTo-Json -Depth 9) -eq ($userBefore.notify | ConvertTo-Json -Depth 9) -and
        ($j.off | ConvertTo-Json -Depth 9) -eq ($userBefore.off | ConvertTo-Json -Depth 9))
    Assert-True 'a copy of ours elsewhere taken out, their own hook beside it kept' ($null -eq $j.copied.PSObject.Properties['Stop'] -and
        @($j.copied.PreToolUse[0].hooks).Count -eq 1 -and $j.copied.PreToolUse[0].hooks[0].command -eq 'mine.exe')
    Assert-True 'ours added after theirs' ((@($j.PSObject.Properties.Name) -join ',') -eq 'notify,off,copied,agentline')
    Assert-True 'a backup made' (@(Get-ChildItem -LiteralPath (Split-Path $agyFile) -Filter 'hooks.json.agentline-backup-*').Count -eq 1)
    Assert-True 'remove: exit code 0' ((Invoke-AgySetup remove $agyFile) -eq 0)
    $j = Get-Content -LiteralPath $agyFile -Raw | ConvertFrom-Json
    Assert-True 'remove: our group gone, theirs kept' ((@($j.PSObject.Properties.Name) -join ',') -eq 'notify,off,copied')
    Invoke-AgySetup install $agyFile | Out-Null
    $j = Get-Content -LiteralPath $agyFile -Raw | ConvertFrom-Json
    $j.agentline.Stop[0].timeout = 9
    $moved = [ordered]@{ notify = $j.notify; agentline = $j.agentline; off = $j.off; copied = $j.copied }
    [IO.File]::WriteAllText($agyFile, ($moved | ConvertTo-Json -Depth 10))
    Assert-True 'a changed group of ours put right where it stands' ((Invoke-AgySetup install $agyFile) -eq 0 -and
        (@((Get-Content -LiteralPath $agyFile -Raw | ConvertFrom-Json).PSObject.Properties.Name) -join ',') -eq 'notify,agentline,off,copied' -and
        (Get-Content -LiteralPath $agyFile -Raw | ConvertFrom-Json).agentline.Stop[0].timeout -eq 10)
    Invoke-AgySetup remove $agyFile | Out-Null
    Set-Content -LiteralPath $agyFile -Value '{ "agentline": { "Stop": [ { "command": "someone-else.exe" } ] } }' -Encoding UTF8
    Assert-True 'a group "agentline" that is not ours: exit code 1, untouched' ((Invoke-AgySetup install $agyFile) -eq 1 -and
        (Get-Content -LiteralPath $agyFile -Raw).Contains('someone-else.exe'))
    Remove-Item -LiteralPath $agyFile
    Assert-True 'install then remove from nothing: an empty object left' ((Invoke-AgySetup install $agyFile) -eq 0 -and (Invoke-AgySetup remove $agyFile) -eq 0 -and
        (Get-Content -LiteralPath $agyFile -Raw).Trim() -eq '{}')
    Set-Content -LiteralPath $agyFile -Value '[1, 2]' -Encoding UTF8
    Assert-True 'not a JSON object: exit code 1, untouched' ((Invoke-AgySetup install $agyFile) -eq 1 -and (Get-Content -LiteralPath $agyFile -Raw).Trim() -eq '[1, 2]')

    $realAgyAfter = if (Test-Path -LiteralPath $realAgy) { [IO.File]::ReadAllBytes($realAgy) } else { $null }
    Assert-True 'real Antigravity hooks.json untouched' ([Convert]::ToBase64String([byte[]]@($realAgyBefore)) -eq [Convert]::ToBase64String([byte[]]@($realAgyAfter)))

    $realCodexAfter = if (Test-Path -LiteralPath $realCodex) { [IO.File]::ReadAllBytes($realCodex) } else { $null }
    Assert-True 'real Codex hooks.json untouched' ([Convert]::ToBase64String([byte[]]@($realCodexBefore)) -eq [Convert]::ToBase64String([byte[]]@($realCodexAfter)))
}
finally {
    Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
    if ($null -ne $errorLogBefore) { [IO.File]::WriteAllBytes($errorLog, $errorLogBefore) }
    elseif (Test-Path -LiteralPath $errorLog) { Remove-Item -LiteralPath $errorLog }
}

if ($failed) { Write-Host "`n$failed test(s) failed." -ForegroundColor Red; exit 1 }
Write-Host "`nAll tests passed."
