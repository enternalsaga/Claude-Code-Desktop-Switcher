$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '_TestHelper.ps1')
$root = Split-Path $PSScriptRoot -Parent
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
$fromMain = Import-TestFunctions -Files @((Join-Path $root 'ClaudeSwitcher.ps1')) -Names @('Set-JsonTopLevelString', 'Remove-JsonTopLevelKeys')
# written to a file: the background job takes only functions that come from a script file, as they do in the app
$fromMainFile = Join-Path ([IO.Path]::GetTempPath()) ('chatmerge-main-' + [guid]::NewGuid().ToString('N') + '.ps1')
[IO.File]::WriteAllText($fromMainFile, $fromMain.ToString(), (New-Object Text.UTF8Encoding($true)))
. $fromMainFile
foreach ($f in 'Harness.SafeWrite', 'Harness.Core', 'Harness.Sqlite', 'Harness.Claude', 'Harness.Codex.Chats', 'Harness.Sync.Crypto', 'Harness.Sync.Config', 'Harness.Sync.Store', 'Storage.Scan', 'Storage.Inventory', 'Storage.Inventory.Antigravity',
    'Storage.DriveArchive', 'Storage.Guard', 'Storage.Archive', 'Storage.Harness', 'Storage.Compact', 'Storage.Summarize', 'Harness.ChatOps', 'Harness.ChatMerge', 'Ui.ChatStatus', 'Ui.Main', 'Ui.MainChats', 'Ui.ChatTree',
    'Ui.ChatTarget', 'Ui.ChatSelection', 'Ui.ChatRestart', 'Ui.MainChatActions', 'Ui.Storage', 'Ui.StorageActions', 'Ui.ChatOps', 'Ui.ChatStaging', 'Ui.ChatDrag', 'Ui.ChatMerge') { . (Join-Path $root "src\$f.ps1") }

# No real summary tool is ever started by this test: the call to it is replaced, here and in the background job.
function Invoke-StorageSummaryCli { param($Tool, $Prompt, $WorkDir, $TimeoutSec, $Progress) return "## Summary`nfake summary by $Tool" }
function Get-StorageAvailableSummaryTools { param($Installed) return @('claude') }

# Fake stores under %TEMP% only. No real profile is read, no app is stopped or started.
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('chatmerge-test-' + [guid]::NewGuid().ToString('N'))
$script:SwitcherHome = Join-Path $tmp 'switcherhome'   # the backups of the safe writes stay inside the fixture
$utf8 = New-Object Text.UTF8Encoding($false)
function Write-Text($path, $text) { New-Item -ItemType Directory -Path (Split-Path $path) -Force | Out-Null; [IO.File]::WriteAllText($path, $text, $utf8) }
# a message line the way Claude Code writes it: parentUuid first
function New-Line($uuid, $parent, $session, $type, $content, $extra) {
    $p = $(if ($parent) { '"' + $parent + '"' } else { 'null' })
    return '{"parentUuid":' + $p + ',"isSidechain":false,"type":"' + $type + '","message":{"role":"' + $type + '","content":' + $content + '},"uuid":"' + $uuid + '","timestamp":"2026-10-01T08:00:00.000Z","sessionId":"' + $session + '","version":"9.9"' + $extra + '}'
}
$use = { param($id) '[{"type":"tool_use","id":"' + $id + '","name":"Read","input":{}}]' }
$res = { param($id) '[{"type":"tool_result","tool_use_id":"' + $id + '","content":"ok"}]' }

try {
    $proj = Join-Path $tmp 'claude\projects'; $slug = ConvertTo-ClaudeProjectSlug 'C:\work\alpha'
    $store = Join-Path $tmp 'p1\claude-code-sessions'
    $roots = @{ ClaudeProjects = $proj; CodexHomes = @(); AgyDirs = @(); ClaudeProfiles = @(@{ Id = 'Default'; Name = 'Default'; SessionRoot = $store; DataDir = (Join-Path $tmp 'p1'); IsDefault = $true }) }
    $profileInfo = @{ Id = 'Default'; Name = 'Default'; SessionRoot = $store }
    $free = { param($p) $false }
    $add = {
        param($id, $cli, $activity, $title, $lines, $more)
        Write-Text (Join-Path $store "acct\org\$id.json") ('{"sessionId":"' + $id + '","cliSessionId":"' + $cli + '","title":"' + $title + '","cwd":"C:\\work\\alpha","createdAt":1,"lastActivityAt":' + $activity + ',"model":"m"' + $more + '}')
        Write-Text (Join-Path $proj "$slug\$cli.jsonl") (($lines -join "`n") + "`n")
    }
    $a = 'aaaaaaaa-0000-4000-8000-00000000000a'; $b = 'aaaaaaaa-0000-4000-8000-00000000000b'
    # chat A (older): a question, a tool call with its result, an answer, and a tool call that never got its result
    $linesA = @(
        ('{"type":"custom-title","customTitle":"A","sessionId":"' + $a + '"}'),
        (New-Line 'a1' '' $a 'user' '"first question"'),
        (New-Line 'a2' 'a1' $a 'assistant' (& $use 't1')),
        (New-Line 'a3' 'a2' $a 'user' (& $res 't1')),
        (New-Line 'a4' 'a3' $a 'assistant' '[{"type":"text","text":"answer A"}]'),
        (New-Line 'a5' 'a4' $a 'assistant' (& $use 't-cut')),
        ('{"type":"last-prompt","lastPrompt":"x","leafUuid":"a5","sessionId":"' + $a + '"}'))
    # chat B (newer): compacted once (what came before is not loaded), then it shares a line with A (a fork does)
    $linesB = @(
        (New-Line 'b0' '' $b 'user' '"before the compaction"'),
        ('{"parentUuid":null,"logicalParentUuid":"b0","isSidechain":false,"type":"system","subtype":"compact_boundary","uuid":"bx","sessionId":"' + $b + '"}'),
        (New-Line 'b1' 'bx' $b 'user' '"summary of B so far"'),
        (New-Line 'a4' 'b1' $b 'assistant' '[{"type":"text","text":"answer A"}]'),
        (New-Line 'b2' 'a4' $b 'user' '"second question"'),
        (New-Line 'side' '' $b 'user' '"sub-agent"').Replace('"isSidechain":false', '"isSidechain":true'),
        (New-Line 'b3' 'b2' $b 'assistant' '[{"type":"text","text":"answer B"}]'))

    Write-Text (Join-Path $tmp 'a.jsonl') ($linesA -join "`n"); Write-Text (Join-Path $tmp 'b.jsonl') ($linesB -join "`n")
    $joined = @(Join-ChatTranscripts -SessionId 'new' -Chats @(@(Read-ChatMessages -Path (Join-Path $tmp 'a.jsonl')), @(Read-ChatMessages -Path (Join-Path $tmp 'b.jsonl'))))
    $parsed = @($joined | ForEach-Object { $_ | ConvertFrom-Json })
    Assert ((($parsed | ForEach-Object { $_.uuid }) -join ',') -ceq 'a1,a2,a3,a4,b1,b2,b3') "order, no unpaired tool call, nothing from before the compaction, no side chain, no repeat: $(($parsed | ForEach-Object { $_.uuid }) -join ',')"
    Assert ((($parsed | ForEach-Object { [string]$_.parentUuid }) -join ',') -ceq ',a1,a2,a3,a4,b1,b2') "one chain: $(($parsed | ForEach-Object { [string]$_.parentUuid }) -join ',')"
    Assert (-not @($parsed | Where-Object { $_.sessionId -ne 'new' }).Count) 'every line has the new session id'
    Assert ($joined[1] -ceq (New-Line 'a2' 'a1' 'new' 'assistant' (& $use 't1'))) 'a copied line changes only its session id and parent'
    Assert (-not @(Test-ChatTranscript -Lines $joined -SessionId 'new').Count) 'the checker passes it'
    Assert ((Test-ChatTranscript -Lines @((New-Line 'x' 'nope' 'new' 'user' '"q"')) -SessionId 'new') -contains 'a parent does not resolve') 'checker: parent'
    Assert ((Test-ChatTranscript -Lines @((New-Line 'x' '' 'new' 'user' '"q"'), (New-Line 'x' '' 'new' 'user' '"q"')) -SessionId 'new') -contains 'a uuid is used twice') 'checker: ids'
    Assert ((Test-ChatTranscript -Lines @((New-Line 'x' '' 'new' 'user' '"q"'), (New-Line 'y' '' 'new' 'user' '"q"')) -SessionId 'new') -contains '2 roots') 'checker: roots'
    Assert ((Test-ChatTranscript -Lines @((New-Line 'x' '' 'new' 'assistant' (& $use 'z'))) -SessionId 'new') -contains 'a tool call has no result') 'checker: pairs'

    # ---- the plan --------------------------------------------------------------------------------------------------------------
    $row = { param($id, $parent, $at) [pscustomobject]@{ Title = "T-$id"; When = 'w'; Folder = 'f'; Chat = [pscustomobject]@{ ChatId = $id; SpawnedFrom = $parent; Activity = $at; Updated = (Get-Date) } } }
    $rows = @((& $row 'top' '' 1), (& $row 'local_b' 'local_a' 30), (& $row 'local_a' 'top' 20), (& $row 'kid' 'local_a' 5))
    $plan = Get-ChatContentMergePlan -Rows $rows -ChatIds @('local_b', 'local_a')
    Assert (($plan.ChatIds -join ',') -ceq 'local_a,local_b' -and $plan.Title -eq 'T-local_b (merged)' -and $plan.ParentId -eq 'top') 'oldest first, name of the newest, hung where they were'
    Assert ($plan.Children.Count -eq 1 -and $plan.Children[0].ChatId -eq 'kid' -and $plan.Children[0].Parent -eq 'local_a') 'their child sessions follow'

    # ---- append on a fake store ------------------------------------------------------------------------------------------------
    & $add 'local_a' $a 1000 'Older' $linesA ''
    & $add 'local_b' $b 2000 'Newer' $linesB ',"turnOpenAt":5,"lastTurnEdgeAt":9,"priorCliSessionIds":["z"],"spawnedFrom":{"sessionId":"local_a"}'
    & $add 'local_kid' 'aaaaaaaa-0000-4000-8000-00000000000c' 500 'Kid' @((New-Line 'k1' '' 'aaaaaaaa-0000-4000-8000-00000000000c' 'user' '"k"')) ',"spawnedFrom":{"sessionId":"local_a"}'
    $target = @{ Kind = 'local'; Path = (Join-Path $tmp 'archive'); PathMap = @{} }
    $request = { param($mode) @{ Roots = $roots; Profile = $profileInfo; ChatIds = @('local_a', 'local_b'); Mode = $mode; Title = 'Newer (merged)'; ParentId = ''; Children = @(@{ ChatId = 'local_kid'; Parent = 'local_a' }); Target = $target; MachineId = 'm'; Running = @{}; Summaries = @() } }

    $req = & $request 'append'; $req.Running = @{ claude = @('Default') }
    $why = ''; try { [void](Invoke-ChatContentMerge -Request $req -LockProbe $free) } catch { $why = $_.Exception.Message }
    Assert ($why -match 'nothing was merged' -and @(Get-ChildItem (Join-Path $store 'acct\org')).Count -eq 3 -and -not (Test-Path $target.Path)) "a chat that cannot be archived stops the whole merge: $why"

    $r = Invoke-ChatContentMerge -Request (& $request 'append') -LockProbe $free
    $record = Get-Content (Join-Path $store "acct\org\$($r.NewId).json") -Raw | ConvertFrom-Json
    Assert ($record.sessionId -eq $r.NewId -and $record.cliSessionId -eq $r.SessionId -and $record.title -ceq 'Newer (merged)' -and $record.model -eq 'm' -and $record.isArchived -eq $false) 'the new record comes from the newest chat'
    foreach ($k in 'turnOpenAt', 'lastTurnEdgeAt', 'priorCliSessionIds', 'spawnedFrom') { Assert (-not $record.PSObject.Properties[$k]) "no $k carried over" }
    $written = @(Get-Content (Join-Path $proj "$slug\$($r.SessionId).jsonl") | Where-Object { $_ })
    Assert ($written.Count -eq 8 -and -not @(Test-ChatTranscript -Lines $written -SessionId $r.SessionId).Count) "the merged transcript passes the check: $($written.Count)"
    Assert (@($r.Archived | Where-Object { $_.Ok }).Count -eq 2 -and -not (Test-Path (Join-Path $store 'acct\org\local_a.json')) -and -not (Test-Path (Join-Path $proj "$slug\$b.jsonl"))) 'the originals are archived'
    Assert (@(Get-StorageArchiveIndex -Target $target).Count -eq 2) 'both are in the Storage archive'
    Assert ((Get-Content (Join-Path $store 'acct\org\local_kid.json') -Raw | ConvertFrom-Json).spawnedFrom.sessionId -eq $r.NewId) 'the child session hangs under the merged chat'

    # ---- the summary way, with the summarizer injected -------------------------------------------------------------------------
    Remove-Item (Join-Path $store 'acct\org\*') -Force
    & $add 'local_a' $a 1759300000000 'Older' $linesA ''
    & $add 'local_b' $b 1759400000000 'Newer' $linesB ''
    $req = & $request 'summary'; $req.Children = @()
    $seen = New-Object Collections.Generic.List[string]
    $req.Summaries = @(Invoke-ChatSummaries -Request $req -Available @('claude') -Runner { param($Tool, $Prompt) $seen.Add($Prompt); "## Summary`nS$($seen.Count)" }.GetNewClosure())
    Assert ($seen.Count -eq 2 -and $req.Summaries.Count -eq 2 -and $req.Summaries[0].Title -eq 'Older' -and $req.Summaries[0].Text -ceq "## Summary`nS1" -and $req.Summaries[0].Date -match '^2025-') "one summary per chat, oldest first: $($req.Summaries[0].Text)"
    $r = Invoke-ChatContentMerge -Request $req -LockProbe $free
    $written = @(Get-Content (Join-Path $proj "$slug\$($r.SessionId).jsonl") | Where-Object { $_ })
    $first = $written[0] | ConvertFrom-Json
    Assert ($written.Count -eq 2 -and $first.type -eq 'user' -and -not $first.parentUuid -and $first.version -eq '9.9' -and $first.message.content.StartsWith("Context from earlier sessions:`n`n## Older (") -and $first.message.content -match 'S2') "a new chat that holds only the opening message: $($first.message.content)"
    Assert (@($r.Archived | Where-Object { $_.Ok }).Count -eq 2) 'the originals are archived'

    # ---- sidecar folders: the merged chat carries the sources' subagents and tool results -----------------------------------
    Remove-Item (Join-Path $store 'acct\org\*') -Force
    & $add 'local_a' $a 1759300000000 'Older' $linesA ''
    & $add 'local_b' $b 1759400000000 'Newer' $linesB ''
    Write-Text (Join-Path $proj "$slug\$a\subagents\agent-1.jsonl") 'sub of A'
    Write-Text (Join-Path $proj "$slug\$a\tool-results\x.txt") 'result X'
    Write-Text (Join-Path $proj "$slug\$b\subagents\agent-1.jsonl") 'sub of B'
    Write-Text (Join-Path $proj "$slug\$b\tool-results\y.txt") 'result Y'
    $req = & $request 'append'; $req.Children = @()
    $r = Invoke-ChatContentMerge -Request $req -LockProbe $free
    $nd = Join-Path $proj "$slug\$($r.SessionId)"
    # merge carries sidecars: both sources' files are in the new <session>\ folder with their relative paths
    Assert ((Test-Path (Join-Path $nd 'tool-results\x.txt')) -and (Test-Path (Join-Path $nd 'tool-results\y.txt')) -and ([IO.File]::ReadAllText((Join-Path $nd 'subagents\agent-1.jsonl')) -eq 'sub of A')) 'the sources sidecar files are in the new chat folder'
    # sidecar clash: the same relative name in both sources: both kept, the later one prefixed with its first 8 session-id characters
    Assert (([IO.File]::ReadAllText((Join-Path $nd "subagents\$($b.Substring(0, 8))-agent-1.jsonl")) -eq 'sub of B')) 'a clashing sidecar file is kept under a prefixed name'
    Assert ($r.Sidecar.Copied -eq 4 -and $r.Sidecar.Renamed -eq 1 -and $r.SidecarNote -like '*still point at the original chats*') "sidecar result: $($r.Sidecar | ConvertTo-Json -Compress)"
    Assert (-not @(Get-ChildItem -LiteralPath (Join-Path $proj $slug) -Recurse -Force | Where-Object { $_.Name -like '*.tmp-*' }).Count) 'merge left temp files'

    # merge failure leaves nothing: the record write fails after the transcript and the sidecars, so nothing new stays and nothing is archived
    Remove-Item (Join-Path $store 'acct\org\*') -Force
    Remove-Item (Join-Path $proj "$slug\*") -Recurse -Force
    & $add 'local_a' $a 1759300000000 'Older' $linesA ''
    & $add 'local_b' $b 1759400000000 'Newer' $linesB ''
    Write-Text (Join-Path $proj "$slug\$a\tool-results\x.txt") 'result X'
    $beforeProj = @(Get-ChildItem -LiteralPath (Join-Path $proj $slug) -Recurse -Force | ForEach-Object FullName | Sort-Object)
    $beforeStore = @(Get-ChildItem -LiteralPath (Join-Path $store 'acct\org') -Force | ForEach-Object Name | Sort-Object)
    $beforeArchived = @(Get-StorageArchiveIndex -Target $target).Count
    $realWrite = (Get-Command Write-FileSafe).ScriptBlock
    function Write-FileSafe {
        param([string]$Path, [string]$Text, [byte[]]$Bytes, [string]$FromFile, $Txn, [string]$Op, [scriptblock]$Verify)
        if ($Path -like '*\local_*.json') { $PSBoundParameters['Verify'] = { $false } }
        & $realWrite @PSBoundParameters
    }
    $emsg = ''; try { [void](Invoke-ChatContentMerge -Request $req -LockProbe $free) } catch { $emsg = $_.Exception.Message }
    Set-Item -Path Function:\Write-FileSafe -Value $realWrite
    Assert ($emsg -like 'write-verify-failed:*') "the record failure is passed on: $emsg"
    Assert ((@(Get-ChildItem -LiteralPath (Join-Path $proj $slug) -Recurse -Force | ForEach-Object FullName | Sort-Object) -join '|') -eq ($beforeProj -join '|')) 'a failed merge left a transcript or a sidecar folder behind'
    Assert ((@(Get-ChildItem -LiteralPath (Join-Path $store 'acct\org') -Force | ForEach-Object Name | Sort-Object) -join '|') -eq ($beforeStore -join '|') -and @(Get-StorageArchiveIndex -Target $target).Count -eq $beforeArchived) 'a failed merge archived or left a record'

    # ---- the whole action from the window: summarize with the app open, then close, write, open again ---------------------------
    $script:Log = @(); $script:Alive = $true; $script:Mode = 'summary'
    function Get-Setting { param($Name) return $null }
    function Set-Setting { param($Name, $Value) }
    function Write-HarnessLog { param($Message) $script:Log += "log $Message" }
    function Get-HarnessDisplayName { param($Harness) $Harness.Name }
    function Test-HarnessInstalled { param($Harness) return $true }
    function Test-SyncReady { return $false }
    function Get-SyncState { return @{} }
    function Get-HarnessTransferTargets { return @() }
    function Get-HarnessMoveTargets { param($Source) return @() }
    function Get-ClaudeWorkingSessions { param($Profile, $ExcludeIds) return @() }
    function Get-RunningProfileMap { if ($script:Alive) { return @{ (Join-Path $tmp 'p1') = 7 } }; return @{} }
    function Stop-ProcessGracefully { param($ProcessId) $script:Log += 'quit'; $script:Alive = $false; return 'graceful' }
    function Invoke-LaunchProfile { param($Target) $script:Log += 'launch'; $script:Alive = $true; return $true }
    function Show-Message { param($Text, $Caption, $Buttons, $Icon) $script:Log += "box $Text"; return 'OK' }
    function Show-InterruptedNotice { param($Profile, $QuitMode) }
    function Save-InterruptedSessions { param($Profile, $Sessions) }
    function Get-CodeSessionRoot { param($TargetProfile) return $store }
    function Get-StorageRootsFromConfig { param($Config) return $roots }
    function Get-StorageRunningIds { param($Roots) return @{} }
    function Get-StorageThisMachine { return 'm' }
    $archiveAt = $target
    function Get-ChatOpsTarget { return $archiveAt }
    function Show-ChatMergeDialog { param($Rows, $ProfileName, $Running, $CanSummarize) $script:Log += "dialog $Running"; return $script:Mode }
    $prof = [pscustomobject]@{ Harness = 'claude'; Id = 'Default'; Name = 'Default'; IsDefault = $true; Path = (Join-Path $tmp 'p1') }
    $h = [pscustomobject]@{ Name = 'claude'; Adapter = @{ Installed = $true; ListChats = { param($p) @() }; GetProfiles = { @($prof) }.GetNewClosure() } }
    $ctx = New-HarnessChatPanel -Harness $h -GetProfile { $prof }.GetNewClosure()
    $form = New-Object System.Windows.Forms.Form; $form.Controls.Add($ctx.Panel); [void]$ctx.List.Handle
    Update-ChatPanel -Ctx $ctx -Load
    Assert (@($ctx.List.ContextMenuStrip.Items | ForEach-Object { $_.Text }) -contains 'Merge content...') 'menu item'
    $wait = { $until = (Get-Date).AddSeconds(90); while ($ctx.Busy -and (Get-Date) -lt $until) { [System.Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 50 }; Assert (-not $ctx.Busy) 'the job ends' }
    foreach ($mode in 'summary', 'append') {
        Remove-Item (Join-Path $store 'acct\org\*') -Force
        & $add 'local_a' $a 1759300000000 'Older' $linesA ''
        & $add 'local_b' $b 1759400000000 'Newer' $linesB ''
        $script:Mode = $mode; $script:Log = @()
        $ctx.Views = @((& $row 'local_a' '' 1759300000000), (& $row 'local_b' '' 1759400000000))
        Start-ChatContentMerge -Ctx $ctx -ChatIds @('local_a', 'local_b')
        & $wait
        $left = @(Get-ChildItem (Join-Path $store 'acct\org'))
        Assert (($script:Log -join ';') -ceq 'dialog True;quit;launch' -and $left.Count -eq 1 -and (Get-Content $left[0].FullName -Raw) -match '\(merged\)') "$mode through the window: $($script:Log -join ';') / $($ctx.Status.Text)"
    }
    $dlg = New-ChatMergeDialog -Rows $ctx.Views -ProfileName 'Default' -Running $true -CanSummarize $false
    Assert ($dlg.Tag.Append.Checked -and -not $dlg.Tag.Summary.Enabled) 'without a summary tool only Append is offered'
    $dlg.Dispose(); $form.Dispose()

    # merge unchanged: the optional parameters added for the rebuild do not change what a merge gets (only lastActivityAt is "now")
    $src = '{"sessionId":"local_old","cliSessionId":"old","title":"T","cwd":"C:\\w","createdAt":5,"lastActivityAt":7,"previousTitles":["a"],"isArchived":true,"model":"m"}'
    $made = New-ChatMergedRecord -Json $src -ChatId 'local_new' -SessionId 'new' -Title 'N'
    Assert (($made -replace '"lastActivityAt":\d+', '"lastActivityAt":NOW') -ceq '{"sessionId":"local_new","cliSessionId":"new","title":"N","cwd":"C:\\w","createdAt":5,"model":"m","isArchived":false,"lastActivityAt":NOW}') "New-ChatMergedRecord without the new parameters gives the same text as before: $made"
    'ChatMerge tests passed'
} finally {
    if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue }
    Remove-Item -LiteralPath $fromMainFile -Force -ErrorAction SilentlyContinue
}
