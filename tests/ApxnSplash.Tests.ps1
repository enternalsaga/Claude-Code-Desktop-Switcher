$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '_TestHelper.ps1')
$root = Split-Path $PSScriptRoot -Parent
. (Join-Path $root 'src\Ui.ApxnSplash.ps1')

$tmp = New-TestTempDir
try {
    # which starts are a window start
    Assert (Test-ApxnSplashGuiStart -Bound @{}) 'no parameters: the window starts'
    Assert (Test-ApxnSplashGuiStart -Bound @{ Tray = $true; ClaudePath = 'x' }) '-Tray and -ClaudePath still start the window'
    Assert (-not (Test-ApxnSplashGuiStart -Bound @{ Install = $true })) '-Install is a command, not a window start'
    Assert (-not (Test-ApxnSplashGuiStart -Bound @{ Launch = 'Work'; Tray = $true })) '-Launch is a command'

    # no env, no exe: nothing happens and nothing throws
    $script:ApxnSplash = 'stale'
    Assert ($null -eq (Start-ApxnSplash -ExePath $null -StatusDir $tmp)) 'no APXN_SPLASH_EXE: no card'
    Assert ($null -eq $script:ApxnSplash) 'no card: the state is cleared'
    Assert ($null -eq (Start-ApxnSplash -ExePath (Join-Path $tmp 'missing.exe') -StatusDir $tmp)) 'a missing exe: no card'
    Write-ApxnSplash 'step ignored'
    Assert (@(Get-ChildItem -LiteralPath $tmp -Filter 'apxn-splash-*').Count -eq 0) 'no card: no status file'

    # a stub that records its command line
    $argsFile = Join-Path $tmp 'args.txt'
    $stub = Join-Path $tmp 'apxn-splash-stub.cmd'
    Set-Content -LiteralPath $stub -Value ('@echo %* > "{0}"' -f $argsFile) -Encoding ASCII
    $status = Start-ApxnSplash -ExePath $stub -StatusDir $tmp
    Assert ($status -and (Test-Path -LiteralPath $status)) 'the status file is created'
    Assert ((Split-Path $status -Leaf) -ceq "apxn-splash-claude-switcher-$PID.txt") "the status file name carries the pid: $status"
    $deadline = (Get-Date).AddSeconds(15)
    while (-not (Test-Path -LiteralPath $argsFile) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 100 }
    Assert (Test-Path -LiteralPath $argsFile) 'the exe was started'
    $got = (Get-Content -LiteralPath $argsFile -Raw).Trim()
    Assert ($got -like "--app claude-switcher --status `"$status`" --pid $PID*") "the command line follows the contract: $got"

    # lines are appended in order, as UTF-8 without a BOM; ready only once
    Write-ApxnSplash 'step Finding Claude'
    Write-ApxnSplash "step Reading`r`nthe profiles"
    Write-ApxnSplash 'log a tail line'
    Write-ApxnSplash 'ready'
    Write-ApxnSplash 'ready'
    $bytes = [IO.File]::ReadAllBytes($status)
    Assert (-not ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF)) 'no BOM'
    $lines = @([IO.File]::ReadAllLines($status))
    Assert (($lines -join '|') -ceq 'step Finding Claude|step Reading the profiles|log a tail line|ready') "lines in order, one ready: $($lines -join '|')"
    Write-ApxnSplash ('fail ' + ('x' * 500))
    Assert (@([IO.File]::ReadAllLines($status))[-1].Length -le 200) 'a long line is cut'

    # removed on exit, and a second Stop is harmless
    Stop-ApxnSplash
    Assert (-not (Test-Path -LiteralPath $status)) 'the status file is removed'
    Assert ($null -eq $script:ApxnSplash) 'the state is cleared'
    Stop-ApxnSplash
    Write-ApxnSplash 'step after stop'

    # errors are swallowed: an unwritable status folder, a status path that vanished
    Assert ($null -eq (Start-ApxnSplash -ExePath $stub -StatusDir (Join-Path $tmp 'no\such\folder'))) 'an unwritable status folder: no card, no throw'
    $script:ApxnSplash = Join-Path $tmp 'no\such\folder\s.txt'; $script:ApxnSplashReady = $false
    Write-ApxnSplash 'step into the void'
    Stop-ApxnSplash
    'ApxnSplash.Tests: all passed'
} finally {
    Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
}
