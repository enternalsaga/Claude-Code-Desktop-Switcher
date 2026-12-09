$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '_TestHelper.ps1')
$root = Split-Path $PSScriptRoot -Parent
. (Import-TestFunctions -Files @((Join-Path $root 'src\Harness.AppUpdate.ps1')) -Names @(
    'ConvertTo-AppVersionMap', 'Get-HarnessAppVersions', 'Compare-HarnessAppVersions', 'Update-AppVersionSnapshot',
    'Test-ProfileProcessWindow', 'Get-ProfileStaleProcesses', 'Stop-ProfileStaleProcesses', 'Test-ProfileLaunchStuck',
    'Get-UpdateReopenPath', 'ConvertTo-UtcEpoch', 'Test-UpdaterReopenMarker', 'Save-RunningProfilesForUpdate', 'Get-ProfilesToReopenAfterUpdate',
    'Invoke-ReopenProfilesAfterUpdate', 'Invoke-UpdateReopenTick', 'Get-UpdaterReopenMarker', 'Read-UpdateReopenFile', 'Write-UpdateReopenFile'))

# ---- Task 1: version snapshot (injected data only; no real app is looked at) ----
$claude1 = [pscustomobject]@{ Kind = 'Msix'; Version = '1.0.0'; Exe = 'C:\c\Claude.exe' }
$codex1 = [pscustomobject]@{ Installed = $true; Version = '2.0.0' }
$agy1 = @([pscustomobject]@{ Id = 'app'; Version = '3.0.0' }, [pscustomobject]@{ Id = 'ide'; Version = '4.0.0' })

$v1 = Get-HarnessAppVersions -ClaudeInfo $claude1 -CodexInfo $codex1 -AgyInstalls $agy1
Assert ($v1.claude.Version -eq '1.0.0' -and $v1.claude.Kind -eq 'Msix' -and $v1.codex.Version -eq '2.0.0') 'versions are read from the injected data'
Assert (@($v1.antigravity).Count -eq 2 -and $v1.antigravity[1].Id -eq 'ide' -and $v1.antigravity[1].Version -eq '4.0.0') 'antigravity two apps are listed'
$none = Get-HarnessAppVersions -ClaudeInfo $null -CodexInfo ([pscustomobject]@{ Installed = $false; Version = $null }) -AgyInstalls @()
Assert ($null -eq $none.claude.Version -and $null -eq $none.codex.Version -and @($none.antigravity).Count -eq 0) 'apps that are not installed have no version'

# first start
$d = @(Compare-HarnessAppVersions -Old $null -New $v1)
Assert ($d.Count -eq 0) 'first start: no change is reported'
# same
Assert (@(Compare-HarnessAppVersions -Old $v1 -New $v1).Count -eq 0) 'nothing changed: empty'
# claude updated (the old snapshot comes back from JSON as a PSCustomObject)
$old = ($v1 | ConvertTo-Json -Depth 6 | ConvertFrom-Json)
$v2 = Get-HarnessAppVersions -ClaudeInfo ([pscustomobject]@{ Kind = 'Msix'; Version = '1.1.0'; Exe = 'C:\c\Claude.exe' }) -CodexInfo $codex1 -AgyInstalls $agy1
$d = @(Compare-HarnessAppVersions -Old $old -New $v2)
Assert ($d.Count -eq 1 -and $d[0].App -eq 'claude' -and $d[0].From -eq '1.0.0' -and $d[0].To -eq '1.1.0') 'claude updated: one change from 1.0.0 to 1.1.0'
# removed app
$v3 = Get-HarnessAppVersions -ClaudeInfo $claude1 -CodexInfo ([pscustomobject]@{ Installed = $false; Version = $null }) -AgyInstalls $agy1
$d = @(Compare-HarnessAppVersions -Old $old -New $v3)
Assert ($d.Count -eq 1 -and $d[0].App -eq 'codex' -and $d[0].From -eq '2.0.0' -and $null -eq $d[0].To) 'removed app: To is null, no exception'
# antigravity: one of the two apps updated, the other removed
$v4 = Get-HarnessAppVersions -ClaudeInfo $claude1 -CodexInfo $codex1 -AgyInstalls @([pscustomobject]@{ Id = 'app'; Version = '3.1.0' })
$d = @(Compare-HarnessAppVersions -Old $old -New $v4 | Sort-Object { $_.App })
Assert ($d.Count -eq 2 -and $d[0].App -eq 'antigravity:app' -and $d[0].To -eq '3.1.0' -and $d[1].App -eq 'antigravity:ide' -and $null -eq $d[1].To) 'antigravity two apps: each is compared by its own id'

# Update-AppVersionSnapshot: saves, sets the pending list, logs one line per change, never throws
$script:Store = @{}; $script:Log = @()
function Get-Setting { param([string]$Name) return $script:Store[$Name] }
function Set-Setting { param([string]$Name, $Value) $script:Store[$Name] = ($Value | ConvertTo-Json -Depth 6 | ConvertFrom-Json) }
$write = { param($Line) $script:Log += $Line }
Update-AppVersionSnapshot -Versions $v1 -WriteLog $write
Assert (@($script:PendingAppUpdates).Count -eq 0 -and $script:Store['AppVersions'].claude.Version -eq '1.0.0' -and $script:Log.Count -eq 0) 'first start: snapshot saved, nothing pending, nothing logged'
Update-AppVersionSnapshot -Versions $v2 -WriteLog $write
Assert (@($script:PendingAppUpdates).Count -eq 1 -and $script:PendingAppUpdates[0].App -eq 'claude' -and $script:Log.Count -eq 1 -and $script:Store['AppVersions'].claude.Version -eq '1.1.0') 'update: one pending entry, one log line, snapshot moved on'
Update-AppVersionSnapshot -Versions $v2 -WriteLog $write
Assert (@($script:PendingAppUpdates).Count -eq 0) 'the next start sees no change'
function Set-Setting { param([string]$Name, $Value) throw 'disk full' }
Update-AppVersionSnapshot -Versions $v1 -WriteLog $write
Assert (@($script:PendingAppUpdates).Count -eq 1) 'a failing save does not throw, and the change is still reported'

# ---- Task 3: stale processes after a failed start (injected process lists; nothing real is stopped) ----
function Get-DesktopExePattern { return '^C:\\app\\' }
$exe = 'C:\app\Claude.exe'
$profA = [pscustomobject]@{ Id = 'A'; Name = 'A'; Path = 'D:\p\ClaudeProfile-A'; IsDefault = $false }
$profDef = [pscustomobject]@{ Id = 'Default'; Name = 'Default'; Path = 'D:\def'; IsDefault = $true }
function New-Proc($id, $parent, $cmd, $path = $exe) { [pscustomobject]@{ ProcessId = $id; ParentProcessId = $parent; CommandLine = $cmd; ExecutablePath = $path } }
$procs = @(
    (New-Proc 100 1 "`"$exe`" --user-data-dir=`"D:\p\ClaudeProfile-A`""),
    (New-Proc 101 100 "`"$exe`" --type=gpu-process --user-data-dir=`"D:\p\ClaudeProfile-A`""),
    (New-Proc 102 100 "`"$exe`" --type=renderer --user-data-dir=`"D:\p\ClaudeProfile-A`""),
    (New-Proc 200 1 "`"$exe`" --user-data-dir=`"D:\p\ClaudeProfile-B`""),
    (New-Proc 300 1 "`"$exe`""),
    (New-Proc 400 1 'claude.exe code --user-data-dir="D:\p\ClaudeProfile-A"' 'C:\Users\x\.local\bin\claude.exe'))

$s = @(Get-ProfileStaleProcesses -Profile $profA -Processes $procs -HasWindow { $true })
Assert ($s.Count -eq 0) 'window present: not stale, nothing returned'
$s = @(Get-ProfileStaleProcesses -Profile $profA -Processes $procs -HasWindow { $false })
Assert ($s.Count -eq 1 -and $s[0].ProcessId -eq 100) "stale found: only the root of this profile, not its children, another profile or the CLI ($($s.ProcessId -join ','))"
$s = @(Get-ProfileStaleProcesses -Profile $profDef -Processes $procs -HasWindow { $false })
Assert ($s.Count -eq 1 -and $s[0].ProcessId -eq 300) 'the Default profile is the one without --user-data-dir'
$seen = $null
$null = Get-ProfileStaleProcesses -Profile $profA -Processes $procs -HasWindow { param($ids) $script:seen = @($ids) | Sort-Object; $false }
Assert (($script:seen -join ',') -eq '100,101,102') 'the window check sees every process of the profile, and only those'
Assert (@(Get-ProfileStaleProcesses -Profile $profA -Processes @() -HasWindow { $false }).Count -eq 0) 'no processes: nothing stale'
Assert (@(Get-ProfileStaleProcesses -Profile $profA -Processes $procs -HasWindow { throw 'EnumWindows failed' }).Count -eq 0) 'when the window check fails nothing is called stale'

$script:Stopped = @()
$stop = { param($ProcessId, $ExpectedName) $script:Stopped += "$ProcessId/$ExpectedName"; 'forced' }
$r = @(Stop-ProfileStaleProcesses -Profile $profA -Processes $procs -HasWindow { $false } -Stop $stop)
Assert ($r.Count -eq 1 -and $r[0].Pid -eq 100 -and $r[0].Mode -eq 'forced' -and ($script:Stopped -join ',') -eq '100/claude') 'only the root is stopped, with the expected name claude'
$script:Stopped = @()
$r = @(Stop-ProfileStaleProcesses -Profile $profA -Processes $procs -HasWindow { $true } -Stop $stop)
Assert ($r.Count -eq 0 -and $script:Stopped.Count -eq 0) 'a profile with a window is never stopped'

$script:Slept = 0; $sleep = { param($ms) $script:Slept += $ms }
Assert ((Test-ProfileLaunchStuck -Profile $profA -WaitSec 10 -Processes $procs -HasWindow { $false } -Sleep $sleep) -eq $true -and $script:Slept -ge 9000) 'launch stuck: processes and no window for the whole wait'
$script:Slept = 0
Assert ((Test-ProfileLaunchStuck -Profile $profA -WaitSec 10 -Processes $procs -HasWindow { $true } -Sleep $sleep) -eq $false -and $script:Slept -eq 0) 'a window at once: not stuck, no waiting'
$n = 0
Assert ((Test-ProfileLaunchStuck -Profile $profA -WaitSec 10 -Processes $procs -HasWindow { $script:n++; $script:n -gt 3 } -Sleep $sleep) -eq $false) 'a window that appears after a few seconds: not stuck'
Assert ((Test-ProfileLaunchStuck -Profile $profA -WaitSec 3 -Processes @() -Sleep $sleep) -eq $false) 'no processes at all: not stuck'

# ---- Task 4: reopen the switcher's profiles after Claude updates itself (temp files and fake clocks only) ----
$tmp4 = New-TestTempDir
try {
    $script:SwitcherHome = $tmp4
    $script:DefaultProfilePath = 'D:\roam\Claude'
    $file = Join-Path $tmp4 'update-reopen.json'
    $t0 = [datetime]::new(2026, 12, 10, 12, 0, 0, [DateTimeKind]::Utc)
    $map = @{ 'D:\p\ClaudeProfile-A' = 11; 'D:\p\ClaudeProfile-B\' = 12; 'D:\roam\Claude' = 13 }

    Save-RunningProfilesForUpdate -RunningMap $map -ClaudeVersion '1.0' -Path $file -Now $t0
    Assert (Test-Path -LiteralPath $file) 'the running profiles are saved'
    $raw = [IO.File]::ReadAllText($file)
    Assert ($raw -notmatch 'roam') 'the Default profile is not saved (Windows reopens it itself)'
    $got = @(Get-ProfilesToReopenAfterUpdate -Now $t0.AddMinutes(10) -CurrentVersion '1.1' -Path $file)
    Assert ($got.Count -eq 2 -and ($got -contains 'D:\p\ClaudeProfile-A') -and ($got -contains 'D:\p\ClaudeProfile-B')) 'saved then reopened: both profiles come back after the version changed'
    Assert (@(Get-ProfilesToReopenAfterUpdate -Now $t0.AddMinutes(10) -CurrentVersion '1.0' -Path $file).Count -eq 0 -and (Test-Path -LiteralPath $file)) 'same version: nothing, and the file waits'
    Assert (@(Get-ProfilesToReopenAfterUpdate -Now $t0.AddMinutes(31) -CurrentVersion '1.1' -Path $file).Count -eq 0 -and -not (Test-Path -LiteralPath $file)) 'stale file: nothing, and the file is removed'

    # the moment the apps quit does not empty the list; a different version starts a new list
    Save-RunningProfilesForUpdate -RunningMap $map -ClaudeVersion '1.0' -Path $file -Now $t0
    Save-RunningProfilesForUpdate -RunningMap @{} -ClaudeVersion '1.0' -Path $file -Now $t0.AddSeconds(5)
    Save-RunningProfilesForUpdate -RunningMap @{ 'D:\p\ClaudeProfile-C' = 14 } -ClaudeVersion '1.0' -Path $file -Now $t0.AddSeconds(6)
    Assert (@(Get-ProfilesToReopenAfterUpdate -Now $t0.AddMinutes(1) -CurrentVersion '1.1' -Path $file).Count -eq 3) 'a later save only adds profiles'
    Save-RunningProfilesForUpdate -RunningMap @{ 'D:\p\ClaudeProfile-C' = 14 } -ClaudeVersion '2.0' -Path $file -Now $t0.AddSeconds(7)
    Assert (@(Get-ProfilesToReopenAfterUpdate -Now $t0.AddMinutes(1) -CurrentVersion '3.0' -Path $file).Count -eq 1) 'a save for another version starts a new list'
    Remove-Item -LiteralPath $file -Force

    # running skipped, launched once, file gone, user closing a profile afterwards is not undone
    Save-RunningProfilesForUpdate -RunningMap $map -ClaudeVersion '1.0' -Path $file -Now $t0
    $script:Launched = @()
    $launch = { param($p) $script:Launched += $p }
    $r = @(Invoke-ReopenProfilesAfterUpdate -Now $t0.AddMinutes(2) -CurrentVersion '1.1' -Path $file -RunningMap @{ 'D:\p\ClaudeProfile-A' = 99 } -Launch $launch)
    Assert ($script:Launched.Count -eq 1 -and $script:Launched[0] -eq 'D:\p\ClaudeProfile-B' -and $r.Count -eq 1) 'running skipped: only the profile that is not running is started'
    Assert (@(Get-ProfilesToReopenAfterUpdate -Now $t0.AddMinutes(2) -CurrentVersion '1.1' -Path $file).Count -eq 0) 'after one reopen nothing is left to reopen'
    $script:Launched = @()
    $null = Invoke-ReopenProfilesAfterUpdate -Now $t0.AddMinutes(3) -CurrentVersion '1.1' -Path $file -RunningMap @{} -Launch $launch
    Assert ($script:Launched.Count -eq 0) 'once: a profile the user closed afterwards is not reopened'
    $script:Launched = @()
    $null = Invoke-ReopenProfilesAfterUpdate -Now $t0 -CurrentVersion '1.1' -Path (Join-Path $tmp4 'none.json') -RunningMap @{} -Launch $launch
    Assert ($script:Launched.Count -eq 0) 'no file: nothing'
    Save-RunningProfilesForUpdate -RunningMap $map -ClaudeVersion '1.0' -Path $file -Now $t0
    $null = Invoke-ReopenProfilesAfterUpdate -Now $t0.AddMinutes(2) -CurrentVersion '1.1' -Path $file -RunningMap @{} -Launch { param($p) throw 'start failed' }
    Assert (@(Get-ProfilesToReopenAfterUpdate -Now $t0.AddMinutes(2) -CurrentVersion '1.1' -Path $file).Count -eq 0) 'a failing launch does not throw, and is not tried again'

    # the marker: key name only
    $pa = Join-Path $tmp4 'pa'; New-Item -ItemType Directory -Path $pa | Out-Null
    Assert (-not (Test-UpdaterReopenMarker -ProfilePath $pa)) 'no config.json: no marker'
    [IO.File]::WriteAllText((Join-Path $pa 'config.json'), '{"locale":"en"}')
    Assert (-not (Test-UpdaterReopenMarker -ProfilePath $pa)) 'config.json without the key: no marker'
    [IO.File]::WriteAllText((Join-Path $pa 'config.json'), '{"locale":"en","updaterReopenTask":{"name":"x","from":"1.0"}}')
    Assert (Test-UpdaterReopenMarker -ProfilePath $pa) 'config.json with updaterReopenTask: marker'

    # the marker value: 'from' is read, the rest is not looked at
    Assert ((Get-UpdaterReopenMarker -ProfilePath $pa).From -eq '1.0') 'the marker gives the version Claude was running (updaterReopenTask.from)'
    [IO.File]::WriteAllText((Join-Path $pa 'config.json'), '{"updaterReopenTask":{"name":"x"}}')
    $mk = Get-UpdaterReopenMarker -ProfilePath $pa
    Assert ($null -ne $mk -and $null -eq $mk.From) 'a marker without from: found, From is null'

    # the timer step. Each case gets its own folder and file.
    $script:Calls = 0; $script:Launched = @()
    $getMap = { $script:Calls++; @{} }
    $file2 = Join-Path $tmp4 'tick.json'
    $pClean = Join-Path $tmp4 'clean'; New-Item -ItemType Directory -Path $pClean | Out-Null
    [IO.File]::WriteAllText((Join-Path $pClean 'config.json'), '{"locale":"en"}')
    for ($i = 0; $i -lt 5; $i++) { Invoke-UpdateReopenTick -Now $t0.AddMinutes($i) -Path $file2 -CurrentVersion '1.0' -ProfilePaths @($pClean) -GetRunningMap $getMap -Launch $launch -NoThrottle }
    Assert ($script:Calls -eq 0 -and $script:Launched.Count -eq 0 -and -not (Test-Path -LiteralPath $file2)) 'idle tick does no process query'

    # marked but already quit: the profile is not running, 'from' is the old version, the current version is the new one
    $pb = Join-Path $tmp4 'pb'; New-Item -ItemType Directory -Path $pb | Out-Null
    [IO.File]::WriteAllText((Join-Path $pb 'config.json'), '{"updaterReopenTask":{"name":"x","from":"1.0"}}')
    Invoke-UpdateReopenTick -Now $t0 -Path $file2 -CurrentVersion '1.1' -ProfilePaths @($pClean, $pb) -GetRunningMap $getMap -Launch $launch -NoThrottle
    Assert ($script:Launched.Count -eq 1 -and $script:Launched[0] -eq $pb) 'marked but already quit: the profile is reopened once'
    Assert ($script:Calls -eq 1) 'the process query ran once, because there was something to reopen'
    # the marker survives a failed start: no reopen loop
    for ($i = 1; $i -le 3; $i++) { Invoke-UpdateReopenTick -Now $t0.AddSeconds(40 * $i) -Path $file2 -CurrentVersion '1.1' -ProfilePaths @($pClean, $pb) -GetRunningMap $getMap -Launch $launch -NoThrottle }
    Assert ($script:Launched.Count -eq 1 -and $script:Calls -eq 1) 'no reopen loop: the same marker on the next ticks launches nothing and asks for no process list'
    # the marker goes away (the profile started): the pair is forgotten and the file disappears
    [IO.File]::WriteAllText((Join-Path $pb 'config.json'), '{"locale":"en"}')
    Invoke-UpdateReopenTick -Now $t0.AddMinutes(5) -Path $file2 -CurrentVersion '1.1' -ProfilePaths @($pClean, $pb) -GetRunningMap $getMap -Launch $launch -NoThrottle
    Assert (-not (Test-Path -LiteralPath $file2)) 'the reopened pair is forgotten once its marker is gone'
    # a later update of the same profile reopens again
    [IO.File]::WriteAllText((Join-Path $pb 'config.json'), '{"updaterReopenTask":{"name":"y","from":"1.1"}}')
    Invoke-UpdateReopenTick -Now $t0.AddMinutes(6) -Path $file2 -CurrentVersion '1.2' -ProfilePaths @($pb) -GetRunningMap $getMap -Launch $launch -NoThrottle
    Assert ($script:Launched.Count -eq 2) 'a new update (new from) reopens it again'
    # before the update is installed (current = from): saved, not reopened yet
    $script:Launched = @()
    $file3 = Join-Path $tmp4 'tick3.json'
    [IO.File]::WriteAllText((Join-Path $pb 'config.json'), '{"updaterReopenTask":{"name":"z","from":"2.0"}}')
    Invoke-UpdateReopenTick -Now $t0 -Path $file3 -CurrentVersion '2.0' -ProfilePaths @($pb) -GetRunningMap $getMap -Launch $launch -NoThrottle
    Assert ((Test-Path -LiteralPath $file3) -and $script:Launched.Count -eq 0) 'before the update: the marked profile is saved, nothing is reopened'
    Invoke-UpdateReopenTick -Now $t0.AddMinutes(1) -Path $file3 -CurrentVersion '2.1' -ProfilePaths @($pb) -GetRunningMap $getMap -Launch $launch -NoThrottle
    Assert ($script:Launched.Count -eq 1) 'after the update: reopened'
    # throttle
    $script:Launched = @(); $script:UpdateReopenLastTick = $t0
    Remove-Item -LiteralPath $file3 -Force -ErrorAction SilentlyContinue
    Invoke-UpdateReopenTick -Now $t0.AddSeconds(5) -Path $file3 -CurrentVersion '9.0' -ProfilePaths @($pb) -GetRunningMap $getMap -Launch $launch
    Assert (-not (Test-Path -LiteralPath $file3)) 'tick: within 30 seconds of the last one it does nothing'

    # start-up: a Claude update seen while profiles are running saves them, with the old version
    $script:Store = @{}; $script:Log = @(); $script:PendingAppUpdates = @()
    function Get-Setting { param([string]$Name) return $script:Store[$Name] }
    function Set-Setting { param([string]$Name, $Value) $script:Store[$Name] = ($Value | ConvertTo-Json -Depth 6 | ConvertFrom-Json) }
    $script:SavedFor = $null
    function Save-RunningProfilesForUpdate { param($RunningMap, [string]$ClaudeVersion) $script:SavedFor = $ClaudeVersion }
    Update-AppVersionSnapshot -Versions $v1 -WriteLog { param($l) }
    Update-AppVersionSnapshot -Versions $v2 -WriteLog { param($l) }
    Assert ($script:SavedFor -eq '1.0.0') 'start-up: a Claude change saves the running profiles under the old version'
} finally { Remove-Item -LiteralPath $tmp4 -Recurse -Force -ErrorAction SilentlyContinue }

Write-Output 'PASS: AppUpdate - version snapshot, stale processes, reopen after an update.'
