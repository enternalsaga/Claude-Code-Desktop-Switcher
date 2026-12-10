# App update: version changes, the stale processes of a stuck start and the update-reopen file, as the PowerShell app answers
# them. Injected data and temp folders only; no process is queried, stopped or started. ASCII only.
. (Join-Path $RepoRoot 'tests\_TestHelper.ps1')
. (Import-TestFunctions -Files @((Join-Path $RepoRoot 'src\Harness.AppUpdate.ps1')) -Names @(
    'ConvertTo-AppVersionMap', 'Get-HarnessAppVersions', 'Compare-HarnessAppVersions', 'Get-ProfileStaleProcesses', 'ConvertTo-UtcEpoch',
    'Get-UpdaterReopenMarker', 'Read-UpdateReopenFile', 'Write-UpdateReopenFile', 'Save-RunningProfilesForUpdate', 'Get-ProfilesToReopenAfterUpdate',
    'Invoke-ReopenProfilesAfterUpdate', 'Invoke-UpdateReopenTick'))

# ---- version changes -------------------------------------------------------------------------------------------------------------
function New-Spec($claude, $codex, $agy) { [ordered]@{ claude = $claude; codex = $codex; agy = @($agy) } }
function New-Snapshot($spec) {
    $claude = $null; if ($spec.claude) { $claude = [pscustomobject]@{ Kind = 'Msix'; Version = $spec.claude; Exe = 'C:\c\Claude.exe' } }
    $agy = @($spec.agy | Where-Object { $_ } | ForEach-Object { $p = $_.Split('='); [pscustomobject]@{ Id = $p[0]; Version = $p[1] } })
    Get-HarnessAppVersions -ClaudeInfo $claude -CodexInfo ([pscustomobject]@{ Version = $spec.codex }) -AgyInstalls $agy
}
$base = New-Spec '1.0.0' '2.0.0' @('app=3.0.0', 'ide=4.0.0')
$news = @($base, (New-Spec '1.1.0' '2.0.0' @('app=3.0.0', 'ide=4.0.0')), (New-Spec '1.0.0' $null @('app=3.0.0', 'ide=4.0.0')), (New-Spec '1.0.0' '2.0.0' @('app=3.1.0')),
    (New-Spec $null $null @()), (New-Spec '9' '9' @('app=3.0.0', 'ide=4.0.0', 'new=1')))
$old = (New-Snapshot $base) | ConvertTo-Json -Depth 6 | ConvertFrom-Json
$changes = @(foreach ($n in $news) {
    $d = @(Compare-HarnessAppVersions -Old $old -New (New-Snapshot $n) | ForEach-Object { [ordered]@{ app = $_.App; from = $_.From; to = $_.To } })
    [ordered]@{ new = $n; changes = $d }
})
$versions = [ordered]@{ old = $base; cases = $changes }

# ---- stale processes -------------------------------------------------------------------------------------------------------------
function Get-DesktopExePattern { return '^C:\\app\\' }
$exe = 'C:\app\Claude.exe'
function New-Proc($id, $parent, $cmd, $path = $exe) { [ordered]@{ id = $id; parent = $parent; commandLine = $cmd; path = $path } }
$procs = @(
    (New-Proc 100 1 "`"$exe`" --user-data-dir=`"D:\p\ClaudeProfile-A`""), (New-Proc 101 100 "`"$exe`" --type=gpu-process --user-data-dir=`"D:\p\ClaudeProfile-A`""),
    (New-Proc 200 1 "`"$exe`" --USER-DATA-DIR=D:\p\claudeprofile-b\"), (New-Proc 300 1 "`"$exe`""), (New-Proc 301 300 "`"$exe`" --type=renderer"),
    (New-Proc 400 1 'claude.exe code --user-data-dir="D:\p\ClaudeProfile-A"' 'C:\Users\x\.local\bin\claude.exe'), (New-Proc 500 1 $null))
$objects = @($procs | ForEach-Object { [pscustomobject]@{ ProcessId = $_.id; ParentProcessId = $_.parent; CommandLine = $_.commandLine; ExecutablePath = $_.path } })
$stale = @(foreach ($p in @(@('D:\p\ClaudeProfile-A', $false), @('D:\p\ClaudeProfile-B', $false), @('D:\p\ClaudeProfile-C', $false), @('D:\def', $true))) {
    $profile = [pscustomobject]@{ Path = $p[0]; IsDefault = $p[1] }
    $script:seen = @()
    $found = @(Get-ProfileStaleProcesses -Profile $profile -Processes $objects -HasWindow { param($ids) $script:seen = @($ids); $false } | ForEach-Object { $_.ProcessId })
    $shown = @(Get-ProfileStaleProcesses -Profile $profile -Processes $objects -HasWindow { $true }).Count
    [ordered]@{ path = $p[0]; isDefault = $p[1]; asked = @($script:seen); stale = $found; withWindow = $shown }
})
$processes = [ordered]@{ processes = $procs; cases = $stale }

# ---- the reopen file: a run of saves, ticks and reopens, with the file after each ---------------------------------------------------
$tmp = New-TestTempDir
try {
    $script:DefaultProfilePath = 'D:\roam\Claude'
    $file = Join-Path $tmp 'update-reopen.json'
    $t0 = [datetime]::new(2026, 12, 10, 12, 0, 0, [DateTimeKind]::Utc)
    # op, minutes after t0, version, profiles to save or running now
    $steps = @(
        @('save', 0, '1.0', @('D:\p\A', 'D:\p\B\', 'D:\roam\Claude\')), @('save', 0.1, '1.0', @()), @('save', 0.2, '1.0', @('d:\p\a', 'D:\p\C')),
        @('toReopen', 1, '1.0', @()), @('toReopen', 1, '', @()), @('reopen', 2, '1.1', @('D:\p\A')), @('reopen', 3, '1.1', @()), @('save', 4, '1.0', @('D:\p\A', 'D:\p\D')),
        @('save', 5, '2.0', @('D:\p\A')), @('toReopen', 40, '3.0', @()), @('save', 41, '3.0', @('D:\p\E')), @('toReopen', 40, '4.0', @()))
    $log = @(foreach ($s in $steps) {
        $op = $s[0]; $now = $t0.AddMinutes($s[1]); $version = $s[2]; $list = @($s[3]); $result = @()
        if ($op -eq 'save') { Save-RunningProfilesForUpdate -ProfilePaths $list -ClaudeVersion $version -Path $file -Now $now }
        elseif ($op -eq 'toReopen') { $result = @(Get-ProfilesToReopenAfterUpdate -Now $now -CurrentVersion $version -Path $file) }
        else {
            $map = @{}; foreach ($p in $list) { $map[$p] = 1 }
            $result = @(Invoke-ReopenProfilesAfterUpdate -Now $now -CurrentVersion $version -Path $file -RunningMap $map -Launch { param($p) })
        }
        $state = $null
        if (Test-Path -LiteralPath $file) { $d = Read-UpdateReopenFile -Path $file; $state = [ordered]@{ savedAt = $d.SavedAt; version = $d.Version; profiles = @($d.Profiles); reopened = @($d.Reopened) } }
        [ordered]@{ op = $op; minutes = $s[1]; version = $version; list = $list; result = $result; state = $state }
    })

    $configs = @('{"locale":"en"}', '{"updaterReopenTask":{"name":"x","from":"1.0"}}', '{"updaterReopenTask":{"name":"x"}}', '{"updaterReopenTask":{"from":""}}',
        '{"updaterReopenTask":null}', '{"updaterReopenTask":', '{"UpdaterReopenTask":{"from":"1"}}', '{"updaterReopenTask":{"FROM":"7"}}')
    $dir = Join-Path $tmp 'marker'; New-Item -ItemType Directory -Path $dir | Out-Null
    $markers = @(foreach ($c in $configs) {
        [IO.File]::WriteAllText((Join-Path $dir 'config.json'), $c)
        $m = Get-UpdaterReopenMarker -ProfilePath $dir
        $from = $null; if ($m) { $from = $m.From }
        [ordered]@{ config = $c; marked = ($null -ne $m); from = $from }
    })
} finally { Remove-TestTempDir $tmp }

return [ordered]@{ versions = $versions; processes = $processes; reopen = $log; markers = $markers }
