$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '_TestHelper.ps1')
$root = Split-Path $PSScriptRoot -Parent
. (Import-TestFunctions -Files @((Join-Path $root 'src\Harness.ProfileGuard.ps1')) -Names @('Test-ProfileIdle'))

# Test-ProfileIdle works on injected process data only: no real app of the owner is looked at.
$claudeProf = [pscustomobject]@{ Harness = 'claude'; Name = 'Work'; Path = 'D:\profiles\ClaudeProfile-Work' }
$codexProf = [pscustomobject]@{ Harness = 'codex'; Id = 'Work'; Name = 'Work'; IsDefault = $false; CodexHome = 'D:\cx\Work'; UserDataDir = 'D:\cx\Work\electron' }
$codexDef = [pscustomobject]@{ Harness = 'codex'; Id = 'Default'; Name = 'Default'; IsDefault = $true; CodexHome = 'D:\u\.codex'; UserDataDir = $null }
$agyProf = [pscustomobject]@{ Harness = 'antigravity'; Id = 'app'; Name = 'Antigravity'; IsDefault = $true; Exe = 'D:\apps\Antigravity\Antigravity.exe' }

# claude
$r = Test-ProfileIdle -Harness claude -Profile $claudeProf -RunningMap @{}
Assert ($r.Idle -eq $true -and @($r.Pids).Count -eq 0 -and $r.Reason -eq '') 'claude idle: no PID, no reason'
$r = Test-ProfileIdle -Harness claude -Profile $claudeProf -RunningMap @{ 'D:\profiles\ClaudeProfile-Work' = 4242 }
Assert ($r.Idle -eq $false -and @($r.Pids).Count -eq 1 -and $r.Pids[0] -eq 4242 -and $r.Reason -eq 'running') 'claude running: Idle false, the PID is returned'
$r = Test-ProfileIdle -Harness claude -Profile ([pscustomobject]@{ Path = 'D:\profiles\ClaudeProfile-Work\' }) -RunningMap @{ 'D:\profiles\ClaudeProfile-Work' = 7 }
Assert ($r.Idle -eq $false -and $r.Pids[0] -eq 7) 'claude: a trailing backslash on the profile path does not matter'
$r = Test-ProfileIdle -Harness claude -Profile $claudeProf -RunningMap @{ 'D:\profiles\ClaudeProfile-Other' = 9 }
Assert ($r.Idle -eq $true) 'claude: another profile running does not block this one'

# codex
$r = Test-ProfileIdle -Harness codex -Profile $codexProf -RunningMap @{}
Assert ($r.Idle -eq $true) 'codex idle'
$r = Test-ProfileIdle -Harness codex -Profile $codexProf -RunningMap @{ 'D:\cx\Work\electron' = 55 }
Assert ($r.Idle -eq $false -and $r.Pids[0] -eq 55 -and $r.Reason -eq 'running') 'codex running: found through the electron dir'
$r = Test-ProfileIdle -Harness codex -Profile $codexDef -RunningMap @{ '' = 3 }
Assert ($r.Idle -eq $false -and $r.Pids[0] -eq 3) 'codex Default is the empty key'
$r = Test-ProfileIdle -Harness codex -Profile $codexDef -RunningMap @{ 'D:\cx\Work\electron' = 55 }
Assert ($r.Idle -eq $true) 'codex: a running Work profile does not block Default'

# antigravity: the hook returns the main PID or nothing
$r = Test-ProfileIdle -Harness antigravity -Profile $agyProf -Query { param($Harness, $Profile) $null }
Assert ($r.Idle -eq $true -and $r.Reason -eq '') 'antigravity idle'
$r = Test-ProfileIdle -Harness antigravity -Profile $agyProf -Query { param($Harness, $Profile) 808 }
Assert ($r.Idle -eq $false -and $r.Pids[0] -eq 808 -and $r.Reason -eq 'running') 'antigravity running'

# query fails: never idle, never a throw
foreach ($h in 'claude', 'codex', 'antigravity') {
    $p = @{ claude = $claudeProf; codex = $codexProf; antigravity = $agyProf }[$h]
    $r = Test-ProfileIdle -Harness $h -Profile $p -Query { throw 'WMI is not available' }
    Assert ($r.Idle -eq $false -and $r.Reason -eq 'cannot-check' -and @($r.Pids).Count -eq 0) "$h query fails: Idle false with cannot-check, no exception"
}
$r = Test-ProfileIdle -Harness claude -Profile ([pscustomobject]@{ Name = 'NoPath' }) -RunningMap @{}
Assert ($r.Idle -eq $false -and $r.Reason -eq 'cannot-check') 'a profile without a path cannot be checked, so it is not idle'

Write-Output 'PASS: ProfileGuard - Test-ProfileIdle for claude, codex, antigravity, and a failing query.'
