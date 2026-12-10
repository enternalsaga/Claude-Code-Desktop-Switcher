$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '_TestHelper.ps1')
$root = Split-Path $PSScriptRoot -Parent
. (Import-TestFunctions -Files @((Join-Path $root 'ClaudeSwitcher.ps1')) -Names @('Set-JsonTopLevelString', 'Remove-JsonTopLevelKeys', 'Read-ChatHead'))
. (Join-Path $root 'src\Harness.Core.ps1')
. (Join-Path $root 'src\Harness.Sqlite.ps1')
. (Join-Path $root 'src\Harness.ProfileGuard.ps1')
. (Join-Path $root 'src\Harness.SafeWrite.ps1')
. (Join-Path $root 'src\Harness.ChatOps.ps1')
. (Join-Path $root 'src\Harness.ChatMerge.ps1')
. (Join-Path $root 'src\Harness.Codex.Chats.ps1')
. (Join-Path $root 'src\Harness.ChatRebuild.ps1')
. (Join-Path $root 'src\Harness.ChatRebuild.Find.ps1')

# Temp homes and stubs only. Nothing here reads the real ~\.claude, .codex or a real profile, and no app-server is started.
$tmp = New-TestTempDir
$script:SwitcherHome = Join-Path $tmp 'switcher-home'
$script:Calls = New-Object Collections.Generic.List[string]
function Item($id, $reason, $fixable = $true, $harness = 'claude') { @{ Harness = $harness; ProfileId = 'Default'; Id = $id; Path = "C:\fake\$id"; Reason = $reason; Fixable = $fixable } }
$idle = { param($h, $p) @{ Idle = $true; Pids = @(); Reason = '' } }
$running = { param($h, $p) @{ Idle = $false; Pids = @(4242); Reason = 'running' } }
$unknown = { param($h, $p) @{ Idle = $false; Pids = @(); Reason = 'cannot-check' } }
$prof = [pscustomobject]@{ Harness = 'claude'; Id = 'Default'; Name = 'Default'; Path = (Join-Path $tmp 'p1'); IsDefault = $true }
try {
    # the harness paths are stubs here: they record what they were given
    function Repair-ClaudeMissingChats { param($Profile, $Items, [switch]$WhatIf, $Roots) $script:Calls.Add("claude:" + (@($Items | ForEach-Object { $_.Id }) -join ',') + ":" + $WhatIf.IsPresent); return @{ Refused = ''; Results = @($Items | ForEach-Object { @{ Id = $_.Id; Path = $_.Path; Action = 'recreate-record'; Status = $(if ($WhatIf) { 'would-do' } else { 'done' }); Reason = ''; NewChatId = 'local_new' } }) } }
    function Repair-CodexMissingThreads { param($Profile, $Items, [switch]$WhatIf, $Register) $script:Calls.Add("codex:" + (@($Items | ForEach-Object { $_.Id }) -join ',') + ":" + $WhatIf.IsPresent); return @{ Refused = ''; Results = @($Items | ForEach-Object { @{ Id = $_.Id; Path = $_.Path; Action = 'register-thread'; Status = 'done'; Reason = ''; NewChatId = $null } }) } }

    # ---------------------------------------------------------------- Task 1: the entry point
    $script:Calls.Clear()
    $r = Repair-MissingChats -Harness claude -Profile $prof -Items @((Item 'a' 'no-record'), (Item 'b' 'no-record')) -IdleCheck $running
    Assert ($r.Ok -eq $false -and $r.Refused -eq 'profile-running' -and $script:Calls.Count -eq 0) "refused while running: the whole call, nothing written ($($r | ConvertTo-Json -Compress -Depth 4))"
    Assert (@($r.Results).Count -eq 2 -and @($r.Results | Where-Object { $_.Status -ne 'skipped' -or $_.Reason -ne 'profile-running' }).Count -eq 0) 'refused while running: every item is skipped with that reason'
    $script:Calls.Clear()
    $r = Repair-MissingChats -Harness claude -Profile $prof -Items @((Item 'a' 'no-record')) -IdleCheck $running -WhatIf
    Assert ($r.Refused -eq 'profile-running' -and $r.Ok -eq $false -and $script:Calls.Count -eq 0) 'refused while running: -WhatIf still reports the refusal'
    $r = Repair-MissingChats -Harness claude -Profile $prof -Items @((Item 'a' 'no-record')) -IdleCheck $unknown
    Assert ($r.Refused -eq 'profile-running' -and $script:Calls.Count -eq 0) 'cannot-check counts as running'
    $r = Repair-MissingChats -Harness claude -Profile $prof -Items @((Item 'a' 'no-record')) -IdleCheck { param($h, $p) throw 'process list unreadable' }
    Assert ($r.Refused -eq 'profile-running' -and $r.Ok -eq $false -and $script:Calls.Count -eq 0) 'an idle check that throws is a refusal, not an exception'

    # items the diagnosis could not fix, or that this code does not know, are skipped and keep their reason
    $script:Calls.Clear()
    $r = Repair-MissingChats -Harness claude -Profile $prof -Items @((Item 'n1' 'no-record' $false), (Item 'n2' 'something-new' $true), (Item 'n3' 'provider-mismatch' $true), (Item 'ok1' 'no-record')) -IdleCheck $idle
    $by = @{}; foreach ($x in $r.Results) { $by[[string]$x.Id] = $x }
    Assert ($by['n1'].Status -eq 'skipped' -and $by['n1'].Reason -eq 'no-record' -and $by['n1'].Action -eq 'none') 'not fixable skipped: the reason is kept'
    Assert ($by['n2'].Status -eq 'skipped' -and $by['n2'].Reason -eq 'something-new') 'unknown reason skipped, reason kept'
    Assert ($by['n3'].Status -eq 'skipped' -and $by['n3'].Reason -eq 'provider-mismatch') 'a reason of the other harness is not fixed here'
    Assert ($script:Calls.Count -eq 1 -and $script:Calls[0] -eq 'claude:ok1:False' -and $by['ok1'].Status -eq 'done' -and $by['ok1'].NewChatId -eq 'local_new' -and $r.Ok -eq $true -and $r.Refused -eq '') "only the fixable item reaches the Claude path ($($script:Calls -join ';'))"
    Assert (@($r.Results | ForEach-Object { $_.Id }) -join ',' -eq 'n1,n2,n3,ok1') 'results keep the order of the items'

    $script:Calls.Clear()
    $r = Repair-MissingChats -Harness codex -Profile $prof -Items @((Item 'x1' 'no-thread-row' $true 'codex'), (Item 'x2' 'not-in-session-index' $true 'codex'), (Item 'x3' 'no-record' $true 'codex')) -IdleCheck $idle -WhatIf
    Assert ($script:Calls.Count -eq 1 -and $script:Calls[0] -eq 'codex:x1,x2:True' -and (@($r.Results | Where-Object { $_.Id -eq 'x3' })[0].Status -eq 'skipped')) "codex reasons go to the Codex path, -WhatIf is passed on ($($script:Calls -join ';'))"

    # a harness path that reports the account folder is missing: the call is refused as a whole
    function Repair-ClaudeMissingChats { param($Profile, $Items, [switch]$WhatIf, $Roots) return @{ Refused = 'no-account-folder'; Results = @($Items | ForEach-Object { @{ Id = $_.Id; Path = $_.Path; Action = 'none'; Status = 'skipped'; Reason = 'no-account-folder'; NewChatId = $null } }) } }
    $r = Repair-MissingChats -Harness claude -Profile $prof -Items @((Item 'a' 'no-record')) -IdleCheck $idle
    Assert ($r.Ok -eq $false -and $r.Refused -eq 'no-account-folder') 'no-account-folder from the harness path is passed on'

    # unknown harness
    $r = Repair-MissingChats -Harness 'nonsense' -Profile $prof -Items @((Item 'a' 'no-record')) -IdleCheck $idle
    Assert ($r.Ok -eq $false -and $r.Refused -eq '' -and $r.Results[0].Status -eq 'skipped' -and $r.Results[0].Reason -eq 'unsupported-harness') 'unknown harness: Ok false, no refusal, every item skipped'

    # never throws
    function Repair-ClaudeMissingChats { param($Profile, $Items, [switch]$WhatIf, $Roots) throw 'disk exploded' }
    $threw = $null; $r = $null; try { $r = Repair-MissingChats -Harness claude -Profile $prof -Items @((Item 'a' 'no-record'), (Item 'b' 'no-record' $false)) -IdleCheck $idle } catch { $threw = $_.Exception.Message }
    Assert (-not $threw -and $r.Ok -eq $false) "never throws: a harness path that throws gives Ok false ($threw)"
    $by = @{}; foreach ($x in $r.Results) { $by[[string]$x.Id] = $x }
    Assert ($by['a'].Status -eq 'failed' -and $by['a'].Reason -like '*disk exploded*' -and $by['b'].Status -eq 'skipped') 'the fixable item is failed with the error, the other stays skipped'
    $threw = $null; try { $null = Repair-MissingChats -Harness claude -Profile $null -Items $null -IdleCheck $idle; $null = Repair-MissingChats -Harness claude -Profile $prof -Items @($null, 'text', @{}) -IdleCheck $idle } catch { $threw = $_.Exception.Message }
    Assert (-not $threw) "never throws: null profile, null items, items of odd shapes ($threw)"
    $r = Repair-MissingChats -Harness claude -Profile $prof -Items @() -IdleCheck $idle
    Assert ($r.Ok -eq $true -and @($r.Results).Count -eq 0) 'no items: Ok, nothing to do'

    # ---------------------------------------------------------------- Task 2: Claude, recreate the record of a transcript that is on disk only
    $fx = Join-Path $PSScriptRoot 'fixtures\rebuild'
    Remove-Item Function:\Repair-ClaudeMissingChats -ErrorAction SilentlyContinue
    . (Join-Path $root 'src\Harness.ChatRebuild.ps1')   # the real Claude path replaces the stub of the tests above
    $slug = 'C--work-alpha'; $claudeHome = Join-Path $tmp 'claude'; $projects = Join-Path $claudeHome 'projects\C--work-alpha'
    $storeDir = Join-Path $tmp 'p1\claude-code-sessions\acct\org'; $otherStore = Join-Path $tmp 'p2\claude-code-sessions\acct2\org2'
    $script:StoreFolder = $storeDir
    function Get-CodeSessionStore { param($Target) if ($script:StoreFolder) { return (Get-Item -LiteralPath $script:StoreFolder) } else { return $null } }
    $utf8 = New-Object Text.UTF8Encoding($false)
    function New-Template($path, $cwd, $extra = '"model":"m"', $at = 1700000001000) {
        New-Item -ItemType Directory -Path (Split-Path $path) -Force | Out-Null
        $cwdJson = ($cwd -replace '\\', '\\')
        [IO.File]::WriteAllText($path, ('{"recordKind":"code","sessionId":"local_tpl","cliSessionId":"tpl-cli","cwd":"' + $cwdJson + '","originCwd":"' + $cwdJson + '","gitAnchors":{"x":1},"folderPlace":"p","shellFolders":["c"],"writtenBranches":["a"],"workedBranches":["b"],"sessionPermissionUpdates":[],"alwaysAllowedReasons":[],"createdAt":1700000000000,"lastActivityAt":' + $at + ',' + $extra + ',"effort":"high","isArchived":true,"title":"Template","titleSource":"user","previousTitles":["Old"],"priorCliSessionIds":["gone"],"permissionMode":"default"}'), $utf8)
    }
    function New-Orphan($fixture) { $id = [guid]::NewGuid().ToString(); New-Item -ItemType Directory -Path $projects -Force | Out-Null; $f = Join-Path $projects "$id.jsonl"; Copy-Item (Join-Path $fx $fixture) $f; (Get-Item $f).LastWriteTimeUtc = [datetime]::SpecifyKind([datetime]'2026-12-05T10:00:00', 'Utc'); return @{ Id = $id; Path = $f } }
    function Claude-Item($o, $reason = 'no-record') { @{ Harness = 'claude'; ProfileId = 'Default'; Id = $o.Id; Path = $o.Path; Reason = $reason; Fixable = $true } }
    function Get-Records($dir) { @(Get-ChildItem -LiteralPath $dir -Filter 'local_*.json' -File) }
    function Read-Rec($path) { Get-Content -LiteralPath $path -Raw -Encoding UTF8 | ConvertFrom-Json }
    $roots = @((Join-Path $tmp 'p1\claude-code-sessions'), (Join-Path $tmp 'p2\claude-code-sessions'))
    New-Template (Join-Path $storeDir 'local_tpl.json') 'C:\work\alpha'

    # the transcript facts
    $o = New-Orphan 'claude-orphan.jsonl'
    $facts = Get-ClaudeTranscriptFacts -Path $o.Path
    Assert ($facts.Id -eq $o.Id -and $facts.Cwd -eq 'C:\work\alpha' -and $facts.Title -eq 'Final custom title' -and $facts.CreatedAt -eq ([DateTimeOffset]::Parse('2026-12-01T08:00:00Z').ToUnixTimeMilliseconds())) "Get-ClaudeTranscriptFacts: id, cwd of the first line that has one, the last custom-title, createdAt in ms ($($facts | ConvertTo-Json -Compress))"

    # recreates record
    $before = (Get-FileHash -LiteralPath $o.Path).Hash
    $r = Repair-ClaudeMissingChats -Profile $prof -Items @((Claude-Item $o)) -Roots $roots -ClaudeHome $claudeHome
    $x = $r.Results[0]
    Assert ($r.Refused -eq '' -and $x.Status -eq 'done' -and $x.Action -eq 'recreate-record' -and $x.NewChatId -like 'local_*') "recreates record: $($r | ConvertTo-Json -Compress -Depth 4)"
    $rec = Read-Rec (Join-Path $storeDir ($x.NewChatId + '.json'))
    Assert ($rec.cliSessionId -eq $o.Id -and $rec.sessionId -eq $x.NewChatId -and $rec.cwd -eq 'C:\work\alpha' -and $rec.originCwd -eq 'C:\work\alpha' -and $rec.title -eq 'Final custom title' -and $rec.isArchived -eq $false) 'the record: cliSessionId, new sessionId, cwd and originCwd, title, not archived'
    Assert ($rec.createdAt -eq [DateTimeOffset]::Parse('2026-12-01T08:00:00Z').ToUnixTimeMilliseconds() -and $rec.lastActivityAt -eq [DateTimeOffset]::Parse('2026-12-05T10:00:00Z').ToUnixTimeMilliseconds()) 'createdAt = the first line, lastActivityAt = the transcript mtime'
    Assert (-not $rec.PSObject.Properties['priorCliSessionIds'] -and -not $rec.PSObject.Properties['previousTitles'] -and $rec.model -eq 'm') 'what belongs to the template chat is gone, the rest is kept'
    Assert ((Get-FileHash -LiteralPath $o.Path).Hash -eq $before) 'the transcript is not touched'
    Assert ($rec.gitAnchors -and $rec.writtenBranches) 'same-folder template keeps keys: gitAnchors and writtenBranches stay'

    # title fallbacks
    foreach ($case in @(@('claude-orphan-ai.jsonl', 'Only an AI title'), @('claude-orphan-user.jsonl', ('Refactor the whole payment module so that every provider shares one interface and the tests stop depending on the network which keeps failing in CI, and then document it'.Substring(0, 80).TrimEnd())), @('claude-orphan-nocwd.jsonl', 'Hello there'))) {
        $oo = New-Orphan $case[0]; $rr = Repair-ClaudeMissingChats -Profile $prof -Items @((Claude-Item $oo)) -Roots $roots -ClaudeHome $claudeHome
        $t = (Read-Rec (Join-Path $storeDir ($rr.Results[0].NewChatId + '.json'))).title
        Assert ($t -ceq $case[1] -and $t.Length -le 80) "title fallback '$($case[0])': '$t'"
    }
    $oo = New-Orphan 'claude-orphan-empty.jsonl'; $rr = Repair-ClaudeMissingChats -Profile $prof -Items @((Claude-Item $oo)) -Roots $roots -ClaudeHome $claudeHome
    Assert ((Read-Rec (Join-Path $storeDir ($rr.Results[0].NewChatId + '.json'))).title -eq ('Recovered chat ' + $oo.Id.Substring(0, 8))) 'title fallback: Recovered chat <8>'

    # no cwd: the template's cwd is kept
    New-Template (Join-Path $storeDir 'local_tpl.json') 'D:\other\folder'
    $oo = New-Orphan 'claude-orphan-nocwd.jsonl'; $rr = Repair-ClaudeMissingChats -Profile $prof -Items @((Claude-Item $oo)) -Roots $roots -ClaudeHome $claudeHome
    $rec = Read-Rec (Join-Path $storeDir ($rr.Results[0].NewChatId + '.json'))
    Assert ($rec.cwd -eq 'D:\other\folder' -and $rec.originCwd -eq 'D:\other\folder' -and $rec.gitAnchors) 'no cwd: the record uses the template cwd, and the keys stay because there is no other folder to describe'

    # other-folder template drops keys
    Remove-Item (Join-Path $storeDir '*.json') -Force; New-Template (Join-Path $storeDir 'local_tpl.json') 'D:\other\folder'   # only a record of another folder
    $o = New-Orphan 'claude-orphan.jsonl'; $rr = Repair-ClaudeMissingChats -Profile $prof -Items @((Claude-Item $o)) -Roots $roots -ClaudeHome $claudeHome
    $rec = Read-Rec (Join-Path $storeDir ($rr.Results[0].NewChatId + '.json'))
    Assert ($rec.cwd -eq 'C:\work\alpha' -and -not $rec.PSObject.Properties['gitAnchors'] -and -not $rec.PSObject.Properties['writtenBranches'] -and -not $rec.PSObject.Properties['workedBranches'] -and -not $rec.PSObject.Properties['folderPlace'] -and -not $rec.PSObject.Properties['shellFolders'] -and -not $rec.PSObject.Properties['sessionPermissionUpdates'] -and -not $rec.PSObject.Properties['alwaysAllowedReasons']) 'other-folder template drops keys that describe another folder'

    # the template: the newest record of the same folder, else the newest record
    Remove-Item (Join-Path $storeDir '*.json') -Force
    New-Template (Join-Path $storeDir 'local_a.json') 'C:\work\alpha' '"model":"alpha-model"' 1700000001000; (Get-Item (Join-Path $storeDir 'local_a.json')).LastWriteTimeUtc = [datetime]::UtcNow.AddDays(-2)
    New-Template (Join-Path $storeDir 'local_b.json') 'D:\newer\elsewhere' '"model":"newer-model"' 1700000009000; (Get-Item (Join-Path $storeDir 'local_b.json')).LastWriteTimeUtc = [datetime]::UtcNow.AddDays(-1)
    $o = New-Orphan 'claude-orphan.jsonl'; $rr = Repair-ClaudeMissingChats -Profile $prof -Items @((Claude-Item $o)) -Roots $roots -ClaudeHome $claudeHome
    Assert ((Read-Rec (Join-Path $storeDir ($rr.Results[0].NewChatId + '.json'))).model -eq 'alpha-model') 'template: the record of the same folder wins over a newer record of another folder'
    Get-ChildItem -LiteralPath $storeDir -Filter 'local_*.json' | Where-Object { $_.Name -notin 'local_a.json', 'local_b.json' } | Remove-Item -Force   # the record just made would be the newest
    $oo = New-Orphan 'claude-orphan-nocwd.jsonl'; $rr = Repair-ClaudeMissingChats -Profile $prof -Items @((Claude-Item $oo)) -Roots $roots -ClaudeHome $claudeHome
    Assert ((Read-Rec (Join-Path $storeDir ($rr.Results[0].NewChatId + '.json'))).model -eq 'newer-model') 'template: with no cwd in the transcript, the newest record'

    # already listed elsewhere: the diagnosis was stale
    Remove-Item (Join-Path $storeDir '*.json') -Force; New-Template (Join-Path $storeDir 'local_tpl.json') 'C:\work\alpha'
    $o = New-Orphan 'claude-orphan.jsonl'
    New-Item -ItemType Directory -Path $otherStore -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $otherStore 'local_other.json'), ('{"sessionId":"local_other","cliSessionId":"newer-cli","cwd":"C:\\work\\alpha","priorCliSessionIds":["x","' + $o.Id + '"],"title":"Elsewhere"}'), $utf8)
    $n0 = (Get-Records $storeDir).Count
    Assert (Test-ClaudeChatListedAnywhere -CliSessionId $o.Id -Roots $roots) 'Test-ClaudeChatListedAnywhere: an id in priorCliSessionIds counts'
    Assert (-not (Test-ClaudeChatListedAnywhere -CliSessionId ([guid]::NewGuid().ToString()) -Roots $roots)) 'and an unknown id does not'
    $rr = Repair-ClaudeMissingChats -Profile $prof -Items @((Claude-Item $o)) -Roots $roots -ClaudeHome $claudeHome
    Assert ($rr.Results[0].Status -eq 'skipped' -and $rr.Results[0].Reason -eq 'already-listed' -and (Get-Records $storeDir).Count -eq $n0) 'already listed elsewhere: skipped, no second record'
    [IO.File]::WriteAllText((Join-Path $otherStore 'local_other.json'), ('{"sessionId":"local_other","cliSessionId":"' + $o.Id + '","cwd":"C:\\work\\alpha","title":"Elsewhere"}'), $utf8)
    Assert ((Repair-ClaudeMissingChats -Profile $prof -Items @((Claude-Item $o)) -Roots $roots -ClaudeHome $claudeHome).Results[0].Reason -eq 'already-listed') 'a record whose cliSessionId is the id counts too'
    Remove-Item (Join-Path $otherStore 'local_other.json') -Force
    $gone = @{ Harness = 'claude'; ProfileId = 'Default'; Id = 'missing-id'; Path = (Join-Path $projects 'missing-id.jsonl'); Reason = 'no-record'; Fixable = $true }
    $rr = Repair-ClaudeMissingChats -Profile $prof -Items @($gone) -Roots $roots -ClaudeHome $claudeHome
    Assert ($rr.Results[0].Status -eq 'skipped' -and $rr.Results[0].Reason -eq 'transcript-missing') 'a transcript that is gone is skipped'
    $dup = Repair-ClaudeMissingChats -Profile $prof -Items @((Claude-Item $o), (Claude-Item $o)) -Roots $roots -ClaudeHome $claudeHome
    Assert ($dup.Results[0].Status -eq 'done' -and $dup.Results[1].Status -eq 'skipped' -and $dup.Results[1].Reason -eq 'already-listed') 'the same transcript twice in one call gets one record'

    # no-account-folder
    $script:StoreFolder = $null; $o = New-Orphan 'claude-orphan.jsonl'
    $rr = Repair-ClaudeMissingChats -Profile $prof -Items @((Claude-Item $o)) -Roots $roots -ClaudeHome $claudeHome
    Assert ($rr.Refused -eq 'no-account-folder' -and $rr.Results[0].Status -ne 'done') 'no-account-folder: refused, nothing written'
    $script:StoreFolder = $storeDir

    # whatif writes nothing
    $n1 = (Get-Records $storeDir).Count
    $rr = Repair-ClaudeMissingChats -Profile $prof -Items @((Claude-Item $o)) -Roots $roots -ClaudeHome $claudeHome -WhatIf
    Assert ($rr.Results[0].Status -eq 'would-do' -and $rr.Results[0].Action -eq 'recreate-record' -and (Get-Records $storeDir).Count -eq $n1) 'whatif writes nothing, and says would-do'

    # path not under projects / stem differs from id: Repair does not trust the item's Path
    $stray = New-Orphan 'claude-orphan.jsonl'
    $elsewhere = Join-Path $tmp 'elsewhere'; New-Item -ItemType Directory -Path $elsewhere -Force | Out-Null
    $copy = Join-Path $elsewhere "$($stray.Id).jsonl"; Copy-Item -LiteralPath $stray.Path -Destination $copy
    $deep = Join-Path $claudeHome 'projects\C--work-alpha\sub'; New-Item -ItemType Directory -Path $deep -Force | Out-Null
    $deepCopy = Join-Path $deep "$($stray.Id).jsonl"; Copy-Item -LiteralPath $stray.Path -Destination $deepCopy
    $direct = Join-Path $claudeHome "projects\$($stray.Id).jsonl"; Copy-Item -LiteralPath $stray.Path -Destination $direct
    $dots = Join-Path $claudeHome "projects\C--work-alpha\..\..\..\elsewhere\$($stray.Id).jsonl"
    $before = (Get-Records $storeDir).Count
    foreach ($wrong in $copy, $deepCopy, $direct, $dots) {
        $rr = Repair-ClaudeMissingChats -Profile $prof -Items @(@{ Harness = 'claude'; ProfileId = 'Default'; Id = $stray.Id; Path = $wrong; Reason = 'no-record'; Fixable = $true }) -Roots $roots -ClaudeHome $claudeHome
        Assert ($rr.Results[0].Status -eq 'skipped' -and $rr.Results[0].Reason -eq 'id-mismatch' -and (Get-Records $storeDir).Count -eq $before) "path not under projects\<one folder>: skipped, no record ($wrong -> $($rr.Results[0].Status) $($rr.Results[0].Reason))"
    }
    $otherId = [guid]::NewGuid().ToString()
    $rr = Repair-ClaudeMissingChats -Profile $prof -Items @(@{ Harness = 'claude'; ProfileId = 'Default'; Id = $otherId; Path = $stray.Path; Reason = 'no-record'; Fixable = $true }) -Roots $roots -ClaudeHome $claudeHome
    Assert ($rr.Results[0].Status -eq 'skipped' -and $rr.Results[0].Reason -eq 'id-mismatch' -and (Get-Records $storeDir).Count -eq $before) 'stem differs from id: skipped, no record for another file'
    $rr = Repair-ClaudeMissingChats -Profile $prof -Items @(@{ Harness = 'claude'; ProfileId = 'Default'; Id = $stray.Id.ToUpperInvariant(); Path = $stray.Path; Reason = 'no-record'; Fixable = $true }) -Roots $roots -ClaudeHome $claudeHome -WhatIf
    Assert ($rr.Results[0].Status -eq 'would-do') 'the stem and the id are compared without case'
    $rr = Repair-MissingChats -Harness claude -Profile $prof -Items @(@{ Harness = 'claude'; ProfileId = 'Default'; Id = $stray.Id; Path = $copy; Reason = 'no-record'; Fixable = $true }) -IdleCheck $idle -ClaudeRoots $roots -ClaudeHome $claudeHome
    Assert ($rr.Results[0].Reason -eq 'id-mismatch') 'Repair-MissingChats passes -ClaudeHome on'
    # claude txn undo: the second write fails, so the first record is taken back and both are failed
    $o1 = New-Orphan 'claude-orphan.jsonl'; $o2 = New-Orphan 'claude-orphan-ai.jsonl'
    $orig = ${function:Write-FileSafe}; $script:Writes = 0
    function Write-FileSafe { param([string]$Path, [string]$Text, [byte[]]$Bytes, [string]$FromFile, $Txn, [string]$Op = 'write', [scriptblock]$Verify) $script:Writes++; if ($script:Writes -eq 2) { throw 'disk full' }; & $orig -Path $Path -Text $Text -Txn $Txn -Op $Op }
    $n2 = (Get-Records $storeDir).Count
    $rr = Repair-ClaudeMissingChats -Profile $prof -Items @((Claude-Item $o1), (Claude-Item $o2)) -Roots $roots -ClaudeHome $claudeHome
    Set-Item Function:\Write-FileSafe $orig
    Assert ($rr.Results[0].Status -eq 'failed' -and $rr.Results[1].Status -eq 'failed' -and $rr.Results[0].Reason -like '*disk full*' -and (Get-Records $storeDir).Count -eq $n2) "claude txn undo: both failed with the first error, the first record is gone ($($rr.Results | ConvertTo-Json -Compress -Depth 3))"
    $rr = Repair-ClaudeMissingChats -Profile $prof -Items @((Claude-Item $o1), (Claude-Item $o2)) -Roots $roots -ClaudeHome $claudeHome
    Assert ($rr.Results[0].Status -eq 'done' -and $rr.Results[1].Status -eq 'done' -and (Get-Records $storeDir).Count -eq $n2 + 2) 'and the same call works once the disk is fine: two records in one transaction'

    # ---------------------------------------------------------------- Task 3: Codex, register rollouts that have no thread row
    $cxHome = Join-Path $tmp 'codex-home'; $cxProf = [pscustomobject]@{ Harness = 'codex'; Id = 'Default'; Name = 'Default'; IsDefault = $true; CodexHome = $cxHome; UserDataDir = $null }
    function New-Rollout($id, $provider = 'openai', $user = 'Plan the migration. Then do it.', $name = $null) {
        $dir = Join-Path $cxHome 'sessions\2026\12\09'; New-Item -ItemType Directory -Path $dir -Force | Out-Null
        $f = Join-Path $dir $(if ($name) { $name } else { "rollout-2026-12-09T10-00-00-$id.jsonl" })
        $lines = @(
            ('{"timestamp":"2026-12-09T10:00:00.000Z","ordinal":0,"type":"session_meta","payload":{"id":"' + $id + '","cwd":"C:\\work\\alpha","model_provider":"' + $provider + '"}}'),
            '{"timestamp":"2026-12-09T10:00:01.000Z","ordinal":1,"type":"response_item","payload":{"type":"message","role":"user","content":[{"type":"input_text","text":"<environment_context>cwd</environment_context>"}]}}',
            ('{"timestamp":"2026-12-09T10:00:02.000Z","ordinal":2,"type":"response_item","payload":{"type":"message","role":"user","content":[{"type":"input_text","text":"' + $user + '"}]}}'))
        [IO.File]::WriteAllText($f, (($lines -join "`n") + "`n"), $utf8); (Get-Item $f).LastWriteTimeUtc = [datetime]::SpecifyKind([datetime]'2026-12-09T10:30:00', 'Utc')
        return $f
    }
    function Codex-Item($id, $path, $reason = 'no-thread-row') { @{ Harness = 'codex'; ProfileId = 'Default'; Id = $id; Path = $path; Reason = $reason; Fixable = $true } }
    $script:Registered = New-Object Collections.Generic.List[string]
    $okRegister = { param($p, $id) $script:Registered.Add($id); return $true }
    $cxId = '019b1111-0000-7000-8000-000000000001'
    $rf = New-Rollout $cxId
    $facts = Get-CodexRolloutFacts -Path $rf
    Assert ($facts.Id -eq $cxId -and $facts.Cwd -eq 'C:\work\alpha' -and $facts.Provider -eq 'openai' -and $facts.FirstUserText -eq 'Plan the migration. Then do it.') "Get-CodexRolloutFacts: id, cwd, provider, and the first user message that is not injected context ($($facts | ConvertTo-Json -Compress))"
    Assert ($null -eq (Get-CodexRolloutFacts -Path ($rf + '.zst'))) 'a .zst rollout gives $null'
    $rt = Repair-CodexMissingThreads -Profile $cxProf -Items @((Codex-Item $cxId $rf)) -Register $okRegister
    Assert ($rt.Results[0].Status -eq 'done' -and $rt.Results[0].Action -eq 'register-thread' -and $script:Registered.Count -eq 1 -and $script:Registered[0] -eq $cxId -and $rt.Refused -eq '') "registers thread: the Register double got the id ($($rt | ConvertTo-Json -Compress -Depth 4))"
    $script:Registered.Clear()
    $rt = Repair-CodexMissingThreads -Profile $cxProf -Items @((Codex-Item $cxId $rf)) -Register $okRegister -WhatIf
    Assert ($rt.Results[0].Status -eq 'would-do' -and $script:Registered.Count -eq 0) 'whatif registers nothing'
    $zst = Join-Path $cxHome 'sessions\2026\12\09\rollout-2026-12-09T10-00-00-zzz.jsonl.zst'; [IO.File]::WriteAllBytes($zst, [byte[]](1..40))
    $rt = Repair-CodexMissingThreads -Profile $cxProf -Items @((Codex-Item 'zzz' $zst)) -Register $okRegister
    Assert ($rt.Results[0].Status -eq 'skipped' -and $rt.Results[0].Reason -eq 'compressed-rollout' -and $script:Registered.Count -eq 0) 'zst skipped'
    $pid2 = '019b1111-0000-7000-8000-000000000002'; $pf = New-Rollout $pid2 'some-gateway'
    $rt = Repair-CodexMissingThreads -Profile $cxProf -Items @((Codex-Item $pid2 $pf)) -Register $okRegister
    Assert ($rt.Results[0].Status -eq 'skipped' -and $rt.Results[0].Reason -eq 'provider-mismatch' -and $script:Registered.Count -eq 0) 'provider mismatch skipped, nothing registered'
    [IO.File]::WriteAllText((Join-Path $cxHome 'config.toml'), "model_provider = `"some-gateway`"`n", $utf8)
    $rt = Repair-CodexMissingThreads -Profile $cxProf -Items @((Codex-Item $pid2 $pf)) -Register $okRegister
    Assert ($rt.Results[0].Status -eq 'done') 'the same rollout is registered once this home declares the provider'
    Remove-Item (Join-Path $cxHome 'config.toml') -Force; $script:Registered.Clear()
    $tid = '019b1111-0000-7000-8000-000000000003'; $tf = New-Rollout $tid
    $rt = Repair-CodexMissingThreads -Profile $cxProf -Items @((Codex-Item $tid $tf)) -Register { param($p, $id) return $false }
    Assert ($rt.Results[0].Status -eq 'failed' -and $rt.Results[0].Reason -eq 'not-registered' ) 'register timeout failed: not-registered'
    $rt = Repair-CodexMissingThreads -Profile $cxProf -Items @((Codex-Item $tid $tf)) -Register { param($p, $id) throw 'app-server did not start' }
    Assert ($rt.Results[0].Status -eq 'failed' -and $rt.Results[0].Reason -like '*app-server did not start*') 'a Register that throws is failed with its message'
    $rt = Repair-CodexMissingThreads -Profile $cxProf -Items @((Codex-Item '019b1111-0000-7000-8000-0000000000ff' $tf)) -Register $okRegister
    Assert ($rt.Results[0].Status -eq 'skipped' -and $rt.Results[0].Reason -eq 'id-mismatch' -and $script:Registered.Count -eq 0) 'id mismatch skipped: the rollout is of another thread than the diagnosis said'
    $rt = Repair-CodexMissingThreads -Profile $cxProf -Items @((Codex-Item $tid (Join-Path $cxHome 'sessions\2026\12\09\rollout-gone.jsonl'))) -Register $okRegister
    Assert ($rt.Results[0].Status -eq 'skipped' -and $rt.Results[0].Reason -eq 'rollout-missing') 'a rollout that is gone is skipped'
    # codex rollout outside sessions: an item whose Path leaves CODEX_HOME\sessions is not used
    $outId = '019b1111-0000-7000-8000-0000000000cc'; $inside = New-Rollout $outId
    $outDir = Join-Path $cxHome 'other'; New-Item -ItemType Directory -Path $outDir -Force | Out-Null
    $outside = Join-Path $outDir (Split-Path -Leaf $inside); Copy-Item -LiteralPath $inside -Destination $outside
    $dotted = Join-Path $cxHome ("sessions\2026\12\09\..\..\..\..\other\" + (Split-Path -Leaf $inside))
    $script:Registered.Clear()
    foreach ($wrong in $outside, $dotted) {
        $rt = Repair-CodexMissingThreads -Profile $cxProf -Items @((Codex-Item $outId $wrong)) -Register $okRegister
        Assert ($rt.Results[0].Status -eq 'skipped' -and $rt.Results[0].Reason -eq 'id-mismatch' -and $script:Registered.Count -eq 0) "codex rollout outside sessions: skipped, nothing registered ($wrong -> $($rt.Results[0].Reason))"
    }
    $rt = Repair-CodexMissingThreads -Profile $cxProf -Items @((Codex-Item $outId $outside 'not-in-session-index')) -Register $okRegister
    Assert ($rt.Results[0].Reason -eq 'id-mismatch') 'codex rollout outside sessions: no index line either'
    # one item failing does not stop the others, and the order is kept
    $a1 = '019b1111-0000-7000-8000-0000000000a1'; $a2 = '019b1111-0000-7000-8000-0000000000a2'; $fa1 = New-Rollout $a1; $fa2 = New-Rollout $a2
    $rt = Repair-CodexMissingThreads -Profile $cxProf -Items @((Codex-Item $a1 $fa1), (Codex-Item $a2 $fa2)) -Register { param($p, $id) if ($id -eq '019b1111-0000-7000-8000-0000000000a1') { return $false } else { return $true } }
    Assert ($rt.Results[0].Status -eq 'failed' -and $rt.Results[1].Status -eq 'done') 'a failed registration is not undone and does not stop the next one'

    # ---------------------------------------------------------------- Task 4: Codex, add the missing session_index.jsonl lines
    $ix = Join-Path $tmp 'codex-index'; New-Item -ItemType Directory -Path $ix -Force | Out-Null; $ixFile = Join-Path $ix 'session_index.jsonl'
    function Entry($id, $name = 'A chat', $at = ([datetime]::SpecifyKind([datetime]'2026-12-09T10:30:00.1234567', 'Utc'))) { @{ Id = $id; Name = $name; UpdatedAtUtc = $at } }
    $oldLines = '{"id":"11111111-0000-4000-8000-000000000001","thread_name":"One","updated_at":"2026-12-01T10:00:00.0000000Z"}' + "`n" + '{"id":"11111111-0000-4000-8000-000000000002","thread_name":"Two","updated_at":"2026-12-02T10:00:00.0000000Z"}' + "`n"
    [IO.File]::WriteAllText($ixFile, $oldLines, $utf8)
    $r4 = Add-CodexSessionIndexLines -CodexHome $ix -Entries @((Entry '22222222-0000-4000-8000-000000000001' 'New chat'))
    $text = [IO.File]::ReadAllText($ixFile)
    Assert ($r4.Added -eq 1 -and $r4.AlreadyThere -eq 0 -and $text.StartsWith($oldLines) -and $text -eq ($oldLines + '{"id":"22222222-0000-4000-8000-000000000001","thread_name":"New chat","updated_at":"2026-12-09T10:30:00.1234567Z"}' + "`n")) "adds missing line: appended, one \n per line, 7 fractional digits ($($r4 | ConvertTo-Json -Compress))"
    $bytesBefore = [IO.File]::ReadAllBytes($ixFile)
    $r4 = Add-CodexSessionIndexLines -CodexHome $ix -Entries @((Entry '22222222-0000-4000-8000-000000000001' 'New chat'), (Entry '11111111-0000-4000-8000-000000000002' 'Two again'))
    Assert ($r4.Added -eq 0 -and $r4.AlreadyThere -eq 2 -and (Get-FileHash $ixFile).Hash -eq ([BitConverter]::ToString((New-Object Security.Cryptography.SHA256Managed).ComputeHash($bytesBefore)) -replace '-', '')) 'no duplicate: ids that are there are not added again, the file is the same bytes'
    $r4 = Add-CodexSessionIndexLines -CodexHome $ix -Entries @((Entry '33333333-0000-4000-8000-000000000001' 'Twice'), (Entry '33333333-0000-4000-8000-000000000001' 'Twice'))
    Assert ($r4.Added -eq 1 -and ([IO.File]::ReadAllText($ixFile) -split "`n" | Where-Object { $_ -like '*33333333-0000-4000-8000-000000000001*' }).Count -eq 1) 'the same id twice in one call is added once'
    # index keeps bytes: a CRLF file whose last line has no newline
    $crlf = '{"id":"44444444-0000-4000-8000-000000000001","thread_name":"Crlf","updated_at":"2026-12-01T10:00:00.0000000Z"}' + "`r`n" + '{"id":"44444444-0000-4000-8000-000000000002","thread_name":"Last","updated_at":"2026-12-02T10:00:00.0000000Z"}'
    [IO.File]::WriteAllBytes($ixFile, $utf8.GetBytes($crlf)); $oldBytes = [IO.File]::ReadAllBytes($ixFile)
    $r4 = Add-CodexSessionIndexLines -CodexHome $ix -Entries @((Entry '55555555-0000-4000-8000-000000000001' 'Added'))
    $newBytes = [IO.File]::ReadAllBytes($ixFile)
    $prefixSame = $newBytes.Length -gt $oldBytes.Length; for ($i = 0; $i -lt $oldBytes.Length -and $prefixSame; $i++) { if ($newBytes[$i] -ne $oldBytes[$i]) { $prefixSame = $false } }
    Assert ($r4.Added -eq 1 -and $prefixSame -and $utf8.GetString($newBytes, $oldBytes.Length, 1) -eq "`n" -and $utf8.GetString($newBytes).EndsWith("`n") -and $utf8.GetString($newBytes).Contains("`r`n")) 'index keeps bytes: the old bytes (CRLF, no final newline) are a prefix, a \n comes first, then the new line'
    # an index that is not there yet, and an empty one
    $ix2 = Join-Path $tmp 'codex-index2'; New-Item -ItemType Directory -Path $ix2 -Force | Out-Null
    $r4 = Add-CodexSessionIndexLines -CodexHome $ix2 -Entries @((Entry '66666666-0000-4000-8000-000000000001'))
    Assert ($r4.Added -eq 1 -and ([IO.File]::ReadAllText((Join-Path $ix2 'session_index.jsonl')) -match '\A\{"id":"66666666-0000-4000-8000-000000000001","thread_name":"A chat","updated_at":"2026-12-09T10:30:00\.1234567Z"\}\n\z')) 'no index file yet: it is created with one line, and no leading blank line'
    $line = ([IO.File]::ReadAllText((Join-Path $ix2 'session_index.jsonl')) | ConvertFrom-Json)
    Assert ($line.updated_at -match '\A\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{7}Z\z') 'updated_at format: yyyy-MM-ddTHH:mm:ss.fffffffZ'
    $r4 = Add-CodexSessionIndexLines -CodexHome $ix2 -Entries @((Entry '77777777-0000-4000-8000-000000000001' 'W')) -WhatIf
    Assert ($r4.Added -eq 1 -and -not ([IO.File]::ReadAllText((Join-Path $ix2 'session_index.jsonl')) -like '*77777777*')) 'whatif writes nothing, and says how many it would add'

    # through Repair-CodexMissingThreads: names, the order of steps, one write
    $script:Rows = @{}
    function Get-CodexThreadRow { param($Profile, $ChatId) return $script:Rows[$ChatId] }
    $cxHome2 = Join-Path $tmp 'codex-home2'; New-Item -ItemType Directory -Path $cxHome2 -Force | Out-Null
    $prof2 = [pscustomobject]@{ Harness = 'codex'; Id = 'Default'; Name = 'Default'; IsDefault = $true; CodexHome = $cxHome2; UserDataDir = $null }
    $cxHomeSave = $cxHome; $cxHome = $cxHome2
    $b1 = '019b2222-0000-7000-8000-000000000001'; $b2 = '019b2222-0000-7000-8000-000000000002'; $b3 = '019b2222-0000-7000-8000-000000000003'
    $f1 = New-Rollout $b1 'openai' 'Plan the migration. Then do it.'; $f2 = New-Rollout $b2 'openai' ('A very long first request ' * 6); $f3 = New-Rollout $b3
    $cxHome = $cxHomeSave
    $script:Rows[$b3] = [pscustomobject]@{ id = $b3; title = 'Title from the threads row' }
    $script:IndexWrites = 0; $origWrite = ${function:Write-FileSafe}
    function Write-FileSafe { param([string]$Path, [string]$Text, [byte[]]$Bytes, [string]$FromFile, $Txn, [string]$Op = 'write', [scriptblock]$Verify) if ($Path -like '*session_index.jsonl') { $script:IndexWrites++ }; $splat = @{ Path = $Path; Op = $Op }; if ($PSBoundParameters.ContainsKey('Bytes')) { $splat.Bytes = $Bytes } else { $splat.Text = $Text }; & $origWrite @splat }
    $script:Registered.Clear()
    $rt = Repair-CodexMissingThreads -Profile $prof2 -Items @((Codex-Item $b1 $f1), (Codex-Item $b2 $f2), (Codex-Item $b3 $f3 'not-in-session-index')) -Register $okRegister
    Set-Item Function:\Write-FileSafe $origWrite
    $idx = @([IO.File]::ReadAllLines((Join-Path $cxHome2 'session_index.jsonl')) | ForEach-Object { $_ | ConvertFrom-Json })
    Assert ($rt.Results[0].Status -eq 'done' -and $rt.Results[1].Status -eq 'done' -and $rt.Results[2].Status -eq 'done' -and $rt.Results[2].Action -eq 'add-index-line' -and $idx.Count -eq 3 -and $script:IndexWrites -eq 1) "registered threads and a not-in-session-index item all get a line, in one write ($($rt | ConvertTo-Json -Compress -Depth 4))"
    $by = @{}; foreach ($e in $idx) { $by[$e.id] = $e }
    Assert ($by[$b1].thread_name -eq 'Plan the migration' -and $by[$b2].thread_name.Length -le 80 -and $by[$b2].thread_name.StartsWith('A very long first request') -and $by[$b3].thread_name -eq 'Title from the threads row') 'thread name fallback: the threads row title, else the first sentence of the first user message, at most 80 characters'
    $rt = Repair-CodexMissingThreads -Profile $prof2 -Items @((Codex-Item $b3 $f3 'not-in-session-index')) -Register $okRegister
    Assert ($rt.Results[0].Status -eq 'skipped' -and $rt.Results[0].Reason -eq 'already-in-index' -and @([IO.File]::ReadAllLines((Join-Path $cxHome2 'session_index.jsonl'))).Count -eq 3) 'an id that is in the index is skipped, nothing duplicated'
    $before = (Get-FileHash (Join-Path $cxHome2 'session_index.jsonl')).Hash
    $b4 = '019b2222-0000-7000-8000-000000000004'; $cxHome = $cxHome2; $f4 = New-Rollout $b4; $cxHome = $cxHomeSave
    $rt = Repair-CodexMissingThreads -Profile $prof2 -Items @((Codex-Item $b4 $f4 'not-in-session-index'), (Codex-Item $b4 $f4)) -Register $okRegister -WhatIf
    Assert ($rt.Results[0].Status -eq 'would-do' -and $rt.Results[0].Action -eq 'add-index-line' -and $rt.Results[1].Status -eq 'would-do' -and (Get-FileHash (Join-Path $cxHome2 'session_index.jsonl')).Hash -eq $before) 'whatif writes nothing and reports would-do'
    $rt = Repair-CodexMissingThreads -Profile $prof2 -Items @((Codex-Item $b4 $f4 'not-in-session-index')) -Register $okRegister
    $rt2 = Repair-CodexMissingThreads -Profile $prof2 -Items @((Codex-Item $b4 $f4)) -Register { param($p, $id) return $false }
    Assert ($rt.Results[0].Status -eq 'done' -and $rt2.Results[0].Status -eq 'failed' -and @([IO.File]::ReadAllLines((Join-Path $cxHome2 'session_index.jsonl'))).Count -eq 4) 'a failed registration adds no line'
    # ---------------------------------------------------------------- Task 5: the read-only finder
    Remove-Item Function:\Get-CodexThreadRow -ErrorAction SilentlyContinue; . (Join-Path $root 'src\Harness.Codex.Chats.ps1')   # the real one again (Task 4 replaced it with a fake)
    function New-StateDb { param([string]$Path, [string[]]$Rows)
        Initialize-WinSqlite; $h = [IntPtr]::Zero
        Assert (([HarnessWinSqlite]::sqlite3_open_v2((ConvertTo-SqliteUtf8 $Path), [ref]$h, 6, [IntPtr]::Zero)) -eq 0) 'fixture open'
        $ddl = 'create table if not exists threads (id text primary key, rollout_path text not null default '''', created_at integer not null default 0, updated_at integer not null default 0, source text not null default '''', model_provider text not null default ''openai'', cwd text not null default '''', title text not null default '''', archived integer not null default 0);' + ($Rows -join ';') + ';'
        $rc = [HarnessWinSqlite]::sqlite3_exec($h, (ConvertTo-SqliteUtf8 $ddl), [IntPtr]::Zero, [IntPtr]::Zero, [IntPtr]::Zero); $err = [HarnessWinSqlite]::Err($h); [void][HarnessWinSqlite]::sqlite3_close($h)
        Assert ($rc -eq 0) "fixture sql: $err" }
    function Row-Sql($id, $archived = 0, $provider = 'openai') { "insert into threads(id,archived,model_provider) values('$id',$archived,'$provider')" }
    $isoRx = '\A\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ\z'

    # Claude: a home with transcripts, two session roots
    $fHome = Join-Path $tmp 'find\claude-home'; $fProj = Join-Path $fHome 'projects\C--work-alpha'; $mineRoot = Join-Path $tmp 'find\p1\claude-code-sessions'; $otherRoot = Join-Path $tmp 'find\p2\claude-code-sessions'
    New-Item -ItemType Directory -Path $fProj, (Join-Path $mineRoot 'acct\org'), (Join-Path $otherRoot 'acct2\org2') -Force | Out-Null
    $fProf = [pscustomobject]@{ Harness = 'claude'; Id = 'Default'; Name = 'Default'; IsDefault = $true; Path = (Join-Path $tmp 'find\p1'); SessionRoot = $mineRoot }
    function New-FindOrphan($fixture, $age) { $id = [guid]::NewGuid().ToString(); $f = Join-Path $fProj "$id.jsonl"; Copy-Item (Join-Path $fx $fixture) $f; (Get-Item $f).LastWriteTimeUtc = [datetime]::UtcNow.AddHours(-$age); return @{ Id = $id; Path = $f } }
    function Put-Record($root, $name, $cli, $archived = $false, $extra = '') { $d = Get-ChildItem $root -Directory | Select-Object -First 1 | ForEach-Object { Get-ChildItem $_.FullName -Directory | Select-Object -First 1 }; [IO.File]::WriteAllText((Join-Path $d.FullName "$name.json"), ('{"sessionId":"' + $name + '","cliSessionId":"' + $cli + '","cwd":"C:\\work\\alpha","isArchived":' + $archived.ToString().ToLower() + $extra + ',"title":"T"}'), $utf8) }
    $both = @($mineRoot, $otherRoot)
    $fo = New-FindOrphan 'claude-orphan.jsonl' 5
    $items = @(Find-MissingChats -Harness claude -Profile $fProf -ClaudeRoots $both -ClaudeHome $fHome)
    $it = @($items | Where-Object { $_.Id -eq $fo.Id })[0]
    Assert ($it -and $it.Reason -eq 'no-record' -and $it.Fixable -eq $true -and $it.Harness -eq 'claude' -and $it.ProfileId -eq 'Default' -and $it.Path -eq $fo.Path -and $it.Title -eq 'Final custom title' -and $it.LastActivity -match $isoRx) "claude no-record found: Fixable, Title and LastActivity filled ($($it | ConvertTo-Json -Compress))"
    Assert ($it.LastActivity -eq (Get-Item $fo.Path).LastWriteTimeUtc.ToString('yyyy-MM-ddTHH:mm:ssZ')) 'LastActivity is the transcript mtime in UTC'
    Assert ((@($items | Where-Object { $_.Id -eq $fo.Id }).Count) -eq 1) 'one item per transcript'
    $nested = Join-Path $fProj "$($fo.Id)\subagents"; New-Item -ItemType Directory -Path $nested -Force | Out-Null; Copy-Item (Join-Path $fx 'claude-orphan.jsonl') (Join-Path $nested ([guid]::NewGuid().ToString() + '.jsonl')); Copy-Item (Join-Path $fx 'claude-orphan.jsonl') (Join-Path $fProj 'not-a-uuid.jsonl')
    Assert (@(Find-MissingChats -Harness claude -Profile $fProf -ClaudeRoots $both -ClaudeHome $fHome).Count -eq $items.Count) 'only the top-level <uuid>.jsonl files count: sub-agent files and other names are not scanned'
    $e = New-FindOrphan 'claude-orphan-empty.jsonl' 6
    Assert (@(Find-MissingChats -Harness claude -Profile $fProf -ClaudeRoots $both -ClaudeHome $fHome | Where-Object { $_.Id -eq $e.Id })[0].Title -eq '') 'a transcript with no title and no user text has Title empty'
    # listed in this root: not reported
    $l = New-FindOrphan 'claude-orphan-ai.jsonl' 7; Put-Record $mineRoot 'local_listed' $l.Id
    Assert (@(Find-MissingChats -Harness claude -Profile $fProf -ClaudeRoots $both -ClaudeHome $fHome | Where-Object { $_.Id -eq $l.Id }).Count -eq 0) 'claude listed not reported'
    # in another profile's root only
    $x = New-FindOrphan 'claude-orphan-user.jsonl' 8; Put-Record $otherRoot 'local_elsewhere' 'someone-else' $false (',"priorCliSessionIds":["' + $x.Id + '"]')
    Assert (@(Find-MissingChats -Harness claude -Profile $fProf -ClaudeRoots $both -ClaudeHome $fHome | Where-Object { $_.Id -eq $x.Id }).Count -eq 0) 'claude elsewhere: not reported without the switch'
    $withX = @(Find-MissingChats -Harness claude -Profile $fProf -ClaudeRoots $both -ClaudeHome $fHome -IncludeListedElsewhere | Where-Object { $_.Id -eq $x.Id })[0]
    Assert ($withX.Reason -eq 'listed-in-other-profile' -and $withX.Fixable -eq $false) 'claude elsewhere only with switch: listed-in-other-profile, not fixable (priorCliSessionIds counts)'
    # archived in this root
    $a = New-FindOrphan 'claude-orphan-nocwd.jsonl' 9; Put-Record $mineRoot 'local_archived' $a.Id $true
    $arch = @(Find-MissingChats -Harness claude -Profile $fProf -ClaudeRoots $both -ClaudeHome $fHome | Where-Object { $_.Id -eq $a.Id })[0]
    Assert ($arch.Reason -eq 'archived' -and $arch.Fixable -eq $false) 'claude archived: reported, not fixable'
    # sorted newest first
    $sorted = @(Find-MissingChats -Harness claude -Profile $fProf -ClaudeRoots $both -ClaudeHome $fHome -IncludeListedElsewhere)
    $acts = @($sorted | ForEach-Object { $_.LastActivity }); $desc = @($acts | Sort-Object -Descending)
    Assert ($sorted.Count -ge 4 -and ($acts -join ',') -ceq ($desc -join ',')) "sorted newest first ($($acts -join ' '))"
    # never throws, and writes nothing
    $snapshot = (Get-ChildItem (Join-Path $tmp 'find') -Recurse -File | ForEach-Object { $_.FullName + ':' + $_.Length + ':' + $_.LastWriteTimeUtc.Ticks }) -join '|'
    $threw = $null; $r5 = $null; try { $r5 = @(Find-MissingChats -Harness claude -Profile $fProf -ClaudeRoots $both -ClaudeHome (Join-Path $tmp 'nowhere')); $null = Find-MissingChats -Harness claude -Profile $null -ClaudeRoots @() -ClaudeHome (Join-Path $tmp 'nowhere'); $null = Find-MissingChats -Harness 'nonsense' -Profile $fProf } catch { $threw = $_.Exception.Message }
    Assert (-not $threw -and $r5.Count -eq 0) "never throws: no projects folder gives an empty list ($threw)"
    Assert ($snapshot -ceq ((Get-ChildItem (Join-Path $tmp 'find') -Recurse -File | ForEach-Object { $_.FullName + ':' + $_.Length + ':' + $_.LastWriteTimeUtc.Ticks }) -join '|')) 'the finder writes nothing'
    # junctions whose target is gone, at every folder level that is listed, hide nothing else
    $before = @(Find-MissingChats -Harness claude -Profile $fProf -ClaudeRoots $both -ClaudeHome $fHome | ForEach-Object { $_.Id + ':' + $_.Reason }) -join ','
    $gone = Join-Path $tmp 'find\gone'; New-Item -ItemType Directory -Path $gone -Force | Out-Null
    $links = @((Join-Path $mineRoot 'broken-account'), (Join-Path $mineRoot 'acct\broken-org'), (Join-Path $fHome 'projects\broken'))
    foreach ($link in $links) { cmd /c mklink /J "$link" "$gone" | Out-Null }
    [IO.Directory]::Delete($gone)
    $after = @(Find-MissingChats -Harness claude -Profile $fProf -ClaudeRoots $both -ClaudeHome $fHome | ForEach-Object { $_.Id + ':' + $_.Reason }) -join ','
    foreach ($link in $links) { [IO.Directory]::Delete($link) }
    Assert ($before -and $after -ceq $before) "a dangling junction changes nothing in the result ($after)"

    # Codex
    $fcHome = Join-Path $tmp 'find\codex-home'; New-Item -ItemType Directory -Path $fcHome -Force | Out-Null
    $fcProf = [pscustomobject]@{ Harness = 'codex'; Id = 'Default'; Name = 'Default'; IsDefault = $true; CodexHome = $fcHome; UserDataDir = $null }
    $cxHomeSave2 = $cxHome; $cxHome = $fcHome
    $c1 = '019b3333-0000-7000-8000-000000000001'; $c2 = '019b3333-0000-7000-8000-000000000002'; $c3 = '019b3333-0000-7000-8000-000000000003'; $c4 = '019b3333-0000-7000-8000-000000000004'; $c5 = '019b3333-0000-7000-8000-000000000005'; $c6 = '019b3333-0000-7000-8000-000000000006'; $c7 = '019b3333-0000-7000-8000-000000000007'
    $r1 = New-Rollout $c1 'openai' 'Plan the migration. Then do it.'      # no row
    $r3 = New-Rollout $c3                                                   # row, not in the index
    $r4 = New-Rollout $c4                                                   # row, listed everywhere: not reported
    $r5f = New-Rollout $c5 'weird-provider'                                 # row with another provider
    $r6 = New-Rollout $c6                                                   # archived row
    $r7 = New-Rollout $c7                                                   # a sub-agent thread
    (Get-Content $r7) | ForEach-Object { $_ -replace '"model_provider":"openai"', '"model_provider":"openai","source":{"subagent":{"thread_spawn":{}}}' } | Set-Content -LiteralPath $r7 -Encoding UTF8
    $z2 = Join-Path $fcHome "sessions\2026\12\09\rollout-2026-12-09T09-00-00-$c2.jsonl.zst"; [IO.File]::WriteAllBytes($z2, [byte[]](1..30)); (Get-Item $z2).LastWriteTimeUtc = [datetime]::UtcNow.AddHours(-30)
    $cxHome = $cxHomeSave2
    foreach ($pair in @(@($r1, 3), @($r3, 4), @($r4, 5), @($r5f, 6), @($r6, 7), @($r7, 8))) { (Get-Item $pair[0]).LastWriteTimeUtc = [datetime]::UtcNow.AddHours(-$pair[1]) }
    New-StateDb -Path (Join-Path $fcHome 'state_5.sqlite') -Rows @((Row-Sql $c3), (Row-Sql $c4), (Row-Sql $c5 0 'weird-provider'), (Row-Sql $c6 1))
    [IO.File]::WriteAllText((Join-Path $fcHome 'session_index.jsonl'), ('{"id":"' + $c4 + '","thread_name":"Listed","updated_at":"2026-12-01T10:00:00.0000000Z"}' + "`n" + '{"id":"' + $c5 + '","thread_name":"x","updated_at":"2026-12-01T10:00:00.0000000Z"}' + "`n"), $utf8)
    $cf = @(Find-MissingChats -Harness codex -Profile $fcProf); $byId = @{}; foreach ($i in $cf) { $byId[$i.Id] = $i }
    Assert ($byId[$c1].Reason -eq 'no-thread-row' -and $byId[$c1].Fixable -eq $true -and $byId[$c1].Title -eq 'Plan the migration' -and $byId[$c1].LastActivity -match $isoRx -and $byId[$c1].Harness -eq 'codex' -and $byId[$c1].ProfileId -eq 'Default' -and $byId[$c1].Path -eq $r1) "codex no row ($($byId[$c1] | ConvertTo-Json -Compress))"
    Assert ($byId[$c2].Reason -eq 'compressed-rollout' -and $byId[$c2].Fixable -eq $false -and $byId[$c2].Title -eq '') 'codex zst not fixable: the id comes from the file name'
    Assert ($byId[$c3].Reason -eq 'not-in-session-index' -and $byId[$c3].Fixable -eq $true) 'codex not in index: a row but no index line'
    Assert (-not $byId.ContainsKey($c4)) 'a thread with a row and an index line is not reported'
    Assert ($byId[$c5].Reason -eq 'provider-mismatch' -and $byId[$c5].Fixable -eq $false) 'codex provider mismatch: not fixable'
    Assert ($byId[$c6].Reason -eq 'archived' -and $byId[$c6].Fixable -eq $false) 'codex archived: reported, not fixable'
    Assert (-not $byId.ContainsKey($c7)) 'codex subagent skipped'
    $acts = @($cf | ForEach-Object { $_.LastActivity }); Assert (($acts -join ',') -ceq ((@($acts | Sort-Object -Descending)) -join ',')) 'codex sorted newest first'
    # never throws: a DB that cannot be read gives nothing
    $badHome = Join-Path $tmp 'find\codex-bad'; New-Item -ItemType Directory -Path $badHome -Force | Out-Null; [IO.File]::WriteAllBytes((Join-Path $badHome 'state_5.sqlite'), [byte[]](1..200))
    $threw = $null; $bad = $null; try { $bad = @(Find-MissingChats -Harness codex -Profile ([pscustomobject]@{ Harness = 'codex'; Id = 'Default'; Name = 'Default'; IsDefault = $true; CodexHome = $badHome })) } catch { $threw = $_.Exception.Message }
    Assert (-not $threw -and $bad.Count -eq 0) "never throws: an unreadable DB gives @() ($threw)"

    # round trip: find, repair, find again: what was fixed is gone
    $registerRow = { param($p, $id) New-StateDb -Path (Join-Path $p.CodexHome 'state_5.sqlite') -Rows @((Row-Sql $id)); return $true }
    function Repair-CodexMissingThreads2 { param($Profile, $Items, [switch]$WhatIf) Repair-CodexMissingThreads -Profile $Profile -Items $Items -WhatIf:$WhatIf -Register $script:RoundRegister }
    $script:RoundRegister = $registerRow
    $fixable = @($cf | Where-Object { $_.Fixable })
    $rr = Repair-CodexMissingThreads2 -Profile $fcProf -Items $fixable
    Assert (@($rr.Results | Where-Object { $_.Status -eq 'done' }).Count -eq $fixable.Count) "round trip (codex): every fixable item was done ($($rr.Results | ConvertTo-Json -Compress -Depth 3))"
    $again = @(Find-MissingChats -Harness codex -Profile $fcProf)
    Assert (@($again | Where-Object { $_.Fixable }).Count -eq 0 -and @($again | Where-Object { $_.Id -in $c1, $c3 }).Count -eq 0) 'round trip (codex): the fixed items are gone, the rest (zst, mismatch, archived) stays'
    # claude round trip, through the entry point
    New-Item -ItemType Directory -Path (Join-Path $mineRoot 'acct\org') -Force | Out-Null
    $script:StoreFolder = Join-Path $mineRoot 'acct\org'; Remove-Item Function:\Get-CodeSessionStore -ErrorAction SilentlyContinue
    function Get-CodeSessionStore { param($Target) return (Get-Item -LiteralPath $script:StoreFolder) }
    $fixC = @(Find-MissingChats -Harness claude -Profile $fProf -ClaudeRoots $both -ClaudeHome $fHome | Where-Object { $_.Fixable })
    $roundC = Repair-ClaudeMissingChats -Profile $fProf -Items $fixC -Roots $both -ClaudeHome $fHome
    Assert (@($roundC.Results | Where-Object { $_.Status -eq 'done' }).Count -eq $fixC.Count -and $fixC.Count -ge 2) "round trip (claude): every fixable item was done ($($roundC.Results | ConvertTo-Json -Compress -Depth 3))"
    Assert (@(Find-MissingChats -Harness claude -Profile $fProf -ClaudeRoots $both -ClaudeHome $fHome | Where-Object { $_.Fixable }).Count -eq 0) 'round trip (claude): nothing fixable is left'
    # ---------------------------------------------------------------- Task 6: the function list for a background job
    $allDefs = @{}
    foreach ($sf in @(Get-ChildItem (Join-Path $root 'src') -Filter '*.ps1') + @(Get-Item (Join-Path $root 'ClaudeSwitcher.ps1'))) {
        $ast = [Management.Automation.Language.Parser]::ParseFile($sf.FullName, [ref]$null, [ref]$null)
        foreach ($d in $ast.FindAll({ param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] }, $true)) { if (-not $allDefs.ContainsKey($d.Name)) { $allDefs[$d.Name] = $d } }
    }
    $bgList = @(Get-MissingChatsBackgroundFunctionNames)
    $reach = [ordered]@{}; $queue = New-Object Collections.Generic.Queue[string]; foreach ($e in 'Find-MissingChats', 'Repair-MissingChats') { $queue.Enqueue($e) }
    while ($queue.Count) {
        $n = $queue.Dequeue(); if ($reach.Contains($n) -or -not $allDefs.ContainsKey($n)) { continue }
        $reach[$n] = $true
        foreach ($cmd in $allDefs[$n].FindAll({ param($x) $x -is [Management.Automation.Language.CommandAst] }, $true)) { $cn = $cmd.GetCommandName(); if ($cn -and $allDefs.ContainsKey($cn) -and -not $reach.Contains($cn)) { $queue.Enqueue($cn) } }
    }
    $missingFromList = @($reach.Keys | Where-Object { $bgList -notcontains $_ })
    Assert ($missingFromList.Count -eq 0) "background list is closed: every function Find-MissingChats and Repair-MissingChats reach (transitively, src and ClaudeSwitcher.ps1) is in the list; missing: $($missingFromList -join ', ')"
    $stale = @($bgList | Where-Object { -not $reach.Contains($_) })
    Assert ($stale.Count -eq 0 -and @($bgList | Select-Object -Unique).Count -eq $bgList.Count) "background list has no stale or duplicate name: $($stale -join ', ')"
    Assert (@($bgList | Where-Object { -not $allDefs.ContainsKey($_) }).Count -eq 0) 'every name in the list is a function that exists'
    Assert (($bgList -contains 'Find-MissingChats') -and ($bgList -contains 'Repair-MissingChats')) 'the two entry points are in the list'

    # the same work in a real runspace that has only those functions
    $iss = [Management.Automation.Runspaces.InitialSessionState]::CreateDefault()
    foreach ($n in $bgList) { $body = $allDefs[$n].Body.Extent.Text; $iss.Commands.Add((New-Object Management.Automation.Runspaces.SessionStateFunctionEntry($n, $body.Substring(1, $body.Length - 2)))) }
    $rs = [runspacefactory]::CreateRunspace($iss); $rs.Open()
    function Invoke-InRunspace($script, $arg) { $ps = [powershell]::Create(); $ps.Runspace = $rs; [void]$ps.AddScript($script).AddArgument($arg); try { return @($ps.Invoke()) } finally { $ps.Dispose() } }
    try {
        $probe = @(Invoke-InRunspace 'param($a) (Get-Command -CommandType Function | Where-Object { $_.Name -in $a.Names }).Count' @{ Names = $bgList })[0]
        Assert ($probe -eq $bgList.Count) "the runspace has exactly the listed functions ($probe of $($bgList.Count))"
        Assert (-not (Get-Command Write-FileSafe -ErrorAction SilentlyContinue | Where-Object { $false }) -and @(Invoke-InRunspace 'param($a) [bool](Get-Command Test-StorageSessionSafe -ErrorAction SilentlyContinue)' $null)[0] -eq $false) 'and nothing else of the program (no storage functions)'
        $fullJson = { param($items) (@($items) | ForEach-Object { [pscustomobject]$_ } | ConvertTo-Json -Compress -Depth 4) }
        $findClaude = @{ Harness = 'claude'; Profile = $fProf; ClaudeRoots = $both; ClaudeHome = $fHome; IncludeListedElsewhere = $true }
        $inProc = @(Find-MissingChats @findClaude)
        $inRs = @(Invoke-InRunspace 'param($a) Find-MissingChats @a' $findClaude)
        Assert ($inProc.Count -ge 2 -and (& $fullJson $inProc) -ceq (& $fullJson $inRs)) "Find-MissingChats claude in a runspace gives the same items ($($inProc.Count) in-process, $($inRs.Count) in the runspace)"
        $findCodex = @{ Harness = 'codex'; Profile = $fcProf }
        $inProcC = @(Find-MissingChats @findCodex); $inRsC = @(Invoke-InRunspace 'param($a) Find-MissingChats @a' $findCodex)
        Assert ($inProcC.Count -ge 2 -and (& $fullJson $inProcC) -ceq (& $fullJson $inRsC)) "Find-MissingChats codex in a runspace gives the same items ($($inProcC.Count) / $($inRsC.Count))"
        # Repair -WhatIf in the runspace: a new orphan transcript and a new rollout without a row
        $newO = New-FindOrphan 'claude-orphan.jsonl' 1
        $cxHome = $fcHome; $newC = '019b4444-0000-7000-8000-000000000001'; $newR = New-Rollout $newC; $cxHome = $cxHomeSave2
        $idleText = '{ param($h, $p) @{ Idle = $true; Pids = @(); Reason = "" } }'
        $project = { param($res) (@($res.Results) | ForEach-Object { '{0}|{1}|{2}|{3}' -f $_.Id, $_.Status, $_.Action, $_.Reason }) -join ';' }
        $rsRepair = @(Invoke-InRunspace ('param($a) $r = Repair-MissingChats -Harness $a.Harness -Profile $a.Profile -Items $a.Items -WhatIf -IdleCheck ' + $idleText + ' -ClaudeRoots $a.Roots -ClaudeHome $a.Home; $r') @{ Harness = 'claude'; Profile = $fProf; Roots = $both; Home = $fHome; Items = @(@{ Harness = 'claude'; ProfileId = 'Default'; Id = $newO.Id; Path = $newO.Path; Reason = 'no-record'; Fixable = $true }) })[0]
        $ipRepair = Repair-MissingChats -Harness claude -Profile $fProf -Items @(@{ Harness = 'claude'; ProfileId = 'Default'; Id = $newO.Id; Path = $newO.Path; Reason = 'no-record'; Fixable = $true }) -WhatIf -IdleCheck $idle -ClaudeRoots $both -ClaudeHome $fHome
        Assert ($ipRepair.Results[0].Status -eq 'would-do' -and (& $project $rsRepair) -ceq (& $project $ipRepair)) "Repair-MissingChats -WhatIf (claude) in a runspace: $(& $project $rsRepair)"
        $rsRepairC = @(Invoke-InRunspace ('param($a) $r = Repair-MissingChats -Harness $a.Harness -Profile $a.Profile -Items $a.Items -WhatIf -IdleCheck ' + $idleText + '; $r') @{ Harness = 'codex'; Profile = $fcProf; Items = @(@{ Harness = 'codex'; ProfileId = 'Default'; Id = $newC; Path = $newR; Reason = 'no-thread-row'; Fixable = $true }) })[0]
        $ipRepairC = Repair-MissingChats -Harness codex -Profile $fcProf -Items @(@{ Harness = 'codex'; ProfileId = 'Default'; Id = $newC; Path = $newR; Reason = 'no-thread-row'; Fixable = $true }) -WhatIf -IdleCheck $idle
        Assert ($ipRepairC.Results[0].Status -eq 'would-do' -and (& $project $rsRepairC) -ceq (& $project $ipRepairC)) "Repair-MissingChats -WhatIf (codex) in a runspace: $(& $project $rsRepairC)"
    } finally { $rs.Dispose() }
} finally {
    Remove-TestTempDir $tmp
}
Write-Output 'ChatRebuild.Tests: OK'
