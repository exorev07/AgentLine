# Tests `AgentLine.exe --install-hooks` / `--remove-hooks` (src/AgentLine/HookSetup.cs) on
# scratch settings files in a temp folder, for Claude Code (settings.json) and Codex
# (hooks.json). The real ~/.claude/settings.json is only read, to check that an install on a
# copy of it changes nothing when the hooks are already in place; the real Codex hooks.json
# must come out byte-identical.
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

try {
    Write-Host 'No settings file'
    Assert-True 'exit code 0' ((Invoke-Setup install) -eq 0)
    $j = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
    Assert-True 'one entry per event (9)' ((Get-Ours $j) -eq 9)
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
    Assert-True 'old AgentLine entry replaced' ((Get-Ours $j) -eq 9 -and -not $text.Contains('C:/old/place'))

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
    Assert-True 'an entry that differs is put right' ((Invoke-Setup install) -eq 0 -and $changed -ne $later -and
        (Get-Content -LiteralPath $file -Raw | ConvertFrom-Json).hooks.Stop[1].hooks[0].timeout -eq 10)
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
        $hasOurs = (Get-Ours (Get-Content -LiteralPath $copy -Raw | ConvertFrom-Json)) -eq 9
        $before = Get-Content -LiteralPath $copy -Raw
        Assert-True 'exit code 0' ((Invoke-Setup install $copy) -eq 0)
        if ($hasOurs) {
            Assert-True 'already installed: unchanged' ((Get-Content -LiteralPath $copy -Raw) -eq $before)
        } else {
            Assert-True 'hooks added' ((Get-Ours (Get-Content -LiteralPath $copy -Raw | ConvertFrom-Json)) -eq 9)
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
