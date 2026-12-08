$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '_TestHelper.ps1')
Add-Type -AssemblyName System.Windows.Forms
$root = Split-Path $PSScriptRoot -Parent
. (Import-TestFunctions -Files @((Join-Path $root 'ClaudeSwitcher.ps1')) -Names @('Get-FirstValue', 'Read-ChatJson', 'Read-ChatHead', 'Get-CodeSessionRoot'))
. (Join-Path $root 'src\Ui.ChatRestart.ps1')

# Nothing real is read or restarted: the profile is a temp folder, the running map, the restart, the launch and the dialogs are fakes.
$fx = New-TestTempDir
try {
    $script:ClaudeApp = [pscustomobject]@{ Kind = 'Classic' }
    $script:SwitcherHome = Join-Path $fx '.switcher'
    $profile = [pscustomobject]@{ Harness = 'claude'; Id = 'Account 2'; Name = 'DL1'; Path = (Join-Path $fx 'Account 2'); IsDefault = $false }
    $store = Join-Path $profile.Path 'claude-code-sessions\acct\org'
    New-Item -ItemType Directory -Path $store -Force | Out-Null
    $now = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
    function Write-Rec($name, $title, $open, $edge) {
        $o = if ($null -eq $open) { 'null' } else { [string][long]$open }
        $json = '{"title":"' + $title + '","cwd":"C:\\work\\p","cliSessionId":"cli-' + $name + '","lastTurnEdgeAt":' + [long]$edge + ',"turnOpenAt":' + $o + '}'
        [IO.File]::WriteAllText((Join-Path $store "local_$name.json"), $json)
    }
    Write-Rec 'work1' 'Working one' ($now - 60000 + 5) ($now - 60000)      # turn open, newer than the last edge: working
    Write-Rec 'work2' 'Working two' ($now - 5000 + 3) ($now - 5000)
    Write-Rec 'idle' 'Idle one' $null ($now - 90000)                         # no open turn
    Write-Rec 'done' 'Finished one' ($now - 70000) ($now - 70000 + 4)        # edge after the open: the turn ended
    Write-Rec 'crash' 'Old crash' ($now - 20 * 3600000 + 5) ($now - 20 * 3600000)   # open for 20 h: a leftover, not work in progress
    (Get-Item (Join-Path $store 'local_crash.json')).LastWriteTime = (Get-Date).AddHours(-20)

    $w = @(Get-ClaudeWorkingSessions -Profile $profile)
    # the same chat under a second account folder is listed once; a newer idle copy there means it is not working
    $store2 = Join-Path $profile.Path 'claude-code-sessions\acct2\org2'
    New-Item -ItemType Directory -Path $store2 -Force | Out-Null
    Copy-Item (Join-Path $store 'local_work1.json') (Join-Path $store2 'local_work1.json')
    (Get-Item (Join-Path $store2 'local_work1.json')).LastWriteTime = (Get-Date).AddMinutes(-30)
    Assert (@(Get-ClaudeWorkingSessions -Profile $profile).Count -eq 2) 'a chat kept under two account folders is listed once'
    Write-Rec 'work1' 'Working one' $null ($now - 1000)
    Move-Item (Join-Path $store 'local_work1.json') (Join-Path $store2 'local_work1.json') -Force
    (Get-Item (Join-Path $store2 'local_work1.json')).LastWriteTime = (Get-Date)
    Assert (@(Get-ClaudeWorkingSessions -Profile $profile).Count -eq 1) 'only the newest record of a chat counts'
    Remove-Item (Join-Path $store2 'local_work1.json'); Write-Rec 'work1' 'Working one' ($now - 60000 + 5) ($now - 60000)
    Assert (@(Get-ClaudeWorkingSessions -Profile $profile -ExcludeIds @('local_work1')).Count -eq 1) 'chats just moved in are left out'
    Assert ($w.Count -eq 2 -and (($w | ForEach-Object { $_.Title } | Sort-Object) -join ',') -eq 'Working one,Working two') "working sessions: $(($w | ForEach-Object { $_.Title }) -join ',')"
    Assert ($w[0].Cwd -eq 'C:\work\p' -and $w[0].CliSessionId -like 'cli-work*' -and $w[0].Id -like 'local_work*') 'a working session carries id, folder and cli session id'
    Assert (@(Get-ClaudeWorkingSessions -Profile ([pscustomobject]@{ Path = (Join-Path $fx 'nothing'); IsDefault = $false })).Count -eq 0) 'a profile with no chat folder has none'

    # the fakes
    $script:Asked = @(); $script:Answers = @('Yes', 'Yes'); $script:Restarted = @(); $script:Launched = @(); $script:Running = @{}
    function Get-RunningProfileMap { return $script:Running }
    function Show-Message { param($Text, $Title, $Buttons, $Icon) $script:Asked += $Text; if ($script:OnAsk) { & $script:OnAsk }; $a = $script:Answers[0]; $script:Answers = @($script:Answers | Select-Object -Skip 1); return $a }
    $script:RestartOk = $true; $script:OnAsk = $null
    $script:QuitMode = 'graceful'
    function Restart-ClaudeProfile { param($Target, $ProcessId) $script:Restarted += "$($Target.Id)|$ProcessId"; $script:LastClaudeQuitMode = $script:QuitMode; return $script:RestartOk }
    function Invoke-LaunchProfile { param($Target) $script:Launched += $Target.Id }
    function Get-ProfileList { return @($profile) }
    $moved = @{ Kind = 'message'; Text = 'Moved 3 of 3 chat(s).'; Restart = $true; RestartCount = 3 }
    $ctx = @{ Status = (New-Object System.Windows.Forms.Label) }

    # not running: nothing to ask, nothing to restart
    Request-ChatPullRestart -Profile $profile -Result $moved -Verb 'moved' -Ctx $ctx
    Assert ($script:Asked.Count -eq 0 -and $script:Restarted.Count -eq 0) 'a closed profile is not asked about'
    # nothing copied: no restart is needed
    $script:Running = @{ ([string]$profile.Path) = 42 }
    Request-ChatPullRestart -Profile $profile -Result @{ Kind = 'message'; Text = 'same'; Restart = $false } -Verb 'moved' -Ctx $ctx
    Assert ($script:Asked.Count -eq 0) 'no question when nothing changed'

    # Later: one dialog that names the count and the working sessions, then nothing happens
    $script:Answers = @('No')
    Request-ChatPullRestart -Profile $profile -Result $moved -Verb 'moved' -Ctx $ctx
    Assert ($script:Asked.Count -eq 1 -and $script:Asked[0] -like "*'DL1' must restart to list 3 moved chat(s)*Save or finish*Restart now?*" -and $script:Asked[0] -like '*Working one*' -and $script:Asked[0] -like '*Working two*') "the warning names the count and what the restart stops: $($script:Asked[0])"
    Assert ($script:Restarted.Count -eq 0 -and -not (Test-Path -LiteralPath (Get-InterruptedDir))) 'Later restarts nothing and saves nothing'
    Assert ($ctx.Status.Text -like "*3 chat(s) appear in 'DL1' after its next restart*") "the panel says when the chats appear: $($ctx.Status.Text)"

    # a chat of this batch is not counted as working in the target (its copied record carries the source's turn fields)
    $script:Asked = @(); $script:Answers = @('No')
    Request-ChatPullRestart -Profile $profile -Result $moved -Verb 'moved' -Ctx $ctx -ExcludeIds @('local_work1')
    Assert ($script:Asked[0] -like '*Working two*' -and $script:Asked[0] -notlike '*Working one*') "the batch's own chats are left out of the warning: $($script:Asked[0])"
    # sessions that start working while the dialog is open are the ones saved and named after Yes
    $script:Asked = @(); $script:Answers = @('Yes', 'No'); $script:Restarted = @()
    $script:OnAsk = { if (-not (Test-Path -LiteralPath (Join-Path $store 'local_late.json'))) { Write-Rec 'late' 'Started late' ([DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds() + 2) ([DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()) } }
    Request-ChatPullRestart -Profile $profile -Result $moved -Verb 'moved' -Ctx $ctx
    $script:OnAsk = $null
    Assert ($script:Asked[0] -notlike '*Started late*' -and $script:Asked[1] -like '*Started late*') "the notice names what was working at the restart, read after Yes: $($script:Asked[1])"
    Remove-Item (Join-Path $store 'local_late.json')
    # the profile did not quit or did not start again: no notice, no snapshot left
    $script:Asked = @(); $script:Answers = @('Yes', 'Yes'); $script:Restarted = @(); $script:RestartOk = $false
    Request-ChatPullRestart -Profile $profile -Result $moved -Verb 'moved' -Ctx $ctx
    $script:RestartOk = $true
    Assert ($script:Restarted.Count -eq 1 -and $script:Asked.Count -eq 1 -and -not (Test-Path -LiteralPath (Get-InterruptedFile -Profile $profile))) 'a failed restart shows no notice and leaves no snapshot'

    # Restart now: the working sessions are saved first, the profile restarts, then the notice names them and Yes opens the profile
    $script:Asked = @(); $script:Answers = @('Yes', 'Yes') ; $script:Restarted = @()
    Request-ChatPullRestart -Profile $profile -Result $moved -Verb 'moved' -Ctx $ctx
    Assert (($script:Restarted -join ',') -eq 'Account 2|42') "Yes restarts the profile: $($script:Restarted -join ',')"
    Assert ($script:Asked.Count -eq 2 -and $script:Asked[1] -like "*working when 'DL1' restarted: *Claude resumes them*Open 'DL1' now?") "the notice after the restart names the sessions: $($script:Asked[1])"

    # the notice texts, exactly, per quit mode
    Assert ((Get-InterruptedNoticeText -ProfileName 'DL1' -Titles 'A', 'B' -QuitMode 'graceful') -ceq "These sessions were working when 'DL1' restarted: A, B. Claude resumes them when it opens; one that was waiting for your approval shows Try again.`n`nOpen 'DL1' now?") 'graceful notice'
    Assert ((Get-InterruptedNoticeText -ProfileName 'DL1' -Titles 'A' -QuitMode 'forced') -ceq "These sessions were working when 'DL1' had to be forced to quit: A. Claude cannot resume them by itself: click Try again in each.`n`nOpen 'DL1' now?") 'forced notice'
    # the mode the restart reported reaches the notice
    $script:Asked = @(); $script:Answers = @('Yes', 'No'); $script:QuitMode = 'forced'
    Request-ChatPullRestart -Profile $profile -Result $moved -Verb 'moved' -Ctx $ctx
    $script:QuitMode = 'graceful'
    Assert ($script:Asked[1] -like "*had to be forced to quit*click Try again*") "a forced restart says so: $($script:Asked[1])"
    Assert (($script:Launched -join ',') -eq 'Account 2' -and -not (Test-Path -LiteralPath (Get-InterruptedFile -Profile $profile))) 'Open launches the profile and the file is deleted once shown'

    # nothing working: says so, and no file is left to show later
    Remove-Item (Join-Path $store 'local_work1.json'), (Join-Path $store 'local_work2.json')
    $script:Asked = @(); $script:Answers = @('Yes'); $script:Restarted = @()
    Request-ChatPullRestart -Profile $profile -Result $moved -Verb 'pulled' -Ctx $ctx
    Assert ($script:Asked.Count -eq 1 -and $script:Asked[0] -like "*3 pulled chat(s)*none is working*" -and $script:Restarted.Count -eq 1) "none working: $($script:Asked[0])"
    Assert (-not (Test-Path -LiteralPath (Get-InterruptedFile -Profile $profile))) 'no snapshot when nothing was working'

    # a restart whose notice was never shown: the next start shows it once; a file of a profile that is gone is dropped silently
    Save-InterruptedSessions -Profile $profile -Sessions @([pscustomobject]@{ Id = 'local_a'; Title = 'Left unfinished'; Cwd = 'C:\w'; CliSessionId = 'c1' })
    Save-InterruptedSessions -Profile ([pscustomobject]@{ Id = 'Gone'; Name = 'Gone' }) -Sessions @([pscustomobject]@{ Id = 'local_b'; Title = 'Orphan'; Cwd = ''; CliSessionId = '' })
    $doc = Get-Content -LiteralPath (Get-InterruptedFile -Profile $profile) -Raw | ConvertFrom-Json
    Assert ($doc.sessions[0].id -eq 'local_a' -and $doc.sessions[0].cwd -eq 'C:\w' -and $doc.sessions[0].cliSessionId -eq 'c1' -and $doc.profileId -eq 'Account 2') 'the snapshot holds session id, title, folder and cli session id'
    $script:Asked = @(); $script:Answers = @('No'); $script:Launched = @()
    Show-PendingInterruptedNotices
    Assert ($script:Asked.Count -eq 1 -and $script:Asked[0] -like '*Left unfinished*' -and $script:Launched.Count -eq 0) 'Dismiss shows the notice once and opens nothing'
    Assert (@(Get-ChildItem -LiteralPath (Get-InterruptedDir) -File).Count -eq 0) 'both files are gone afterwards'
    Show-PendingInterruptedNotices
    Assert ($script:Asked.Count -eq 1) 'it is not shown twice'
    Write-Output 'PASS: working sessions, restart warning (Later and Restart now), interrupted snapshot and notice.'
} finally {
    Remove-Item -LiteralPath $fx -Recurse -Force -ErrorAction SilentlyContinue
}
