# Harness.ChatMerge.ps1 - Merge content: several chats of one Claude profile become one new chat, either by joining their
# transcripts or by opening it with a summary of each. The originals go to the Storage archive after the new chat is written
# and checked. The transcript format is Claude Code's own and is not documented: a message line starts with "parentUuid"
# and the lines hang together by uuid; everything else (titles, requests, snapshots) belongs to one file and is left out.
# Needs Harness.ChatOps, the Storage files and Remove-JsonTopLevelKeys / Set-JsonTopLevelString. ASCII only.

function Get-ChatJsonParser {
    Add-Type -AssemblyName System.Web.Extensions
    $js = New-Object System.Web.Script.Serialization.JavaScriptSerializer
    $js.MaxJsonLength = [int]::MaxValue
    $js.RecursionLimit = 500
    return $js
}

# The tool call ids a parsed message line holds: @{ Uses; Results }.
function Get-ChatLineTools {
    param($Parsed)
    $uses = @(); $results = @()
    if ($Parsed.ContainsKey('message') -and $Parsed['message'] -is [Collections.IDictionary] -and $Parsed['message']['content'] -is [array]) {
        foreach ($b in $Parsed['message']['content']) {
            if ($b -isnot [Collections.IDictionary]) { continue }
            if ($b['type'] -eq 'tool_use') { $uses += [string]$b['id'] } elseif ($b['type'] -eq 'tool_result') { $results += [string]$b['tool_use_id'] }
        }
    }
    return @{ Uses = $uses; Results = $results }
}

# The messages Claude would still load from one transcript: those after its last compaction (the earlier ones are only in
# the archive), without sub-agent side chains. Returns @{ Line; Uuid; Parent; Session; Uses; Results } in file order.
function Read-ChatMessages {
    param([Parameter(Mandatory)][string]$Path)
    $js = Get-ChatJsonParser
    $list = New-Object Collections.Generic.List[object]
    foreach ($line in [IO.File]::ReadLines($Path, [Text.Encoding]::UTF8)) {
        if (-not $line.StartsWith('{"parentUuid":', [StringComparison]::Ordinal)) { continue }
        try { $o = $js.DeserializeObject($line) } catch { continue }
        if (-not $o['uuid'] -or $o['isSidechain']) { continue }
        if ($o['type'] -eq 'system' -and $o['subtype'] -eq 'compact_boundary') { $list.Clear(); continue }
        $tools = Get-ChatLineTools -Parsed $o
        $list.Add(@{ Line = $line; Uuid = [string]$o['uuid']; Parent = [string]$o['parentUuid']; Session = [string]$o['sessionId']; Uses = $tools.Uses; Results = $tools.Results })
    }
    return $list.ToArray()
}

# Joins message lists (oldest chat first) into one transcript of session -SessionId. A line already taken from an earlier
# chat (a fork shares its history) is not repeated, and a tool call without its result (or the other way round) is left out.
# A line whose parent is not among the lines of its own chat is hung under the line before it, so there is one root.
function Join-ChatTranscripts {
    param([Parameter(Mandatory)][array]$Chats, [Parameter(Mandatory)][string]$SessionId)
    $out = New-Object Collections.Generic.List[string]
    $taken = @{}; $tail = ''
    $first = [regex]'^\{"parentUuid":(null|"[^"]*")'
    foreach ($chat in $Chats) {
        $mine = @(@($chat) | Where-Object { $_ -and -not $taken.ContainsKey($_.Uuid) })
        $uses = @{}; $results = @{}
        foreach ($m in $mine) { foreach ($id in $m.Uses) { $uses[$id] = $true }; foreach ($id in $m.Results) { $results[$id] = $true } }
        $own = @{}
        foreach ($m in $mine) {
            if ($taken.ContainsKey($m.Uuid)) { continue }
            if (@($m.Uses | Where-Object { -not $results.ContainsKey($_) }).Count -or @($m.Results | Where-Object { -not $uses.ContainsKey($_) }).Count) { continue }
            $parent = $(if ($m.Parent -and $own.ContainsKey($m.Parent)) { $m.Parent } else { $tail })
            $line = $first.Replace($m.Line, '{"parentUuid":' + $(if ($parent) { '"' + $parent + '"' } else { 'null' }), 1)
            if ($m.Session) { $line = $line.Replace('"sessionId":"' + $m.Session + '"', '"sessionId":"' + $SessionId + '"').Replace('"session_id":"' + $m.Session + '"', '"session_id":"' + $SessionId + '"') }
            $out.Add($line)
            $own[$m.Uuid] = $true; $taken[$m.Uuid] = $true; $tail = $m.Uuid
        }
    }
    return $out.ToArray()
}

# The checker: one root, every parent resolves, no uuid twice, every tool call has its result, one session id.
function Test-ChatTranscript {
    param([AllowEmptyCollection()][array]$Lines, [Parameter(Mandatory)][string]$SessionId)
    $js = Get-ChatJsonParser
    $problems = New-Object Collections.Generic.List[string]
    $seen = @{}; $uses = @{}; $results = @{}; $roots = 0; $n = 0
    foreach ($line in $Lines) {
        try { $o = $js.DeserializeObject($line) } catch { $problems.Add('a line is not JSON'); continue }
        if ([string]$o['sessionId'] -ne $SessionId) { $problems.Add('a line has another session id') }
        if (-not $o['uuid']) { continue }
        $n++
        if ($seen.ContainsKey([string]$o['uuid'])) { $problems.Add('a uuid is used twice') }
        if (-not $o['parentUuid']) { $roots++ } elseif (-not $seen.ContainsKey([string]$o['parentUuid'])) { $problems.Add('a parent does not resolve') }
        $seen[[string]$o['uuid']] = $true
        $t = Get-ChatLineTools -Parsed $o
        foreach ($id in $t.Uses) { $uses[$id] = $true }
        foreach ($id in $t.Results) { if (-not $uses.ContainsKey($id)) { $problems.Add('a tool result comes without its call') }; $results[$id] = $true }
    }
    if (@($uses.Keys | Where-Object { -not $results.ContainsKey($_) }).Count) { $problems.Add('a tool call has no result') }
    if ($n -and $roots -ne 1) { $problems.Add("$roots roots") }
    if (-not $n) { $problems.Add('no message') }
    return @($problems | Select-Object -Unique)
}

# The one opening message of a summary chat. -Like is a message line of the newest chat, for the fields Claude Code writes.
function New-ChatOpeningLine {
    param([Parameter(Mandatory)][string]$SessionId, [Parameter(Mandatory)][string]$Text, [string]$Cwd, [string]$Like)
    $from = $(if ($Like) { (Get-ChatJsonParser).DeserializeObject($Like) } else { @{} })
    $line = [ordered]@{ parentUuid = $null; isSidechain = $false; userType = 'external'; cwd = $Cwd; sessionId = $SessionId }
    foreach ($k in 'version', 'gitBranch', 'entrypoint') { if ($from[$k]) { $line[$k] = [string]$from[$k] } }
    $line['type'] = 'user'; $line['message'] = [ordered]@{ role = 'user'; content = $Text }
    $line['uuid'] = [guid]::NewGuid().ToString(); $line['timestamp'] = [DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ss.fffZ')
    return ($line | ConvertTo-Json -Compress -Depth 5)
}

function Get-ChatSummaryMessage {
    param([Parameter(Mandatory)][array]$Summaries)
    $blocks = @($Summaries | ForEach-Object { "## {0} ({1})`n`n{2}" -f $_.Title, $_.Date, ([string]$_.Text).Trim() })
    return ("Context from earlier sessions:`n`n" + ($blocks -join "`n`n"))
}

# The record of the new chat: the newest chat's, with new ids and title and without what belongs to the old conversation.
# The optional -Cwd (sets cwd and originCwd), -CreatedAt, -LastActivityAt (instead of now), both in ms, and -DropKeys (more keys to take away)
# are for a record made for a chat that exists on disk only (Harness.ChatRebuild.ps1); a merge does not pass them.
function New-ChatMergedRecord {
    param([Parameter(Mandatory)][string]$Json, [Parameter(Mandatory)][string]$ChatId, [Parameter(Mandatory)][string]$SessionId, [Parameter(Mandatory)][string]$Title, [string]$ParentId = '', [string]$ParentTitle = '',
          [string]$Cwd, [Nullable[long]]$CreatedAt = $null, [Nullable[long]]$LastActivityAt = $null, [string[]]$DropKeys)
    $extraKeys = @($DropKeys | Where-Object { $_ }); if ($null -ne $CreatedAt) { $extraKeys += 'createdAt' }
    $text = Remove-JsonTopLevelKeys $Json (@('previousTitles', 'priorCliSessionIds', 'priorCliSessionLeftAt', 'cliSessionIdsLeftSinceAnswer', 'lastAssistantCliSessionId', 'lastAssistantUuid', 'bridgeSessionIds',
        'forkedFromSessionId', 'forkedAtMessageUuid', 'spawnedFrom', 'startChain', 'turnOpenAt', 'lastTurnEdgeAt', 'interruptedByQuitAt', 'interruptedAwaitingPerson', 'interruptedUnseenResume', 'interruptedByQuitFor',
        'interruptedAgentsOnly', 'interruptedAtPermissionsCard', 'crashCutAgents', 'pendingSystemReminder', 'queuedSideSessionNotes', 'sideSessionNotes', 'peerReceipts', 'rewindEdges', 'transcriptModelStates',
        'postTurnSummary', 'postTurnSummaryFor', 'turnWrapUp', 'lastTurnReport', 'standingAsk', 'backgroundTaskSuggestions', 'resolvedBackgroundTaskSuggestions', 'error', 'errorAt', 'queryCrashes', 'isArchived', 'lastActivityAt') + $extraKeys)
    foreach ($pair in @(@('sessionId', $ChatId), @('cliSessionId', $SessionId), @('title', $Title))) {
        $next = Set-JsonTopLevelString $text $pair[0] $pair[1]
        if (-not $next) { throw "The record of the newest chat has no $($pair[0])." }
        $text = $next
    }
    $added = ''
    if ($Cwd) {
        foreach ($key in 'cwd', 'originCwd') {
            $next = Set-JsonTopLevelString $text $key $Cwd
            if ($next) { $text = $next } else { $added += ',"' + $key + '":' + (ConvertTo-Json $Cwd -Compress) }
        }
    }
    if ($null -ne $CreatedAt) { $added += ',"createdAt":' + [long]$CreatedAt }
    $activity = $(if ($null -ne $LastActivityAt) { [long]$LastActivityAt } else { [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds() })
    $text = $text.Substring(0, $text.LastIndexOf('}')).TrimEnd() + ',"isArchived":false,"lastActivityAt":' + $activity + $added + '}'
    if ($ParentId) { $text = Set-ChatParentText -Json $text -ParentId $ParentId -ParentTitle $ParentTitle }
    return $text
}

# The records and the transcript of each chosen chat. Throws when one is missing: a merge takes all of them or none.
function Get-ChatMergeSources {
    param([Parameter(Mandatory)]$Request)
    foreach ($id in @($Request.ChatIds)) {
        $records = @(Get-ChatRecordPaths -SessionRoot $Request.Profile.SessionRoot -ChatId $id)
        if (-not $records.Count) { throw "$id has no record any more." }
        $s = New-ChatStorageSession -Roots $Request.Roots -Profile $Request.Profile -ChatId $id -Records $records
        $transcript = @($s.Parts | Where-Object { $_.Role -eq 'transcript' } | Sort-Object MTimeTicks -Descending)[0]
        if (-not $transcript) { throw "'$($s.Title)' has no transcript on this computer." }
        @{ ChatId = $id; Session = $s; Record = $records[0]; Transcript = [string]$transcript.Path }
    }
}

# The first step of the summary way: one summary per chat with the Storage summarizer (it sends the redacted transcript to a
# provider; the window asked). It only reads the chats, so the app may stay open. -Runner is for tests.
function Invoke-ChatSummaries {
    param([Parameter(Mandatory)]$Request, $Progress, $CancelToken, [scriptblock]$Runner, [string[]]$Available)
    $sources = @(Get-ChatMergeSources -Request $Request)
    $a = @{ Sessions = @($sources | ForEach-Object { $_.Session }); Target = $Request.Target; Confirmed = $true; MachineId = $Request.MachineId
            IncludeRecent = @($sources | ForEach-Object { $_.Session.Key }); Progress = $Progress; CancelToken = $CancelToken }
    if ($Runner) { $a['Runner'] = $Runner }
    if ($Available) { $a['Available'] = $Available }
    $done = @(Invoke-StorageSummarize @a)
    if ($done.Count -ne $sources.Count) { throw 'Summarizing was stopped; nothing was merged.' }
    for ($i = 0; $i -lt $sources.Count; $i++) {
        $s = $sources[$i].Session
        if (-not $done[$i].Ok) { throw "'$($s.Title)' could not be summarized: $($done[$i].Reason)" }
        $text = [IO.File]::ReadAllText([string]$done[$i].Path, [Text.Encoding]::UTF8)
        $at = $text.IndexOf("- Summarized with:")
        if ($at -ge 0) { $text = $text.Substring($text.IndexOf("`n", $at) + 1) }   # the file's own header is replaced by the heading below
        $date = $(if ($s.LastActivity) { [DateTimeOffset]::FromUnixTimeMilliseconds([long]$s.LastActivity).LocalDateTime.ToString('yyyy-MM-dd') } else { '' })
        @{ ChatId = $sources[$i].ChatId; Title = $s.Title; Date = $date; Text = $text.Trim() }
    }
}

# Writes the new chat, checks it, then archives the originals and moves their child sessions under the new one.
# -Request: Roots, Profile, ChatIds (oldest first), Mode (append|summary), Summaries, Title, ParentId, Children
# (@{ ChatId; Parent }), Target, MachineId, Running. Nothing is changed when a chat cannot be archived or the check fails.
function Invoke-ChatContentMerge {
    param([Parameter(Mandatory)]$Request, $Progress, $CancelToken, [scriptblock]$LockProbe)
    $sources = @(Get-ChatMergeSources -Request $Request)
    foreach ($src in $sources) {
        $g = @{ Session = $src.Session; Running = $Request.Running; IncludeRecent = $true }
        if ($LockProbe) { $g['LockProbe'] = $LockProbe }
        $safe = Test-StorageSessionSafe @g
        if (-not $safe.Safe) { throw "'$($src.Session.Title)' cannot be archived now, so nothing was merged. $($safe.Reason)" }
    }
    $newest = $sources[-1]
    $session = [guid]::NewGuid().ToString()
    $chatId = 'local_' + [guid]::NewGuid().ToString()
    if ($Request.Mode -eq 'append') {
        $lines = @(Join-ChatTranscripts -SessionId $session -Chats @($sources | ForEach-Object { , @(Read-ChatMessages -Path $_.Transcript) }))
    } else {
        $like = @(Read-ChatMessages -Path $newest.Transcript) | Select-Object -Last 1
        $lines = @(New-ChatOpeningLine -SessionId $session -Text (Get-ChatSummaryMessage -Summaries $Request.Summaries) -Cwd ([string]$newest.Session.Cwd) -Like ([string]$like.Line))
    }
    $problems = @(Test-ChatTranscript -Lines $lines -SessionId $session)
    if ($problems.Count) { throw ('The merged transcript did not pass the check, so nothing was changed: ' + ($problems -join ', ') + '.') }
    $record = New-ChatMergedRecord -Json ([IO.File]::ReadAllText($newest.Record, [Text.Encoding]::UTF8)) -ChatId $chatId -SessionId $session -Title ([string]$Request.Title) -ParentId ([string]$Request.ParentId) -ParentTitle ([string]$Request.ParentTitle)
    $project = Split-Path -Parent $newest.Transcript
    $title = [ordered]@{ type = 'custom-title'; customTitle = [string]$Request.Title; sessionId = $session } | ConvertTo-Json -Compress
    # transcript, sidecar folders, then the record last (Claude lists a chat only once it is there), as one unit: a failure takes them all back
    $txn = New-ChatWriteTxn -Op 'chat-merge'
    try {
        [void](Write-FileSafe -Path (Join-Path $project ($session + '.jsonl')) -Text (((@($lines) + $title) -join "`n") + "`n") -Txn $txn)
        $sidecar = Copy-ChatMergeSidecars -Sources $sources -NewSessionDir (Join-Path $project $session) -Txn $txn
        [void](Write-FileSafe -Path (Join-Path (Split-Path -Parent $newest.Record) ($chatId + '.json')) -Text $record -Txn $txn)
        Complete-ChatWriteTxn -Txn $txn
    } catch {
        $stuck = @(Undo-ChatWriteTxn -Txn $txn)
        if ($stuck.Count) { throw ("$($_.Exception.Message) (could not take back: $($stuck -join ', '))") }
        throw
    }
    $archived = @(Invoke-ChatArchive -Request $Request -Progress $Progress -CancelToken $CancelToken -LockProbe $LockProbe)
    $gone = @{}; foreach ($r in $archived) { if ($r.Ok) { $gone[$r.ChatId] = $true } }
    $moves = @($Request.Children | Where-Object { $_ } | ForEach-Object { @{ ChatId = $_.ChatId; ParentId = $chatId; ParentTitle = [string]$Request.Title; After = $_.Parent } })
    $moved = @(Invoke-ChatReparent -SessionRoot $Request.Profile.SessionRoot -Moves $moves -Archived $gone -Progress $Progress)
    return @{ NewId = $chatId; SessionId = $session; Archived = $archived; Moved = $moved; Sidecar = $sidecar; SidecarNote = 'paths inside the transcript still point at the original chats' }
}

# Copies every file under each source's <session>\ folder (subagents, tool results...) into the new chat's folder, keeping its relative
# path. Sources go oldest first; when a later source has a file with the same relative path, that file gets its session id's first 8
# characters as a prefix. Links are not followed. Paths written inside the transcript are not rewritten.
function Copy-ChatMergeSidecars {
    param([Parameter(Mandatory)][array]$Sources, [Parameter(Mandatory)][string]$NewSessionDir, $Txn)
    $copied = 0; $renamed = 0
    foreach ($src in $Sources) {
        $id = [IO.Path]::GetFileNameWithoutExtension([string]$src.Transcript)
        $dir = Join-Path (Split-Path -Parent ([string]$src.Transcript)) $id
        if (-not (Test-Path -LiteralPath $dir -PathType Container) -or ((Get-Item -LiteralPath $dir).Attributes -band [IO.FileAttributes]::ReparsePoint)) { continue }
        $base = $dir.TrimEnd('\') + '\'
        foreach ($f in @(Get-ClaudeFolderFiles -Dir $dir)) {
            $rel = $f.FullName.Substring($base.Length)
            $dest = Join-Path $NewSessionDir $rel
            if (Test-Path -LiteralPath $dest) {
                $dest = Join-Path (Split-Path -Parent $dest) ($id.Substring(0, [Math]::Min(8, $id.Length)) + '-' + (Split-Path -Leaf $dest))
                $renamed++
            }
            [void](Write-FileSafe -Path $dest -FromFile $f.FullName -Txn $Txn)
            $copied++
        }
    }
    return @{ Copied = $copied; Renamed = $renamed }
}

# Which chats go in what order, the new title, where the new chat hangs and which child sessions follow it (pure).
function Get-ChatContentMergePlan {
    param([array]$Rows, [string[]]$ChatIds)
    $chosen = @($Rows | Where-Object { $ChatIds -contains [string]$_.Chat.ChatId } | Sort-Object { [double]$_.Chat.Activity }, { $_.Chat.Updated })
    if ($chosen.Count -lt 2) { return $null }
    $ids = @{}; foreach ($r in $chosen) { $ids[[string]$r.Chat.ChatId] = $true }
    $map = Get-ChatParentMap -Rows $Rows
    $parent = [string](@(Get-ChatAncestorIds -Map $map -ChatId ([string]$chosen[-1].Chat.ChatId) | Where-Object { -not $ids.ContainsKey($_) }) | Select-Object -First 1)
    # a child session that is also above the new chat stays where it is: moving it under the new chat would make a loop
    $above = @{}; if ($parent) { $above[$parent] = $true; foreach ($a in @(Get-ChatAncestorIds -Map $map -ChatId $parent)) { $above[$a] = $true } }
    $children = @($Rows | ForEach-Object { $id = [string]$_.Chat.ChatId; $p = [string]$map[$id]; if ($p -and $ids.ContainsKey($p) -and -not $ids.ContainsKey($id) -and -not $above.ContainsKey($id)) { @{ ChatId = $id; Parent = $p } } })
    return @{ Rows = $chosen; ChatIds = @($chosen | ForEach-Object { [string]$_.Chat.ChatId }); Title = ('{0} (merged)' -f $chosen[-1].Title); ParentId = $parent; ParentTitle = (Get-ChatRowTitle -Rows $Rows -ChatId $parent); Children = $children }
}
