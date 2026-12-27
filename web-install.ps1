# Downloads the latest AgentLine installer from GitHub, checks it and runs it. Nothing is
# installed until you go through the installer's own pages. Run it in PowerShell with:
#
#   irm https://raw.githubusercontent.com/exorev07/AgentLine/main/web-install.ps1 | iex
#
# (install.ps1 is something else: it builds AgentLine from source.)
#
# Keep this file plain ASCII, short and easy to check: people run it straight from the web.

# In a block of its own (& { ... }), so no variable or setting stays behind in the user's
# PowerShell window. Errors use throw, never exit, which would close that window.
& {
    $ErrorActionPreference = 'Stop'
    # Windows PowerShell 5.1's progress bar makes large downloads many times slower.
    $ProgressPreference = 'SilentlyContinue'

    $repo = 'exorev07/AgentLine'

    # AgentLine installs for one Windows account and needs no admin rights. From a window run
    # as administrator the installer, and the AgentLine it starts, would run as administrator
    # too, and in another account's window everything would go into that account instead.
    $me = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    if ($me.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        Write-Warning ('This PowerShell window is running as administrator. AgentLine needs no admin ' +
            'rights and installs for the account that runs it: a normal PowerShell window is recommended.')
        # A window that can't ask (-NonInteractive) counts as no.
        $answer = try { Read-Host 'Install from this window anyway? (y/N)' } catch { '' }
        if ($answer -notmatch '^\s*y') { Write-Host 'Nothing was installed.'; return }
    }

    Write-Host 'Finding the latest AgentLine release...'
    $release = Invoke-RestMethod "https://api.github.com/repos/$repo/releases/latest" -UseBasicParsing
    $tag = $release.tag_name
    if ($tag -notmatch '^v\d+\.\d+\.\d+$') { throw "Unexpected release tag from GitHub: '$tag'." }

    $name = "AgentLine-Setup-$($tag.Substring(1)).exe"
    $asset = $release.assets | Where-Object { $_.name -eq $name } | Select-Object -First 1
    if (-not $asset) { throw "Release $tag has no $name." }

    # GitHub works out each release file's SHA-256 itself. Without one, don't run the file.
    if ($asset.digest -notmatch '^sha256:[0-9a-f]{64}$') { throw "GitHub lists no SHA-256 for $name." }
    $expected = $asset.digest.Substring(7)

    # A new folder with a random name, so no other file can already be there.
    $folder = Join-Path ([IO.Path]::GetTempPath()) "AgentLine-$([guid]::NewGuid())"
    $setup = Join-Path $folder $name
    [void][IO.Directory]::CreateDirectory($folder)
    try {
        Write-Host "Downloading $name ($([math]::Round($asset.size / 1MB)) MB)..."
        # The address is built here, not taken from the answer, so it's always this repository's.
        Invoke-WebRequest "https://github.com/$repo/releases/download/$tag/$name" -OutFile $setup -UseBasicParsing

        # .NET directly: Get-FileHash can fail to load in 5.1 when it's started from PowerShell 7.
        $sha256 = [Security.Cryptography.SHA256]::Create()
        $stream = [IO.File]::OpenRead($setup)
        try { $actual = [BitConverter]::ToString($sha256.ComputeHash($stream)).Replace('-', '') }
        finally { $stream.Dispose(); $sha256.Dispose() }
        if ($actual -ne $expected) {
            throw "The download doesn't match GitHub's SHA-256, so it wasn't run. Please try again."
        }

        Write-Host 'SHA-256 matches. Opening the installer...'
        # Not -Wait: that would also wait for AgentLine itself, which the installer starts.
        $process = Start-Process $setup -PassThru
        [void]$process.Handle  # keeps the exit code readable after it ends
        $process.WaitForExit()

        # Inno Setup's exit codes: 2 and 5 mean the user cancelled.
        if ($process.ExitCode -eq 0) {
            Write-Host "AgentLine $($tag.Substring(1)) is installed. Restart any Claude Code, Codex or Antigravity sessions that are open."
        }
        elseif ($process.ExitCode -in 2, 5) { Write-Host 'Installation cancelled.' }
        else { throw "The installer stopped with exit code $($process.ExitCode)." }
    }
    finally {
        # Best effort: a leftover file in the temp folder does no harm.
        try { [IO.Directory]::Delete($folder, $true) } catch { }
    }
}
