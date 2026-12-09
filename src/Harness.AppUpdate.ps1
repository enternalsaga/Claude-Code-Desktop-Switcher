# Harness.AppUpdate.ps1 - notices when Claude, Codex or Antigravity was updated between two switcher starts, and helps a
# profile that was left stuck by an update relaunch. No UI here: the UI reads $script:PendingAppUpdates and the helpers.
# Uses Get-Setting / Set-Setting (ClaudeSwitcher.ps1), Find-CodexInstall, Find-AntigravityInstall. ASCII only.

# One flat map out of a snapshot (a hashtable from Get-HarnessAppVersions or a PSCustomObject read back from settings.json):
# 'claude' -> version, 'codex' -> version, 'antigravity:<id>' -> version. $null for no snapshot.
function ConvertTo-AppVersionMap {
    param($Snapshot)
    if ($null -eq $Snapshot) { return $null }
    $get = { param($o, $n) if ($o -is [System.Collections.IDictionary]) { $o[$n] } elseif ($o) { $o.PSObject.Properties[$n].Value } }
    $map = @{}
    foreach ($app in 'claude', 'codex') {
        $entry = & $get $Snapshot $app
        $ver = $(if ($entry) { & $get $entry 'Version' })
        if ($ver) { $map[$app] = [string]$ver }
    }
    foreach ($a in @(& $get $Snapshot 'antigravity')) {
        if (-not $a) { continue }
        $ver = & $get $a 'Version'
        if ($ver) { $map["antigravity:$(& $get $a 'Id')"] = [string]$ver }
    }
    return $map
}

# @{ claude = @{ Kind; Version; Exe }; codex = @{ Version }; antigravity = @(@{ Id; Version }) }. A finder that fails or finds
# nothing gives a $null version. The parameters are replaced by tests; the defaults call the existing finders.
function Get-HarnessAppVersions {
    param($ClaudeInfo, $CodexInfo, $AgyInstalls)
    if (-not $PSBoundParameters.ContainsKey('ClaudeInfo')) { $ClaudeInfo = $script:ClaudeApp }
    if (-not $PSBoundParameters.ContainsKey('CodexInfo')) { $CodexInfo = $(try { Find-CodexInstall } catch { $null }) }
    if (-not $PSBoundParameters.ContainsKey('AgyInstalls')) { $AgyInstalls = $(try { @(Find-AntigravityInstall) } catch { @() }) }
    $agy = @(foreach ($i in @($AgyInstalls)) { if ($i) { @{ Id = [string]$i.Id; Version = $(if ($i.Version) { [string]$i.Version }) } } })
    return @{
        claude      = @{ Kind = $(if ($ClaudeInfo) { $ClaudeInfo.Kind }); Version = $(if ($ClaudeInfo -and $ClaudeInfo.Version) { [string]$ClaudeInfo.Version }); Exe = $(if ($ClaudeInfo) { $ClaudeInfo.Exe }) }
        codex       = @{ Version = $(if ($CodexInfo -and $CodexInfo.Version) { [string]$CodexInfo.Version }) }
        antigravity = $agy
    }
}

# @(@{ App = 'claude'|'codex'|'antigravity:<id>'; From; To }). No old snapshot (first start) gives an empty list. An app that
# is gone now has To = $null; one that is new has From = $null.
function Compare-HarnessAppVersions {
    param($Old, [Parameter(Mandatory)]$New)
    $o = ConvertTo-AppVersionMap $Old
    if ($null -eq $o) { return @() }
    $n = ConvertTo-AppVersionMap $New
    $changes = New-Object Collections.Generic.List[object]
    foreach ($app in (@($o.Keys) + @($n.Keys) | Sort-Object -Unique)) {
        $from = $o[$app]; $to = $n[$app]
        if ($from -ne $to) { $changes.Add(@{ App = $app; From = $from; To = $to }) }
    }
    return @($changes.ToArray())
}

# The one start-up call. Sets $script:PendingAppUpdates (an array, empty when nothing changed), logs one line per change, and
# saves the snapshot under the settings key AppVersions. Never throws.
function Update-AppVersionSnapshot {
    param($Versions, [scriptblock]$WriteLog)
    $script:PendingAppUpdates = @()
    try {
        if (-not $PSBoundParameters.ContainsKey('Versions')) { $Versions = Get-HarnessAppVersions }
        if (-not $WriteLog) { $WriteLog = { param($Line) Add-Content -LiteralPath $script:LogPath -Value ("[{0}] {1}" -f (Get-Date -Format 's'), $Line) } }
        $script:PendingAppUpdates = @(Compare-HarnessAppVersions -Old (Get-Setting 'AppVersions') -New $Versions)
        foreach ($c in $script:PendingAppUpdates) {
            try { & $WriteLog ("App updated since the last start: {0} {1} -> {2}" -f $c.App, $(if ($c.From) { $c.From } else { '(none)' }), $(if ($c.To) { $c.To } else { '(removed)' })) } catch { }
        }
        # Claude updated while some of the switcher's profiles ran: remember them, so they can be reopened (see below).
        $cl = @($script:PendingAppUpdates | Where-Object { $_.App -eq 'claude' -and $_.From })
        if ($cl.Count -and (Get-Command Save-RunningProfilesForUpdate -ErrorAction SilentlyContinue)) { try { Save-RunningProfilesForUpdate -ClaudeVersion ([string]$cl[0].From) } catch { } }
        try { Set-Setting 'AppVersions' $Versions } catch { }
    } catch { }
}

# ---- a profile left stuck by a failed start (an update relaunch can leave Claude processes with no window) -------------------

# True when any of these process ids owns a visible top-level window. The window calls are compiled on first use.
function Test-ProfileProcessWindow {
    param([int[]]$ProcessIds)
    if (-not ('HarnessWin.WindowOwners' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
namespace HarnessWin {
    public static class WindowOwners {
        delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc proc, IntPtr lParam);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hWnd);
        public static bool AnyVisible(int[] pids) {
            HashSet<uint> want = new HashSet<uint>();
            foreach (int p in pids) want.Add((uint)p);
            bool found = false;
            EnumWindows(delegate(IntPtr h, IntPtr l) {
                uint pid; GetWindowThreadProcessId(h, out pid);
                if (want.Contains(pid) && IsWindowVisible(h)) { found = true; return false; }
                return true;
            }, IntPtr.Zero);
            return found;
        }
    }
}
'@
    }
    return [HarnessWin.WindowOwners]::AnyVisible($ProcessIds)
}

# The root process objects of this profile's Claude (matched by --user-data-dir the way Get-RunningProfileMap does; the Default
# profile is the one without the flag), returned only when no process of the profile owns a visible window. A profile that sits
# in the tray also has no visible window, so this answers "stuck" only to a caller that has just tried to start it.
# -Processes (objects with ProcessId, ParentProcessId, CommandLine, ExecutablePath) and -HasWindow ({ param($ids) }) are replaced by
# tests. When the process list or the window check fails the answer is "nothing is stale": nothing gets stopped on a guess.
function Get-ProfileStaleProcesses {
    param([Parameter(Mandatory)]$Profile, $Processes, [scriptblock]$HasWindow = { param($ids) Test-ProfileProcessWindow -ProcessIds $ids })
    try {
        if (-not $PSBoundParameters.ContainsKey('Processes')) { $Processes = @(Get-CimInstance Win32_Process -Filter "Name='Claude.exe'" -ErrorAction Stop) }
        $pattern = $(if (Get-Command Get-DesktopExePattern -ErrorAction SilentlyContinue) { Get-DesktopExePattern })
        $want = ([string]$Profile.Path).TrimEnd('\')
        $mine = @(foreach ($p in @($Processes)) {
            if (-not $p.CommandLine -or -not $p.ExecutablePath) { continue }
            if ($pattern -and $p.ExecutablePath -notmatch $pattern) { continue }   # the Claude Code CLI is also called claude.exe
            $dir = $(if ($p.CommandLine -match '--user-data-dir=(?:"([^"]+)"|(\S+))') { $(if ($Matches[1]) { $Matches[1] } else { $Matches[2] }).TrimEnd('\') })
            if ($Profile.IsDefault) { if ($dir) { continue } } elseif ($dir -ne $want) { continue }
            $p
        })
        if (-not $mine.Count) { return @() }
        $ids = @($mine | ForEach-Object { [int]$_.ProcessId })
        if (& $HasWindow $ids) { return @() }
        return @($mine | Where-Object { $ids -notcontains [int]$_.ParentProcessId })
    } catch { return @() }
}

# Ends the stale processes of one profile (only the PIDs found for its --user-data-dir, never by name). Returns @(@{ Pid; Mode }).
function Stop-ProfileStaleProcesses {
    param([Parameter(Mandatory)]$Profile, $Processes, [scriptblock]$HasWindow, [scriptblock]$Stop = { param($ProcessId, $ExpectedName) Stop-ProcessGracefully -ProcessId $ProcessId -ExpectedName $ExpectedName })
    $find = @{ Profile = $Profile }
    if ($PSBoundParameters.ContainsKey('Processes')) { $find.Processes = $Processes }
    if ($HasWindow) { $find.HasWindow = $HasWindow }
    foreach ($p in @(Get-ProfileStaleProcesses @find)) {
        @{ Pid = [int]$p.ProcessId; Mode = [string](& $Stop ([int]$p.ProcessId) 'claude') }
    }
}

# True when the profile has Claude processes but none shows a window for the whole wait (one check a second): a start that did not
# come up. False as soon as a window shows, or when there are no processes at all. -Sleep ({ param($ms) }) is replaced by tests.
function Test-ProfileLaunchStuck {
    param([Parameter(Mandatory)]$Profile, [int]$WaitSec = 10, $Processes, [scriptblock]$HasWindow, [scriptblock]$Sleep = { param($ms) Start-Sleep -Milliseconds $ms })
    $find = @{ Profile = $Profile }
    if ($PSBoundParameters.ContainsKey('Processes')) { $find.Processes = $Processes }
    if ($HasWindow) { $find.HasWindow = $HasWindow }
    for ($i = 0; $i -lt $WaitSec; $i++) {
        if (-not @(Get-ProfileStaleProcesses @find).Count) { return $false }
        & $Sleep 1000
    }
    return $true
}

# ---- reopen the switcher's Claude profiles after Claude updates itself --------------------------------------------------------
# Claude's own update relaunch is a Windows scheduled task that starts Claude with no --user-data-dir, so only the Default
# profile comes back (spike U1, plan 2). Just before it quits for an update, Claude writes updaterReopenTask { name, from } into
# the profile's config.json, and removes it when that profile is launched again. A profile that holds the key is therefore one to
# reopen, running or not, and 'from' is the version it was running. update-reopen.json keeps { savedAt; claudeVersion; profiles;
# reopened } : the profiles to start once Claude's version differs (within 30 minutes), and the (profile|version) pairs already
# reopened, so a marker that survives a failed start does not trigger another reopen. A pair is forgotten when its marker is gone.

function Get-UpdateReopenPath { return (Join-Path $script:SwitcherHome 'update-reopen.json') }

function ConvertTo-UtcEpoch { param([datetime]$When) return [long][Math]::Floor(($When.ToUniversalTime() - [datetime]::new(1970, 1, 1, 0, 0, 0, [DateTimeKind]::Utc)).TotalSeconds) }

# $null when the profile's config.json has no updaterReopenTask key, else @{ From = <version Claude was running, or $null> }.
# Read-only; only the key and its 'from' value are looked at. This is file reading only: no process query.
function Get-UpdaterReopenMarker {
    param([Parameter(Mandatory)][string]$ProfilePath)
    try {
        $cfg = Join-Path $ProfilePath 'config.json'
        if (-not (Test-Path -LiteralPath $cfg -PathType Leaf)) { return $null }
        $raw = [IO.File]::ReadAllText($cfg)
        if ($raw.IndexOf('"updaterReopenTask"', [StringComparison]::Ordinal) -lt 0) { return $null }
        $from = $null
        try { $f = ($raw | ConvertFrom-Json).updaterReopenTask.from; if ($f) { $from = [string]$f } } catch { }
        return @{ From = $from }
    } catch { return $null }
}

function Test-UpdaterReopenMarker {
    param([Parameter(Mandatory)][string]$ProfilePath)
    return ($null -ne (Get-UpdaterReopenMarker -ProfilePath $ProfilePath))
}

function Read-UpdateReopenFile {
    param([string]$Path)
    $r = @{ SavedAt = 0L; Version = ''; Profiles = @(); Reopened = @() }
    try {
        if (Test-Path -LiteralPath $Path -PathType Leaf) {
            $doc = [IO.File]::ReadAllText($Path) | ConvertFrom-Json
            $r.SavedAt = [long]$doc.savedAt; $r.Version = [string]$doc.claudeVersion
            $r.Profiles = @(@($doc.profiles) | Where-Object { $_ } | ForEach-Object { [string]$_ })
            $r.Reopened = @(@($doc.reopened) | Where-Object { $_ } | ForEach-Object { [string]$_ })
        }
    } catch { }
    return $r
}

# Writes the file, or deletes it when it holds nothing.
function Write-UpdateReopenFile {
    param([string]$Path, [long]$SavedAt, [string]$Version, [string[]]$Profiles, [string[]]$Reopened)
    $Profiles = @($Profiles | Where-Object { $_ }); $Reopened = @($Reopened | Where-Object { $_ })
    if (-not $Profiles.Count -and -not $Reopened.Count) { Remove-Item -LiteralPath $Path -Force -ErrorAction SilentlyContinue; return }
    $dir = Split-Path -Parent $Path
    if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
    $json = [pscustomobject]@{ savedAt = $SavedAt; claudeVersion = $Version; profiles = $Profiles; reopened = $Reopened } | ConvertTo-Json -Depth 4
    $tmp = "$Path.tmp"
    [IO.File]::WriteAllText($tmp, $json, (New-Object Text.UTF8Encoding($false)))
    Move-Item -LiteralPath $tmp -Destination $Path -Force
}

# Adds profiles to update-reopen.json: -ProfilePaths when given (the marked ones), else the profiles running now (-RunningMap, or
# a process query). The Default profile is left out: Windows reopens it. A second save for the same version only adds, so the
# moment the apps quit does not empty the list; another version starts a new list. A profile already reopened for this version is
# not added again. savedAt is UTC seconds since 1970. Never throws.
function Save-RunningProfilesForUpdate {
    param($RunningMap, [string[]]$ProfilePaths, [string]$ClaudeVersion, [string]$Path = (Get-UpdateReopenPath), [datetime]$Now = (Get-Date))
    try {
        if ($PSBoundParameters.ContainsKey('ProfilePaths')) { $candidates = @($ProfilePaths) }
        else { if ($null -eq $RunningMap) { $RunningMap = Get-RunningProfileMap }; $candidates = @($RunningMap.Keys) }
        if (-not $PSBoundParameters.ContainsKey('ClaudeVersion')) { $ClaudeVersion = [string]$script:ClaudeApp.Version }
        $default = $(if ($script:DefaultProfilePath) { ([string]$script:DefaultProfilePath).TrimEnd('\') })
        $cur = Read-UpdateReopenFile -Path $Path
        $list = New-Object Collections.Generic.List[string]
        if ($cur.Version -eq $ClaudeVersion) { foreach ($p in $cur.Profiles) { $list.Add($p) } }
        foreach ($c in $candidates) {
            $key = ([string]$c).TrimEnd('\')
            if (-not $key -or $key -eq $default -or ($list -contains $key) -or ($cur.Reopened -contains "$key|$ClaudeVersion")) { continue }
            $list.Add($key)
        }
        if (-not $list.Count -and -not $cur.Reopened.Count) { return }
        Write-UpdateReopenFile -Path $Path -SavedAt (ConvertTo-UtcEpoch $Now) -Version $ClaudeVersion -Profiles $list.ToArray() -Reopened $cur.Reopened
    } catch { }
}

# The saved profile paths when Claude's version now differs from the saved one and the file is under 30 minutes old. When it is
# older its profiles are dropped (the file stays only for its reopened pairs). Anything else gives @().
function Get-ProfilesToReopenAfterUpdate {
    param([datetime]$Now = (Get-Date), [string]$CurrentVersion, [string]$Path = (Get-UpdateReopenPath))
    try {
        $cur = Read-UpdateReopenFile -Path $Path
        if (-not $cur.Profiles.Count) { return @() }
        $age = (ConvertTo-UtcEpoch $Now) - $cur.SavedAt
        if ($age -lt 0 -or $age -ge 1800) { Write-UpdateReopenFile -Path $Path -SavedAt $cur.SavedAt -Version $cur.Version -Profiles @() -Reopened $cur.Reopened; return @() }
        if (-not $CurrentVersion -or $cur.Version -eq $CurrentVersion) { return @() }
        return @($cur.Profiles | Where-Object { $cur.Reopened -notcontains "$_|$($cur.Version)" })
    } catch { return @() }
}

# Starts each saved profile once through -Launch ({ param($ProfilePath) }; the default finds the profile and calls
# Invoke-LaunchProfile), skipping those running now, and records each as reopened. The running profiles come from -RunningMap or
# -GetRunningMap, which is only called when there is something to reopen. Returns the paths it started.
function Invoke-ReopenProfilesAfterUpdate {
    param([datetime]$Now = (Get-Date), [string]$CurrentVersion, [string]$Path = (Get-UpdateReopenPath), $RunningMap,
          [scriptblock]$GetRunningMap = { Get-RunningProfileMap }, [scriptblock]$Launch)
    $todo = @(Get-ProfilesToReopenAfterUpdate -Now $Now -CurrentVersion $CurrentVersion -Path $Path)
    if (-not $todo.Count) { return @() }
    if (-not $Launch) {
        $Launch = { param($ProfilePath)
            $t = Get-ProfileList -SkipStatus | Where-Object { $_.Path.TrimEnd('\') -eq $ProfilePath.TrimEnd('\') } | Select-Object -First 1
            if ($t) { [void](Invoke-LaunchProfile -Target $t) }
        }
    }
    if ($null -eq $RunningMap) { try { $RunningMap = & $GetRunningMap } catch { $RunningMap = @{} } }
    $cur = Read-UpdateReopenFile -Path $Path
    # Recorded before the launches: whatever happens below, the same profile and version is not tried again.
    Write-UpdateReopenFile -Path $Path -SavedAt $cur.SavedAt -Version $cur.Version -Profiles @() -Reopened (@($cur.Reopened) + @($todo | ForEach-Object { "$_|$($cur.Version)" } | Select-Object -Unique))
    $started = @()
    foreach ($p in $todo) {
        if ($RunningMap.ContainsKey($p.TrimEnd('\'))) { continue }
        try { & $Launch $p; $started += $p } catch { }
    }
    return $started
}

# One step for the switcher's timer (the always-running signalTimer calls it). An idle tick reads files only, at most one pass every
# 30 seconds, and never asks Windows for the process list: that query (about a second) runs only when a profile is actually to be
# reopened. Never throws. -ProfilePaths replaces the switcher's profile folders (tests); the Default profile is not looked at.
function Invoke-UpdateReopenTick {
    param([datetime]$Now = (Get-Date), [string]$Path = (Get-UpdateReopenPath), [string]$CurrentVersion, [string[]]$ProfilePaths,
          [scriptblock]$GetRunningMap = { Get-RunningProfileMap }, [scriptblock]$Launch, [switch]$NoThrottle)
    try {
        if (-not $NoThrottle -and $script:UpdateReopenLastTick -and ($Now - $script:UpdateReopenLastTick).TotalSeconds -lt 30) { return }
        $script:UpdateReopenLastTick = $Now
        if (-not $PSBoundParameters.ContainsKey('ProfilePaths')) {
            $ProfilePaths = @(Get-ProfileList -SkipStatus | Where-Object { -not $_.IsDefault } | ForEach-Object { $_.Path })
        }
        $marked = @{}
        foreach ($pp in $ProfilePaths) { $m = Get-UpdaterReopenMarker -ProfilePath $pp; if ($m) { $marked[([string]$pp).TrimEnd('\')] = $m.From } }
        $have = Test-Path -LiteralPath $Path -PathType Leaf
        if (-not $marked.Count -and -not $have) { return }
        if (-not $PSBoundParameters.ContainsKey('CurrentVersion')) {
            if (-not (Test-Path -LiteralPath $script:ClaudeExe)) { Update-ClaudeInstall }   # the versioned folder is gone after an update
            $CurrentVersion = [string]$script:ClaudeApp.Version
        }
        # A pair whose marker is gone was launched fine: forget it.
        $cur = Read-UpdateReopenFile -Path $Path
        $keep = @($cur.Reopened | Where-Object { $parts = $_.Split('|'); $marked.ContainsKey($parts[0]) })
        if ($keep.Count -ne $cur.Reopened.Count) { Write-UpdateReopenFile -Path $Path -SavedAt $cur.SavedAt -Version $cur.Version -Profiles $cur.Profiles -Reopened $keep }
        foreach ($k in @($marked.Keys)) {
            $from = $(if ($marked[$k]) { $marked[$k] } else { $CurrentVersion })
            Save-RunningProfilesForUpdate -ProfilePaths @($k) -ClaudeVersion $from -Path $Path -Now $Now
        }
        $args2 = @{ Now = $Now; CurrentVersion = $CurrentVersion; Path = $Path; GetRunningMap = $GetRunningMap }
        if ($Launch) { $args2.Launch = $Launch }
        [void](Invoke-ReopenProfilesAfterUpdate @args2)
    } catch { }
}
