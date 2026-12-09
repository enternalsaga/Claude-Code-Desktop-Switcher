# Harness.ProfileGuard.ps1 - one check that a profile's app is not running, before the switcher changes that profile's data.
# Uses Get-RunningProfileMap (ClaudeSwitcher.ps1), Get-CodexRunningMap (Harness.Codex.Profiles.ps1) and Find-AgyMainProcessId
# (Harness.Antigravity.Profiles.ps1). ASCII only.

# Returns @{ Idle = [bool]; Pids = @([int]); Reason = '' | 'running' | 'cannot-check' }. Never throws: when the process
# list cannot be read (or the profile has no path to look for), the answer is "not idle", Reason 'cannot-check', so the caller
# does nothing. -RunningMap is a ready map for claude (profile path -> PID) or codex (electron dir, '' for Default -> PID).
# -Query replaces the process lookup: { param($Harness, $Profile) } returns that same map for claude and codex, and the main
# PID (or $null) for antigravity. Tests use both, so no real app is looked at.
function Test-ProfileIdle {
    param(
        [Parameter(Mandatory)][ValidateSet('claude', 'codex', 'antigravity')][string]$Harness,
        [Parameter(Mandatory)]$Profile,
        [hashtable]$RunningMap,
        [scriptblock]$Query
    )
    try {
        $found = $null
        if ($Harness -eq 'antigravity') {
            $found = $(if ($Query) { & $Query $Harness $Profile } else { Find-AgyMainProcessId -Exe ([string]$Profile.Exe) })
        } else {
            $map = $(if ($PSBoundParameters.ContainsKey('RunningMap')) { $RunningMap } elseif ($Query) { & $Query $Harness $Profile } elseif ($Harness -eq 'claude') { Get-RunningProfileMap } else { Get-CodexRunningMap })
            if ($Harness -eq 'claude') {
                if (-not $Profile.Path) { throw 'the profile has no path' }
                $key = ([string]$Profile.Path).TrimEnd('\')
            } else {
                $key = $(if ($Profile.IsDefault -or -not $Profile.UserDataDir) { '' } else { ([string]$Profile.UserDataDir).TrimEnd('\') })
            }
            $found = $map[$key]
        }
        $pids = @(@($found) | Where-Object { $_ } | ForEach-Object { [int]$_ })
        if ($pids.Count) { return @{ Idle = $false; Pids = $pids; Reason = 'running' } }
        return @{ Idle = $true; Pids = @(); Reason = '' }
    } catch {
        return @{ Idle = $false; Pids = @(); Reason = 'cannot-check' }
    }
}
