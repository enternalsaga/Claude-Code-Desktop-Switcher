$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '_TestHelper.ps1')
$root = Split-Path $PSScriptRoot -Parent

# A whole Move job, Claude to Claude, on temp folders shaped like the Store app's layout: the case that broke in the real app, where
# the job runspace had no $script:ClaudeApp and the target's chat folder came back null. Nothing real is read or written.
# The program's functions reach the job runspace only when they come from a script file, so ClaudeSwitcher.ps1's few are written to one.
$swNames = @('Get-FirstValue', 'Get-SessionActivity', 'Get-SessionActivityAt', 'Read-ChatJson', 'Read-ChatHead', 'Test-TitleNeedsSync', 'Set-JsonTopLevelString', 'Remove-JsonTopLevelKeys', 'Get-CodeSessionRoot', 'Get-CodeSessions', 'Get-CodeSessionStore', 'Copy-CodeSession')
$fnFile = Join-Path ([IO.Path]::GetTempPath()) ('move-job-fn-' + [guid]::NewGuid().ToString('N') + '.ps1')
[IO.File]::WriteAllText($fnFile, (Import-TestFunctions -Files @((Join-Path $root 'ClaudeSwitcher.ps1')) -Names $swNames).ToString())
. $fnFile
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
$script:Store = @{}
function Get-Setting { param($Name) return $script:Store[$Name] }
function Set-Setting { param($Name, $Value) $script:Store[$Name] = $Value }
function Write-HarnessLog { param($Message) }
foreach ($f in 'Harness.SafeWrite', 'Harness.Sync.Config', 'Harness.Core', 'Storage.Scan', 'Storage.Inventory', 'Storage.Guard', 'Ui.ChatStatus', 'Ui.Main', 'Ui.MainChats', 'Ui.ChatTree', 'Ui.ChatTarget', 'Ui.ChatSelection', 'Ui.ChatRestart', 'Ui.MainChatActions', 'Ui.Harness', 'Ui.Sync', 'Ui.Storage', 'Ui.StorageActions') { . (Join-Path $root "src\$f.ps1") }
$script:TempFns = @($fnFile)
function Get-HarnessDisplayName { param($Harness) 'Claude' }
function Register-Harnesses { Reset-HarnessRegistry; Register-Harness -Name 'claude' -Adapter @{ Detect = { }; GetProfiles = { }; Launch = { }; ListChats = { }; Export = { throw 'the bundle path must not run' }; ImportNative = { throw 'the bundle path must not run' }; ImportHandoff = { }; ImportNeedsClose = { $false } } }
$fx = Join-Path ([IO.Path]::GetTempPath()) ('move-job-' + [guid]::NewGuid().ToString('N'))
$script:SwitcherHome = Join-Path $fx '.switcher'   # the transfer's default bundle folder is named even when the fast path writes none
$oldLocal = $env:LOCALAPPDATA; $oldApp = $script:ClaudeApp
try {
    $env:LOCALAPPDATA = Join-Path $fx 'Local'
    $pkg = Join-Path $env:LOCALAPPDATA 'Packages\Claude_test'
    $script:ClaudeApp = [pscustomobject]@{ Kind = 'Msix'; DefaultProfilePath = (Join-Path $pkg 'LocalCache\Roaming\Claude') }
    $defStore = Join-Path $env:LOCALAPPDATA 'Claude-Data\Claude_test\claude-code-sessions\acctDef\orgDef'
    $srcStore = Join-Path $pkg 'LocalCache\Local\ClaudeProfiles\Second\claude-code-sessions\acctSrc\orgSrc'
    New-Item -ItemType Directory -Path $defStore, $srcStore -Force | Out-Null
    foreach ($n in 1..3) {
        [IO.File]::WriteAllText((Join-Path $srcStore "local_c$n.json"), ('{"title":"Chat ' + $n + '","cwd":"C:\\work\\p","account":"acctSrc","org":"orgSrc","sessionId":"local_c' + $n + '","cliSessionId":"cli-' + $n + '","lastActivityAt":170000000000' + $n + '}'))
    }
    $second = [pscustomobject]@{ Harness = 'claude'; Id = 'Second'; Name = 'Second'; Path = (Join-Path $env:LOCALAPPDATA 'ClaudeProfiles\Second'); IsDefault = $false }
    $default = [pscustomobject]@{ Harness = 'claude'; Id = 'Default'; Name = 'Default'; Path = $script:ClaudeApp.DefaultProfilePath; IsDefault = $true }
    $chats = @(Get-CodeSessions -Source $second | Sort-Object Title | ForEach-Object { [pscustomobject]@{ ChatId = $_.Id; Title = $_.Title; Session = $_ } })
    Assert ($chats.Count -eq 3) "the source profile lists its chats: $($chats.Count)"

    $job = Start-StorageJob -Script (Get-ChatMoveJobScript) -Arguments @{ HarnessName = 'claude'; Target = $default; Chats = $chats } -Total 3
    $sw = [Diagnostics.Stopwatch]::StartNew(); while (-not $job.Progress['Finished'] -and $sw.Elapsed.TotalSeconds -lt 60) { Start-Sleep -Milliseconds 50 }
    Assert ($job.Progress['Finished'] -and -not $job.Progress['Error'] -and $job.Progress['Done'] -eq 3) "the move job finished: $($job.Progress['Error'])"
    $res = @($job.Progress['Result'])
    Assert ($res.Count -eq 3 -and @($res | Where-Object { $_.Result.Kind -ne 'message' }).Count -eq 0) "every chat moved: $(($res | ForEach-Object { $_.Result.Text }) -join ' | ')"
    Assert ($res[0].Result.Text -eq 'Copied into Claude / Default.' -and $res[0].Result.Restart -eq $true) "the answer is the usual one and asks for a restart: $($res[0].Result.Text)"
    foreach ($n in 1..3) {
        $f = Join-Path $defStore "local_c$n.json"
        Assert (Test-Path -LiteralPath $f) "chat $n is in Default's chat folder"
        $j = Get-Content -LiteralPath $f -Raw | ConvertFrom-Json
        Assert ($j.account -eq 'acctDef' -and $j.org -eq 'orgDef' -and $j.sessionId -eq "local_c$n") "chat $n carries the target's account and org"
    }
    Close-StorageScan -Scan $job

    # a target with no chat folder is a per-chat error with a plain message, not a binding error
    $nowhere = [pscustomobject]@{ Harness = 'claude'; Id = 'Nowhere'; Name = 'Nowhere'; Path = (Join-Path $fx 'nothing'); IsDefault = $false }
    Register-Harnesses
    $one = Invoke-ChatMoveOne -HarnessName 'claude' -Target $nowhere -Chat $chats[0]
    Assert ($one.Kind -eq 'error' -and $one.Text -like "*Could not find Nowhere's chat folder*") "no chat folder: $($one.Text)"
    # the warm-up reads the panel's profile in a runspace of its own: the records are in the process-wide cache afterwards
    $warmStore = Join-Path $pkg 'LocalCache\Local\ClaudeProfiles\Warm\claude-code-sessions\acctW\orgW'
    New-Item -ItemType Directory -Path $warmStore -Force | Out-Null
    foreach ($n in 1..3) { [IO.File]::WriteAllText((Join-Path $warmStore "local_w$n.json"), ('{"title":"Warm ' + $n + '","lastActivityAt":1' + $n + '}')) }
    $warm = [pscustomobject]@{ Harness = 'claude'; Id = 'Warm'; Name = 'Warm'; Path = (Join-Path $env:LOCALAPPDATA 'ClaudeProfiles\Warm'); IsDefault = $false }
    [void](Read-ChatHead (Get-Item -LiteralPath (Join-Path $warmStore 'local_w1.json')))   # the type exists in this process; the cache is empty for the rest
    $before = [ChatHeadReader]::Count
    Start-ChatListWarmup -Ctx ([pscustomobject]@{ Profile = $warm; TargetBox = $null })
    $sw = [Diagnostics.Stopwatch]::StartNew(); while ([ChatHeadReader]::Count -lt $before + 2 -and $sw.Elapsed.TotalSeconds -lt 60) { [System.Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 50 }
    Assert ([ChatHeadReader]::Count -ge $before + 2) "the warm-up read the profile's records: $before -> $([ChatHeadReader]::Count)"
    $sw.Restart(); while ($sw.Elapsed.TotalSeconds -lt 1.5) { [System.Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 50 }   # its timer frees the runspace
    Write-Output 'PASS: a whole Move job on Store-shaped temp folders, per-chat error for a target without a chat folder, list warm-up.'
} finally {
    $env:LOCALAPPDATA = $oldLocal; $script:ClaudeApp = $oldApp
    foreach ($t in @($script:TempFns)) { Remove-Item -LiteralPath $t -Force -ErrorAction SilentlyContinue }
    Remove-Item -LiteralPath $fx -Recurse -Force -ErrorAction SilentlyContinue
}
