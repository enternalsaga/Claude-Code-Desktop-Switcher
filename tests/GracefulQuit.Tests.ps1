$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '_TestHelper.ps1')
$root = Split-Path $PSScriptRoot -Parent
. (Join-Path $root 'src\Harness.GracefulQuit.ps1')

# Only throwaway processes started here are ever touched.
$script:Started = @()
function New-Sleeper {
    $p = Start-Process -FilePath 'powershell.exe' -ArgumentList '-NoProfile', '-Command', 'Start-Sleep 60' -PassThru -WindowStyle Hidden
    $script:Started += $p
    return $p
}
function Test-Gone($p) { $p.Refresh(); return $p.HasExited }
$script:Killed = @()
$kill = { param($id) $script:Killed += $id; Stop-Process -Id $id -Force -ErrorAction SilentlyContinue }

try {
    # the app closes by itself
    $p = New-Sleeper
    $r = Stop-ProcessGracefully -ProcessId $p.Id -TimeoutSec 5 -Rm { param($id, $sec) Stop-Process -Id $id -Force; return 0 } -Kill $kill
    Assert ($r -ceq 'graceful' -and $script:Killed.Count -eq 0 -and (Test-Gone $p)) "success is graceful and nothing is forced: $r"

    # the Restart Manager refuses
    $p = New-Sleeper; $script:Killed = @()
    $r = Stop-ProcessGracefully -ProcessId $p.Id -TimeoutSec 5 -Rm { param($id, $sec) return 351 } -Kill $kill
    Assert ($r -ceq 'forced' -and $script:Killed -contains $p.Id -and (Test-Gone $p)) "an Rm error falls back to the forced kill: $r"

    # the Restart Manager throws
    $p = New-Sleeper; $script:Killed = @()
    $r = Stop-ProcessGracefully -ProcessId $p.Id -TimeoutSec 5 -Rm { param($id, $sec) throw 'no rstrtmgr' } -Kill $kill
    Assert ($r -ceq 'forced' -and $script:Killed -contains $p.Id) "an Rm exception falls back: $r"

    # asked, but still running at the timeout
    $p = New-Sleeper; $script:Killed = @()
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $r = Stop-ProcessGracefully -ProcessId $p.Id -TimeoutSec 2 -Rm { param($id, $sec) return 0 } -Kill $kill
    Assert ($r -ceq 'forced' -and $watch.Elapsed.TotalSeconds -ge 1.5 -and (Test-Gone $p)) "still running at the timeout: forced ($r after $($watch.Elapsed.TotalSeconds) s)"

    # nothing helps: failed, without throwing
    $p = New-Sleeper
    $r = Stop-ProcessGracefully -ProcessId $p.Id -TimeoutSec 1 -Rm { param($id, $sec) return 351 } -Kill { param($id) throw 'denied' }
    Assert ($r -ceq 'failed' -and -not (Test-Gone $p)) "a process that cannot be stopped: failed ($r)"

    # the app quits by itself but leaves a child behind: still graceful, and the child goes too (as taskkill /T did)
    $parent = Start-Process -FilePath 'powershell.exe' -ArgumentList '-NoProfile', '-Command', "Start-Process powershell.exe -ArgumentList '-NoProfile','-Command','Start-Sleep 60' -WindowStyle Hidden; Start-Sleep 60" -PassThru -WindowStyle Hidden
    $script:Started += $parent
    $child = $null; $until = (Get-Date).AddSeconds(20)
    while (-not $child -and (Get-Date) -lt $until) { $child = Get-CimInstance Win32_Process -Filter "ParentProcessId=$($parent.Id) AND Name='powershell.exe'"; Start-Sleep -Milliseconds 200 }
    Assert ($null -ne $child) 'the test child started'
    $childProc = Get-Process -Id $child.ProcessId; $script:Started += $childProc; $script:Killed = @()
    $r = Stop-ProcessGracefully -ProcessId $parent.Id -TimeoutSec 2 -Rm { param($id, $sec) Stop-Process -Id $id -Force; return 0 } -Kill $kill
    Assert ($r -ceq 'graceful' -and (Test-Gone $childProc) -and $script:Killed -contains $childProc.Id) "leftover child cleaned up, mode stays graceful: $r"

    # a process that is already gone
    $gone = New-Sleeper; Stop-Process -Id $gone.Id -Force; $gone.WaitForExit(); $script:Killed = @()
    $r = Stop-ProcessGracefully -ProcessId $gone.Id -TimeoutSec 1 -Rm { param($id, $sec) throw 'must not be called' } -Kill $kill
    Assert ($r -ceq 'graceful' -and $script:Killed.Count -eq 0) "nothing to stop: $r"

    # wrong name: the PID now belongs to another program, so nothing is stopped
    $p = New-Sleeper; $script:Killed = @(); $script:RmCalled = $false
    $r = Stop-ProcessGracefully -ProcessId $p.Id -TimeoutSec 2 -ExpectedName 'claude' -Rm { param($id, $sec) $script:RmCalled = $true; return 0 } -Kill $kill
    Assert ($r -ceq 'failed' -and -not (Test-Gone $p) -and $script:Killed.Count -eq 0 -and -not $script:RmCalled) "wrong name: failed, the process is untouched and still alive ($r)"
    Stop-Process -Id $p.Id -Force
    # right name: same behaviour as without the check (the name compare ignores case)
    $p = New-Sleeper; $script:Killed = @()
    $r = Stop-ProcessGracefully -ProcessId $p.Id -TimeoutSec 5 -ExpectedName 'PowerShell' -Rm { param($id, $sec) Stop-Process -Id $id -Force; return 0 } -Kill $kill
    Assert ($r -ceq 'graceful' -and (Test-Gone $p)) "right name: stopped as before ($r)"

    # the real Restart Manager on a throwaway process in its own hidden console: Windows does close it (checked 2026-12-08)
    $p = New-Sleeper; Start-Sleep -Seconds 2
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $r = Stop-ProcessGracefully -ProcessId $p.Id -TimeoutSec 5
    Assert ($watch.Elapsed.TotalSeconds -le 10) "done within the timeout plus 5 s: $($watch.Elapsed.TotalSeconds) s"
    Assert (Test-Gone $p) 'the process is gone'
    Assert ($r -ceq 'graceful') "the real Restart Manager closes it: $r"

    # the real taskkill fallback
    $p = New-Sleeper
    $r = Stop-ProcessGracefully -ProcessId $p.Id -TimeoutSec 5 -Rm { param($id, $sec) return 351 }
    Assert ($r -ceq 'forced' -and (Test-Gone $p)) "the default kill ends it: $r"
    Write-Output "PASS: graceful quit - Rm first, forced kill only as fallback, never throws."
} finally {
    foreach ($s in $script:Started) { try { if (-not $s.HasExited) { Stop-Process -Id $s.Id -Force } } catch { } }
}
