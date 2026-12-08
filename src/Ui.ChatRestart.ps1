# Ui.ChatRestart.ps1 - the restart Claude Desktop needs before it lists chats that were moved or pulled into a profile:
# the warning before it, the list of Code sessions that were working when the switcher restarted the profile, and the
# notice that names them afterwards. Restarts the user does by hand are not tracked. ASCII only, like the rest of the script.
# Uses $script:SwitcherHome, Get-CodeSessionRoot, Get-RunningProfileMap, Restart-ClaudeProfile, Invoke-LaunchProfile, Show-Message.

# ---- the sessions that are working now ---------------------------------------------------------------------------------------

# A Code session is working while its record holds an open turn: turnOpenAt is set and newer than lastTurnEdgeAt (checked on
# the records of a live profile on 2026-12-04: idle sessions have no turnOpenAt, running ones have it a few ms after the edge).
# A record whose turn opened more than $MaxAgeHours ago is a leftover of a crash, not work in progress. Returns
# @{ Id; Title; Cwd; CliSessionId } per working session of the profile. A chat under two account folders is listed once, and
# -ExcludeIds leaves out chats that were just copied in: they are not work of this profile.
function Get-ClaudeWorkingSessions {
    param([Parameter(Mandatory)]$Profile, [double]$MaxAgeHours = 12, [string[]]$ExcludeIds = @())
    $root = Get-CodeSessionRoot -TargetProfile $Profile
    if (-not (Test-Path -LiteralPath $root -PathType Container)) { return @() }
    $now = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
    $cutoff = (Get-Date).AddHours(-$MaxAgeHours)
    $found = @()
    $seen = @{}
    # newest record first: of a chat kept under two account folders only the newest one counts
    foreach ($f in @(Get-ChildItem -LiteralPath $root -Recurse -File -Filter 'local_*.json' -ErrorAction SilentlyContinue | Where-Object { $_.LastWriteTime -gt $cutoff } | Sort-Object LastWriteTime -Descending)) {
        if ($seen.ContainsKey($f.BaseName)) { continue }
        $seen[$f.BaseName] = $true
        if ($ExcludeIds -contains $f.BaseName) { continue }
        $d = Read-ChatHead $f
        if (-not $d -or -not $d.PSObject.Properties['turnOpenAt'] -or $d.turnOpenAt -isnot [ValueType]) { continue }
        $edge = $(if ($d.PSObject.Properties['lastTurnEdgeAt'] -and $d.lastTurnEdgeAt -is [ValueType]) { [double]$d.lastTurnEdgeAt } else { 0 })
        if ([double]$d.turnOpenAt -le $edge -or ($now - [double]$d.turnOpenAt) -gt ($MaxAgeHours * 3600000)) { continue }
        $title = Get-FirstValue $d 'title', 'name', 'summary', 'customTitle', 'displayName'
        $found += [pscustomobject]@{ Id = $f.BaseName; Title = $(if ($title) { $title } else { $f.BaseName }); Cwd = (Get-FirstValue $d 'cwd', 'originCwd', 'workingDirectory'); CliSessionId = (Get-FirstValue $d 'cliSessionId') }
    }
    return @($found)
}

# ---- what was working when the profile restarted -----------------------------------------------------------------------------

function Get-InterruptedDir { return (Join-Path $script:SwitcherHome 'interrupted') }

function Get-InterruptedFile {
    param([Parameter(Mandatory)]$Profile)
    return (Join-Path (Get-InterruptedDir) (([string]$Profile.Id -replace '[^A-Za-z0-9._-]', '_') + '.json'))
}

# Written just before a restart the switcher does; nothing is written when no session was working.
function Save-InterruptedSessions {
    param([Parameter(Mandatory)]$Profile, [array]$Sessions)
    $file = Get-InterruptedFile -Profile $Profile
    if (-not @($Sessions).Count) { if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file -Force }; return }
    New-Item -ItemType Directory -Path (Get-InterruptedDir) -Force | Out-Null
    $doc = [ordered]@{ profileId = [string]$Profile.Id; profileName = [string]$Profile.Name; savedAt = (Get-Date -Format 's')
        sessions = @($Sessions | ForEach-Object { [ordered]@{ id = $_.Id; title = $_.Title; cwd = $_.Cwd; cliSessionId = $_.CliSessionId } }) }
    [IO.File]::WriteAllText($file, ($doc | ConvertTo-Json -Depth 5), (New-Object System.Text.UTF8Encoding($false)))
}

# The text of the notice: the sessions' titles, one line. -QuitMode is how the profile quit: after a forced kill Claude does
# not resume anything by itself.
function Get-InterruptedNoticeText {
    param([Parameter(Mandatory)][string]$ProfileName, [Parameter(Mandatory)][array]$Titles, [string]$QuitMode = 'graceful')
    $names = @($Titles) -join ', '
    if ($QuitMode -eq 'forced') { return ("These sessions were working when '{0}' had to be forced to quit: {1}. Claude cannot resume them by itself: click Try again in each.`n`nOpen '{0}' now?" -f $ProfileName, $names) }
    return ("These sessions were working when '{0}' restarted: {1}. Claude resumes them when it opens; one that was waiting for your approval shows Try again.`n`nOpen '{0}' now?" -f $ProfileName, $names)
}

# Shows the notice for one profile once and deletes its file. Yes opens the profile. -Profile is the live profile (to launch it).
function Show-InterruptedNotice {
    param([Parameter(Mandatory)]$Profile, [string]$QuitMode = 'graceful')
    $file = Get-InterruptedFile -Profile $Profile
    if (-not (Test-Path -LiteralPath $file)) { return }
    $doc = $null
    try { $doc = Get-Content -LiteralPath $file -Raw -Encoding UTF8 | ConvertFrom-Json } catch { }
    Remove-Item -LiteralPath $file -Force -ErrorAction SilentlyContinue
    $titles = @($doc.sessions | ForEach-Object { [string]$_.title } | Where-Object { $_ })
    if (-not $titles.Count) { return }
    $ask = Get-InterruptedNoticeText -ProfileName ([string]$Profile.Name) -Titles $titles -QuitMode $QuitMode
    if ((Show-Message $ask 'Sessions interrupted' 'YesNo' 'Information') -eq 'Yes') { Invoke-LaunchProfile -Target $Profile }
}

# At start-up: a restart whose notice was never shown (the switcher was closed meanwhile) is shown now.
function Show-PendingInterruptedNotices {
    $dir = Get-InterruptedDir
    if (-not (Test-Path -LiteralPath $dir -PathType Container)) { return }
    $profiles = @(Get-ProfileList)
    foreach ($f in @(Get-ChildItem -LiteralPath $dir -File -Filter '*.json' -ErrorAction SilentlyContinue)) {
        $p = $profiles | Where-Object { (Get-InterruptedFile -Profile $_) -eq $f.FullName } | Select-Object -First 1
        if ($p) { Show-InterruptedNotice -Profile $p } else { Remove-Item -LiteralPath $f.FullName -Force -ErrorAction SilentlyContinue }
    }
}

# ---- the warning before a restart --------------------------------------------------------------------------------------------

function Get-ChatRestartPrompt {
    param([Parameter(Mandatory)][string]$ProfileName, [int]$Count = 1, [string]$Verb = 'pulled', [array]$Working = @())
    $now = $(if (@($Working).Count) { 'these Code sessions that are working now: ' + (@($Working | ForEach-Object { [string]$_.Title }) -join ', ') } else { 'no Code session (none is working now)' })
    return ("'{0}' must restart to list {1} {2} chat(s). Restarting stops {3}. Save or finish what you need first.`n`nRestart now?" -f $ProfileName, $Count, $Verb, $now)
}

# Claude Desktop reads its chat list only at start-up, so a chat written into a running Claude profile shows after a restart.
# One dialog names what the restart stops; Later (No) changes nothing. Never restarts without it. The sessions that are working are
# saved first, so that the notice after the restart can name them. Pull, the Drive tab and Move all come here.
function Request-ChatPullRestart {
    param([Parameter(Mandatory)]$Profile, $Result, [string]$Verb = 'pulled', $Ctx, [string[]]$ExcludeIds = @())
    if (-not ($Result -and $Result.Restart) -or -not $Profile.Path) { return }
    $live = (Get-RunningProfileMap)[([string]$Profile.Path).TrimEnd('\')]
    if (-not $live) { return }
    $count = [Math]::Max(1, [int]$Result.RestartCount)
    $ask = Get-ChatRestartPrompt -ProfileName ([string]$Profile.Name) -Count $count -Verb $Verb -Working @(Get-ClaudeWorkingSessions -Profile $Profile -ExcludeIds $ExcludeIds)
    if ((Show-Message $ask 'Restart needed' 'YesNo' 'Warning') -ne 'Yes') {
        if ($Ctx -and $Ctx.Status) { $Ctx.Status.Text = ("{0} The {1} chat(s) appear in '{2}' after its next restart." -f $Result.Text, $count, $Profile.Name) }
        return
    }
    # The dialog stayed open for a while: what is working is read again now, and that is what the notice will name.
    Save-InterruptedSessions -Profile $Profile -Sessions @(Get-ClaudeWorkingSessions -Profile $Profile -ExcludeIds $ExcludeIds)
    if ((Restart-ClaudeProfile -Target $Profile -ProcessId $live) -eq $true) { Show-InterruptedNotice -Profile $Profile -QuitMode ([string]$script:LastClaudeQuitMode) }
    else { Save-InterruptedSessions -Profile $Profile -Sessions @() }   # it did not quit or did not start again: nothing was interrupted
}
