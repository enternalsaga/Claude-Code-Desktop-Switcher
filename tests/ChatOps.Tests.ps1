$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '_TestHelper.ps1')
$root = Split-Path $PSScriptRoot -Parent
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
$fromMain = Import-TestFunctions -Files @((Join-Path $root 'ClaudeSwitcher.ps1')) -Names @('Set-JsonTopLevelString', 'Remove-JsonTopLevelKeys', 'Get-FirstValue', 'Get-SessionActivity', 'Get-SessionActivityAt',
    'Read-ChatJson', 'Read-ChatHead', 'Test-TitleNeedsSync', 'Copy-CodeSession')
# written to a file: the background job takes only functions that come from a script file, as they do in the app
$fromMainFile = Join-Path ([IO.Path]::GetTempPath()) ('chatops-main-' + [guid]::NewGuid().ToString('N') + '.ps1')
[IO.File]::WriteAllText($fromMainFile, $fromMain.ToString(), (New-Object Text.UTF8Encoding($true)))
. $fromMainFile
foreach ($f in 'Harness.SafeWrite', 'Harness.Core', 'Harness.Sqlite', 'Harness.Claude', 'Harness.Codex.Chats', 'Harness.Sync.Crypto', 'Harness.Sync.Config', 'Harness.Sync.Store', 'Storage.Scan', 'Storage.Inventory', 'Storage.Inventory.Antigravity',
    'Storage.DriveArchive', 'Storage.Guard', 'Storage.Archive', 'Storage.Harness', 'Harness.ChatOps', 'Ui.ChatStatus', 'Ui.Main', 'Ui.MainChats', 'Ui.ChatTree', 'Ui.ChatTarget', 'Ui.ChatSelection', 'Ui.ChatRestart',
    'Ui.MainChatActions', 'Ui.Storage', 'Ui.StorageActions', 'Ui.ChatOps', 'Ui.ChatStaging', 'Ui.ChatDrag', 'Ui.Harness') { . (Join-Path $root "src\$f.ps1") }

# Fake stores under %TEMP% only. No real profile is read, no app is stopped or started.
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('chatops-test-' + [guid]::NewGuid().ToString('N'))
$utf8 = New-Object Text.UTF8Encoding($false)
$script:SwitcherHome = $tmp
function Write-Text($path, $text) { New-Item -ItemType Directory -Path (Split-Path $path) -Force | Out-Null; [IO.File]::WriteAllText($path, $text, $utf8) }
function New-Row($id, $parent, $activity, $forkOf) {
    [pscustomobject]@{ Title = "T-$id"; Folder = 'Proj'; When = "w$activity"; Chat = [pscustomobject]@{ ChatId = $id; Title = "T-$id"; SpawnedFrom = $parent; Parent = $forkOf; Activity = $activity; Updated = (Get-Date) } }
}
$ids = { param($moves) (@($moves | ForEach-Object { '{0}>{1}' -f $_.ChatId, $_.ParentId }) | Sort-Object) -join ' ' }

try {
    # ---- the tree logic ------------------------------------------------------------------------------------------------------
    # p > k1 > g1 ; p > k2 ; o ; f is a fork of o
    $rows = @((New-Row 'p' '' 900), (New-Row 'k1' 'p' 800), (New-Row 'g1' 'k1' 700), (New-Row 'k2' 'p' 600), (New-Row 'o' '' 500), (New-Row 'f' '' 400 'o'))

    $plan = Get-ChatReparentPlan -Rows $rows -ChatIds @('p') -ParentId 'g1'
    Assert (-not $plan.Moves.Count -and $plan.Refused.Count -eq 1) 'a chat cannot go under its own grandchild'
    Assert ((Get-ChatReparentPlan -Rows $rows -ChatIds @('o') -ParentId 'o').Refused.Count -eq 1) 'a chat cannot be its own parent'
    Assert ((& $ids (Get-ChatReparentPlan -Rows $rows -ChatIds @('k1', 'g1', 'o') -ParentId 'k2').Moves) -ceq 'k1>k2 o>k2') 'a ticked tree keeps its shape'
    Assert (-not (Get-ChatReparentPlan -Rows $rows -ChatIds @('k1') -ParentId 'p').Moves.Count) 'no change when already there'
    Assert ((& $ids (Get-ChatReparentPlan -Rows $rows -ChatIds @('f') -ParentId '').Moves) -ceq 'f>') 'a fork can be made top level'
    Assert (((Get-ChatParentCandidates -Rows $rows -ChatIds @('k1') | ForEach-Object { $_.Chat.ChatId }) -join ',') -ceq 'p,k2,o,f') 'candidates leave out the chat and what is below it'

    $drop = Get-ChatDropPlan -Rows $rows -ChatIds @('o') -HitChatId 'k2'
    Assert ($drop.Ok -and $drop.ParentId -ceq 'k2' -and (& $ids $drop.Moves) -ceq 'o>k2') 'drop on a row = under it'
    $drop = Get-ChatDropPlan -Rows $rows -ChatIds @('k1') -HitChatId ''
    Assert ($drop.Ok -and (& $ids $drop.Moves) -ceq 'k1>') 'drop on empty space = top level'
    Assert (-not (Get-ChatDropPlan -Rows $rows -ChatIds @('p') -HitChatId 'k2').Ok) 'drop on a child of itself is refused'
    Assert (-not (Get-ChatDropPlan -Rows $rows -ChatIds @('o') -HitChatId '').Ok) 'a top chat dropped on nothing changes nothing'

    Assert ((Get-ChatReparentPlan -Rows $rows -ChatIds @('o') -ParentId 'k2').Moves[0].ParentTitle -ceq 'T-k2') 'a move carries the title of its new parent'
    $merge = Get-ChatMergePlan -Rows $rows -ChatIds @('k1', 'o')
    Assert ($merge.Moves[0].ParentTitle -ceq 'T-k1') 'merged children get the kept chat title'
    Assert ($merge.Keep.Chat.ChatId -eq 'k1' -and $merge.Older[0].Chat.ChatId -eq 'o') 'merge keeps the most recently active chat'
    Assert ((& $ids $merge.Moves) -ceq 'f>k1') 'children of an archived chat move under the kept one'
    # the kept chat sits below an archived one: it takes that place, the chat in between hangs under it, no loop
    $chain = @((New-Row 'top' '' 10), (New-Row 'a' 'top' 20), (New-Row 'b' 'a' 15), (New-Row 'k' 'b' 99))
    $merge = Get-ChatMergePlan -Rows $chain -ChatIds @('a', 'k')
    Assert ((& $ids $merge.Moves) -ceq 'b>k k>top') "no loop: $(& $ids $merge.Moves)"
    Assert ($null -eq (Get-ChatMergePlan -Rows $rows -ChatIds @('o'))) 'one chat is not a merge'

    $work = Get-ChatOpsWork -Kind 'Archive' -Views $rows -ChatIds @('o', 'k2') -Working @(@{ Id = 'o' })
    Assert (($work.ChatIds -join ',') -ceq 'k2' -and $work.Refused[0].Title -eq 'T-o' -and $work.Refused[0].Reason -match 'working') 'a working chat is refused with a reason'
    Assert ((Get-ChatOpsWork -Kind 'Archive' -Views $rows -ChatIds @('o') -Working @(@{ Id = 'o' })).Problem) 'nothing left to archive is said'
    $work = Get-ChatOpsWork -Kind 'Merge' -Views $rows -ChatIds @('k1', 'o', 'k2') -Working @(@{ Id = 'k1' }, @{ Id = 'o' })
    Assert ($work.Keep.Chat.ChatId -eq 'k1' -and ($work.ChatIds -join ',') -ceq 'k2') 'a working chat can be kept, never archived by a merge'
    $ask = Get-ChatOpsPrompt -Kind 'Merge' -Rows $work.Rows -Keep $work.Keep -Refused $work.Refused -ProfileName 'DL' -Running $true -Working @(@{ Title = 'busy one' })
    Assert ($ask -match "Keep 'T-k1' \(w800\), archive 1 older" -and $ask -match "closes to apply" -and $ask -match 'busy one' -and $ask -match 'T-o: it is working') "the merge question:`n$ask"
    $many = @(1..12 | ForEach-Object { New-Row "m$_" '' $_ })
    $ask = Get-ChatOpsPrompt -Kind 'Archive' -Rows $many -ProfileName 'DL' -Running $false -TargetText 'D:\a'
    Assert ($ask -match 'Archive 12 chat' -and $ask -match 'T-m10' -and $ask -notmatch 'T-m11' -and $ask -match '2 more' -and $ask -notmatch 'running') "first ten titles:`n$ask"

    # ---- the parent key: only it changes ---------------------------------------------------------------------------------------
    $head = '{"sessionId":"local_c","cliSessionId":"c1","title":"Child \"one\"","nested":{"spawnedFrom":{"sessionId":"local_deep"}},"text":"has ,} chars"'
    $file = Join-Path $tmp 'edit\local_c.json'
    Write-Text $file ($head + ',"spawnedFrom":{"sessionId":"local_old","name":"n","title":"Old parent","userFork":true,"taskId":"t"},"forkedFromSessionId":"local_src","z":1}')
    Set-ChatRecordParent -Path $file -ParentId 'local_new' -ParentTitle 'New parent'
    $got = [IO.File]::ReadAllText($file)
    Assert ($got -ceq ($head + ',"spawnedFrom":{"sessionId":"local_new","name":"n","title":"New parent","taskId":"t"},"forkedFromSessionId":"local_src","z":1}')) "existing link: session id and the parent's title change, userFork goes:`n$got"
    Set-ChatRecordParent -Path $file -ParentId ''
    $got = [IO.File]::ReadAllText($file)
    Assert ($got -ceq ($head + ',"z":1}')) "top level removes the parent keys, nothing else:`n$got"
    Set-ChatRecordParent -Path $file -ParentId 'local_new' -ParentTitle 'The "parent"'
    $got = [IO.File]::ReadAllText($file)
    Assert ($got -ceq ($head + ',"z":1,"spawnedFrom":{"sessionId":"local_new","sideSession":true,"title":"The \"parent\""}}')) "a new link holds the parent's title, the rest byte-identical:`n$got"
    Set-ChatRecordParent -Path $file -ParentId 'local_unknown'
    Assert ((Get-Content $file -Raw | ConvertFrom-Json).spawnedFrom.title -ceq '') 'an unknown parent title is empty, never the child title'
    Assert ([IO.File]::ReadAllBytes($file)[0] -eq 123) 'no BOM is added'
    $before = [IO.File]::ReadAllText($file)
    $threw = ''
    try { Set-ChatRecordParent -Path $file -ParentId 'local_other' -BeforeReplace { param($p) [IO.File]::AppendAllText($p, ' ') } } catch { $threw = $_.Exception.Message }
    Assert ($threw -match 'changed while' -and [IO.File]::ReadAllText($file) -ceq ($before + ' ')) 'a record that changed during the edit is left alone'
    Assert (@(Get-ChildItem (Split-Path $file)).Count -eq 1) 'no temporary file stays'

    # ---- archive and merge on a fake store -----------------------------------------------------------------------------------
    $proj = Join-Path $tmp 'claude\projects'; $slug = ConvertTo-ClaudeProjectSlug 'C:\work\alpha'
    $s1 = Join-Path $tmp 'p1\claude-code-sessions'; $s2 = Join-Path $tmp 'p2\claude-code-sessions'
    $add = {
        param($sessions, $id, $cli, $activity, $parent)
        $link = $(if ($parent) { ',"spawnedFrom":{"sessionId":"' + $parent + '"}' } else { '' })
        Write-Text (Join-Path $sessions "acct\org\$id.json") ('{"sessionId":"' + $id + '","cliSessionId":"' + $cli + '","title":"' + $id + '","cwd":"C:\\work\\alpha","lastActivityAt":' + $activity + $link + '}')
        Write-Text (Join-Path $proj "$slug\$cli.jsonl") ('{"type":"user","sessionId":"' + $cli + '"}' + "`n")
        Write-Text (Join-Path $proj "$slug\$cli\tool-results\out.txt") $cli
    }
    $c1 = 'aaaaaaaa-0000-4000-8000-000000000001'; $c2 = 'aaaaaaaa-0000-4000-8000-000000000002'; $c3 = 'aaaaaaaa-0000-4000-8000-000000000003'; $c4 = 'aaaaaaaa-0000-4000-8000-000000000004'
    & $add $s1 'local_old' $c1 1000
    & $add $s1 'local_new' $c2 2000
    & $add $s1 'local_kid' $c3 1500 'local_old'
    & $add $s1 'local_shared' $c4 1200
    & $add $s2 'local_shared' $c4 1200
    $roots = @{ ClaudeProjects = $proj; CodexHomes = @(); AgyDirs = @(); ClaudeProfiles = @(
        @{ Id = 'Default'; Name = 'Default'; SessionRoot = $s1; DataDir = (Join-Path $tmp 'p1'); IsDefault = $true },
        @{ Id = 'Work'; Name = 'Work'; SessionRoot = $s2; DataDir = (Join-Path $tmp 'p2'); IsDefault = $false }) }
    $target = @{ Kind = 'local'; Path = (Join-Path $tmp 'archive'); PathMap = @{} }
    $request = { param($chatIds, $moves) @{ Roots = $roots; Profile = @{ Id = 'Default'; Name = 'Default'; SessionRoot = $s1 }; ChatIds = @($chatIds); Moves = @($moves); Target = $target; MachineId = 'm'; Running = @{} } }
    $free = { param($p) $false }

    # a running profile is protected by the Storage guard: nothing is removed
    $req = & $request @('local_old') @(); $req.Running = @{ claude = @('Default') }
    $r = Invoke-ChatOps -Request $req -LockProbe $free
    Assert (-not $r.Archived[0].Ok -and $r.Archived[0].Reason -match 'running' -and (Test-Path (Join-Path $s1 'acct\org\local_old.json'))) 'running profile: refused, file kept'

    # merge: the older chat is archived, its child moves under the kept one
    $views = @((New-Row 'local_old' '' 1000), (New-Row 'local_new' '' 2000), (New-Row 'local_kid' 'local_old' 1500))
    $merge = Get-ChatOpsWork -Kind 'Merge' -Views $views -ChatIds @('local_old', 'local_new')
    $oldRecord = [IO.File]::ReadAllText((Join-Path $s1 'acct\org\local_old.json'))
    $r = Invoke-ChatOps -Request (& $request $merge.ChatIds $merge.Moves) -LockProbe $free
    Assert ($r.Archived[0].Ok -and $r.Moved[0].Ok) "merge: $($r.Archived[0].Reason) $($r.Moved[0].Reason)"
    Assert (-not (Test-Path (Join-Path $s1 'acct\org\local_old.json')) -and -not (Test-Path (Join-Path $proj "$slug\$c1.jsonl")) -and -not (Test-Path (Join-Path $proj "$slug\$c1"))) 'the older chat and its transcript are gone'
    Assert ((Test-Path (Join-Path $s1 'acct\org\local_new.json')) -and (Test-Path (Join-Path $proj "$slug\$c2.jsonl"))) 'the kept chat is untouched'
    $link = (Get-Content (Join-Path $s1 'acct\org\local_kid.json') -Raw | ConvertFrom-Json).spawnedFrom
    Assert ($link.sessionId -eq 'local_new') 'the child hangs under the kept chat'

    # it is in the Storage archive and comes back from it
    $entries = @(Get-StorageArchiveIndex -Target $target)
    Assert ($entries.Count -eq 1 -and $entries[0].title -eq 'local_old') 'the archive index lists it'
    $back = @(Invoke-StorageRestore -Entries $entries -Target $target -Roots $roots)
    Assert ($back[0].Ok -and [IO.File]::ReadAllText((Join-Path $s1 'acct\org\local_old.json')) -ceq $oldRecord -and (Test-Path (Join-Path $proj "$slug\$c1.jsonl")) -and (Test-Path (Join-Path $proj "$slug\$c1\tool-results\out.txt"))) "restore: $($back[0].Reason)"

    # a chat that another profile also holds: only this profile's record leaves, the transcript stays for the other
    $r = Invoke-ChatOps -Request (& $request @('local_shared') @()) -LockProbe $free
    Assert ($r.Archived[0].Ok -and -not (Test-Path (Join-Path $s1 'acct\org\local_shared.json'))) "shared: $($r.Archived[0].Reason)"
    Assert ((Test-Path (Join-Path $s2 'acct\org\local_shared.json')) -and (Test-Path (Join-Path $proj "$slug\$c4.jsonl"))) 'the other profile keeps its record and the transcript'

    # a merge move waits for its archive: when that fails, the child stays
    $moves = @(@{ ChatId = 'local_kid'; ParentId = 'local_new'; After = 'local_missing' })
    $kidBefore = [IO.File]::ReadAllText((Join-Path $s1 'acct\org\local_kid.json'))
    $r = Invoke-ChatOps -Request (& $request @('local_missing') $moves) -LockProbe $free
    Assert (-not $r.Archived[0].Ok -and -not $r.Moved[0].Ok -and [IO.File]::ReadAllText((Join-Path $s1 'acct\org\local_kid.json')) -ceq $kidBefore) 'no re-parent when the archive did not happen'
    $text = Get-ChatOpsResultText -Kind 'Merge' -Result $r -Titles @{ local_kid = 'Kid' }
    Assert ($text.Kind -eq 'warning' -and $text.Text -match 'Archived 0 of 1' -and $text.Text -match '"Kid":') "result text: $($text.Text)"

    # ---- Move over a copy in the target ---------------------------------------------------------------------------------------
    $src = Join-Path $tmp 'move\src\a\o'; $dst = New-Item -ItemType Directory -Path (Join-Path $tmp 'move\dst\b\p') -Force
    $record = { param($at, $title) '{"title":"' + $title + '","lastActivityAt":' + $at + ',"body":"' + $at + '"}' }
    Write-Text (Join-Path $src 'local_m.json') (& $record 2000 'T')
    Write-Text (Join-Path $dst 'local_m.json') (& $record 1000 'T')
    $session = [pscustomobject]@{ File = (Get-Item (Join-Path $src 'local_m.json')); Account = 'a'; Org = 'o'; Activity = 2000 }
    $chat = [pscustomobject]@{ Session = $session }
    function Get-CodeSessionStore { param($Target) return $dst }
    function Resolve-TransferMode { param($Source, $Target) return 'native' }
    function Test-HarnessImportBlocked { param($Target, $Mode) return $false }
    function Get-Harness { param($Name) return @{ Name = $Name } }
    function Get-HarnessDisplayName { param($Harness) return 'Claude' }
    function Test-ChatPullNeedsRestart { param($Profile, $Status) return $false }
    $to = [pscustomobject]@{ Harness = 'claude'; Name = 'B' }
    $r = Invoke-HarnessTransfer -Chat $chat -SourceHarness 'claude' -Target $to
    Assert ($r.Status -eq 'updated' -and -not $r.TargetNewer -and [IO.File]::ReadAllText((Join-Path $dst 'local_m.json')) -ceq (& $record 2000 'T')) 'an older target copy is overwritten'
    Write-Text (Join-Path $dst 'local_m.json') (& $record 3000 'T')
    $one = Invoke-ChatMoveOne -HarnessName 'claude' -Target $to -Chat $chat
    Assert ($one.Text -match 'newer copy of this chat, so it was kept' -and $one.Note -and [IO.File]::ReadAllText((Join-Path $dst 'local_m.json')) -ceq (& $record 3000 'T')) "a newer target copy stays and the result says so: $($one.Text)"
    $batch = Get-ChatBatchResult -Verb 'Moved' -Results @(@{ Title = 'A'; Result = $one }, @{ Title = 'B'; Result = @{ Kind = 'message'; Text = 'ok' } })
    Assert ($batch.Text -match '"A": the copy there is newer') "batch text: $($batch.Text)"

    # ---- the menu, the picker, the Delete key ----------------------------------------------------------------------------------
    function Get-Setting { param($Name) return $null }
    function Set-Setting { param($Name, $Value) }
    function Test-HarnessInstalled { param($Harness) return $true }
    function Test-SyncReady { return $false }
    function Get-SyncState { return @{} }
    function Get-HarnessTransferTargets { return @() }
    function Get-HarnessMoveTargets { param($Source) return @() }
    $chats = @([pscustomobject]@{ ChatId = 'p'; Title = 'Parent'; Cwd = 'D:\Proj'; Activity = 2; Updated = (Get-Date) }, [pscustomobject]@{ ChatId = 'q'; Title = 'Other'; Cwd = 'D:\Proj'; Activity = 1; Updated = (Get-Date) })
    $prof = [pscustomobject]@{ Harness = 'claude'; Id = 'Default'; Name = 'Default'; IsDefault = $true; Path = (Join-Path $tmp 'p1') }
    $h = [pscustomobject]@{ Name = 'claude'; Adapter = @{ Installed = $true; ListChats = { param($p) $chats }.GetNewClosure(); GetProfiles = { @($prof) }.GetNewClosure() } }
    $ctx = New-HarnessChatPanel -Harness $h -GetProfile { $prof }.GetNewClosure()
    $form = New-Object System.Windows.Forms.Form; $form.Controls.Add($ctx.Panel)
    [void]$ctx.List.Handle
    Update-ChatPanel -Ctx $ctx -Load
    $names = @($ctx.List.ContextMenuStrip.Items | ForEach-Object { $_.Text })
    foreach ($n in 'Set parent...', 'Make top level', 'Merge into the newer', 'Archive...') { Assert ($names -contains $n) "menu item $n" }
    Assert ($ctx.List.AllowDrop) 'rows can be dropped'
    # ---- the whole action: ask, close the running app, change in the background, open it again ----------------------------------
    $script:Log = @(); $script:Alive = $true; $script:Answer = 'Yes'; $script:Quits = $true
    function Get-ClaudeWorkingSessions { param($Profile, $ExcludeIds) return @() }
    function Get-RunningProfileMap { if ($script:Alive) { return @{ (Join-Path $tmp 'p1') = 4242 } }; return @{} }
    $script:ExpectedGracefulName = $null
    function Stop-ProcessGracefully { param($ProcessId, $ExpectedName) $script:ExpectedGracefulName = $ExpectedName; $script:Log += "quit $ProcessId"; if ($script:Quits) { $script:Alive = $false }; return 'graceful' }
    function Invoke-LaunchProfile { param($Target) $script:Log += 'launch'; $script:Alive = $true; return $true }
    function Show-Message { param($Text, $Caption, $Buttons, $Icon) $script:Log += 'ask'; return $script:Answer }
    function Show-InterruptedNotice { param($Profile, $QuitMode) }
    function Save-InterruptedSessions { param($Profile, $Sessions) }
    function Get-CodeSessionRoot { param($TargetProfile) return $s1 }
    function Get-StorageRootsFromConfig { param($Config) return $roots }
    function Get-StorageRunningIds { param($Roots) return @{} }
    function Get-StorageThisMachine { return 'm' }
    $kid = Join-Path $s1 'acct\org\local_kid.json'
    $parentOf = { (Get-Content $kid -Raw | ConvertFrom-Json).spawnedFrom.sessionId }
    $ctx.Views = @((New-Row 'local_new' '' 2000), (New-Row 'local_old' '' 1000), (New-Row 'local_kid' 'local_new' 1500))
    $views = $ctx.Views
    $wait = { $until = (Get-Date).AddSeconds(60); while ($ctx.Busy -and (Get-Date) -lt $until) { [System.Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 50 }; Assert (-not $ctx.Busy) 'the job ends' }
    $script:Answer = 'No'
    Start-ChatOpsAction -Ctx $ctx -Kind 'SetParent' -ChatIds @('local_kid') -ParentId 'local_old'
    Assert (($script:Log -join ';') -ceq 'ask' -and (& $parentOf) -eq 'local_new') "No changes nothing and closes nothing: $($script:Log -join ';')"
    $script:Answer = 'Yes'; $script:Log = @(); $script:Quits = $false
    Start-ChatOpsAction -Ctx $ctx -Kind 'SetParent' -ChatIds @('local_kid') -ParentId 'local_old'
    Assert (($script:Log -join ';') -ceq 'ask;quit 4242;ask' -and (& $parentOf) -eq 'local_new') "an app that does not quit: nothing changed: $($script:Log -join ';')"
    $script:Quits = $true; $script:Log = @()
    Start-ChatOpsAction -Ctx $ctx -Kind 'SetParent' -ChatIds @('local_kid') -ParentId 'local_old'
    & $wait
    Assert (($script:Log -join ';') -ceq 'ask;quit 4242;launch' -and (& $parentOf) -eq 'local_old') "close, change, open again: $($script:Log -join ';') / $($ctx.Status.Text)"
    Assert ($script:ExpectedGracefulName -ceq 'claude') 'chat operations graceful quit verifies the claude executable'
    # Apply of the staged tree: the pending moves go through the same job in one batch, each with its own parent
    $ctx.Views = $views; $script:Log = @(); $ctx.BaseViews = $views; $ctx.Pending = @{ local_kid = 'local_new' }
    Start-ChatOpsAction -Ctx $ctx -Kind 'SetParent' -Moves @(@{ ChatId = 'local_kid'; ParentId = 'local_new'; ParentTitle = 'T-local_new' })
    & $wait
    Assert (($script:Log -join ';') -ceq 'ask;quit 4242;launch' -and (& $parentOf) -eq 'local_new' -and $ctx.Pending.Count -eq 0) "applying the pending moves: $($script:Log -join ';') / $($ctx.Status.Text)"
    # archive through the background job (the same functions in a runspace of their own)
    $archiveAt = $target
    function Get-ChatOpsTarget { return $archiveAt }
    function Get-StorageTargetText { return 'test archive' }
    $ctx.Views = $views; $script:Log = @()
    Start-ChatOpsAction -Ctx $ctx -Kind 'Archive' -ChatIds @('local_old')
    & $wait
    Assert (-not (Test-Path (Join-Path $s1 'acct\org\local_old.json')) -and ($script:Log -join ';') -ceq 'ask;quit 4242;launch') "archive in the job: $($ctx.Status.Text)"
    Assert (@(Get-StorageArchiveIndex -Target $target | Where-Object { $_.title -eq 'local_old' }).Count -eq 1) 'the job wrote the archive index'
    Update-ChatPanel -Ctx $ctx -Load

    $script:Started = @()
    function Start-ChatOpsAction { param($Ctx, $Kind, [string[]]$ChatIds, $ParentId) $script:Started += '{0}:{1}' -f $Kind, (($ChatIds | Sort-Object) -join ',') }
    $ctx.List.Items[0].Selected = $true; $ctx.List.Items[1].Selected = $true
    $ctx.List.GetType().GetMethod('OnKeyDown', [Reflection.BindingFlags]'NonPublic,Instance').Invoke($ctx.List, [object[]]@([System.Windows.Forms.KeyEventArgs]::new([System.Windows.Forms.Keys]::Delete)))
    Assert (($script:Started -join ';') -ceq 'Archive:p,q') "Delete archives the selection: $($script:Started -join ';')"
    Assert (((Get-ChatDragIds -Ctx $ctx -Item $ctx.List.Items[0]) | Sort-Object) -join ',' -ceq 'p,q') 'dragging a selected row takes the selection'
    # a drop on the middle of a row of the list itself stages "put the dragged chat under it" (Ui.ChatStaging)
    $script:Started = @()
    function Set-ChatPendingParent { param($Ctx, [string[]]$ChatIds, $ParentId) $script:Started += 'Stage:{0}>{1}' -f ($ChatIds -join ','), $ParentId }
    Start-ChatDrag -Ctx $ctx -Item $ctx.List.Items[0]; $ctx.Drag.Ids = @('p')
    $at = $ctx.List.PointToScreen((New-Object System.Drawing.Point(($ctx.List.Items[1].Bounds.X + 40), ($ctx.List.Items[1].Bounds.Y + [int]($ctx.List.Items[1].Bounds.Height / 2)))))
    $under = [string]$ctx.List.Items[1].Tag.Chat.ChatId
    $drag = New-Object System.Windows.Forms.DragEventArgs((New-Object System.Windows.Forms.DataObject), 0, $at.X, $at.Y, [System.Windows.Forms.DragDropEffects]::Move, [System.Windows.Forms.DragDropEffects]::None)
    foreach ($m in 'OnDragOver', 'OnDragDrop') { [void]$ctx.List.GetType().GetMethod($m, [Reflection.BindingFlags]'NonPublic,Instance').Invoke($ctx.List, [object[]]@($drag.PSObject.BaseObject)) }
    [System.Windows.Forms.Application]::DoEvents()
    Assert ($under -eq 'q' -and $drag.Effect -eq 'Move' -and ($script:Started -join ';') -ceq 'Stage:p>q') "drop on a row: $under $($drag.Effect) $($script:Started -join ';')"
    Stop-ChatDrag -Ctx $ctx
    $dlg = New-ChatParentPicker -Candidates $ctx.Views -Count 1
    Assert ($dlg.Tag.List.Items.Count -eq 2 -and -not $dlg.Tag.Ok.Enabled) 'picker lists the chats'
    $dlg.Tag.Search.Text = 'oth'
    Assert ($dlg.Tag.List.Items.Count -eq 1 -and $dlg.Tag.List.Items[0].Tag -eq 'q') 'picker search'
    $dlg.Dispose(); $form.Dispose()

    'ChatOps tests passed'
} finally {
    if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue }
}
