# Harness.ChatOps.ps1 - what the chat panel's Archive, Set parent and Merge do to the files of a Claude profile. No window:
# Ui.ChatOps.ps1 asks and shows. The parent link Claude Desktop writes in local_<id>.json is spawnedFrom.sessionId (a fork
# has forkedFromSessionId instead). Claude keeps the records of a running profile in memory and writes them back, so the
# window only calls this while the profile is closed. Uses the Storage archive; a record is never removed without a zip of
# it. ASCII only.

# ---- the tree (pure) ---------------------------------------------------------------------------------------------------------

# ChatId -> parent id, for every chat whose parent is in the list too.
function Get-ChatParentMap {
    param([array]$Rows)
    $ids = @{}; foreach ($r in @($Rows)) { if ($r) { $ids[[string]$r.Chat.ChatId] = $true } }
    $map = @{}
    foreach ($r in @($Rows)) {
        if (-not $r) { continue }
        $id = [string]$r.Chat.ChatId; $p = Get-ChatParentId $r.Chat
        if ($p -and $p -ne $id -and $ids.ContainsKey($p)) { $map[$id] = $p }
    }
    return $map
}

# The ids above this chat, nearest first. Records that already form a loop end it.
function Get-ChatAncestorIds {
    param([hashtable]$Map, [string]$ChatId)
    $seen = @{ $ChatId = $true }; $at = $ChatId
    while ($Map.ContainsKey($at) -and -not $seen.ContainsKey($Map[$at])) { $at = $Map[$at]; $seen[$at] = $true; $at }
}

# The title of a chat in the list, '' when it is not there.
function Get-ChatRowTitle {
    param([array]$Rows, [string]$ChatId)
    if (-not $ChatId) { return '' }
    return [string](@($Rows) | Where-Object { $_ -and [string]$_.Chat.ChatId -eq $ChatId } | Select-Object -First 1).Title
}

# What setting a parent changes. -ParentId '' means top level. A chosen chat whose ancestor is chosen too moves with it (a
# ticked tree keeps its shape). A parent that is the chat itself or below it is refused: it would make a loop.
function Get-ChatReparentPlan {
    param([array]$Rows, [string[]]$ChatIds, [string]$ParentId = '')
    $map = Get-ChatParentMap -Rows $Rows
    $chosen = @{}; foreach ($id in @($ChatIds)) { if ($id) { $chosen[$id] = $true } }
    $moves = New-Object Collections.Generic.List[object]; $refused = New-Object Collections.Generic.List[object]
    $current = @{}; foreach ($r in @($Rows)) { if ($r) { $current[[string]$r.Chat.ChatId] = Get-ChatParentId $r.Chat } }
    foreach ($id in @($chosen.Keys)) {
        $above = @(Get-ChatAncestorIds -Map $map -ChatId $id)
        if (@($above | Where-Object { $chosen.ContainsKey($_) }).Count) { continue }
        if ($ParentId -and ($ParentId -eq $id -or @(Get-ChatAncestorIds -Map $map -ChatId $ParentId) -contains $id)) {
            $refused.Add(@{ ChatId = $id; Reason = 'A chat cannot go under itself or under one of its own child sessions.' }); continue
        }
        if ([string]$current[$id] -eq $ParentId) { continue }
        $moves.Add(@{ ChatId = $id; ParentId = $ParentId; ParentTitle = (Get-ChatRowTitle -Rows $Rows -ChatId $ParentId) })
    }
    return @{ Moves = $moves.ToArray(); Refused = $refused.ToArray() }
}

# The chats that may become the parent of the chosen ones: not a chosen chat and not one below a chosen chat.
function Get-ChatParentCandidates {
    param([array]$Rows, [string[]]$ChatIds)
    $map = Get-ChatParentMap -Rows $Rows
    $chosen = @{}; foreach ($id in @($ChatIds)) { $chosen[$id] = $true }
    return @($Rows | Where-Object {
        $id = [string]$_.Chat.ChatId
        -not $chosen.ContainsKey($id) -and -not @(Get-ChatAncestorIds -Map $map -ChatId $id | Where-Object { $chosen.ContainsKey($_) }).Count
    })
}

# Dragged chats dropped on a row (-HitChatId) or on nothing / a group header ('' = top level).
function Get-ChatDropPlan {
    param([array]$Rows, [string[]]$ChatIds, [string]$HitChatId = '')
    $plan = Get-ChatReparentPlan -Rows $Rows -ChatIds $ChatIds -ParentId $HitChatId
    return @{ ParentId = $HitChatId; Ok = [bool]($plan.Moves.Count -and -not $plan.Refused.Count); Moves = $plan.Moves; Refused = $plan.Refused }
}

# Merge: the most recently active chat is kept, the others are archived, and their other child sessions hang under the kept
# one. A kept chat that sits below an archived one takes that one's place, so no loop can form.
function Get-ChatMergePlan {
    param([array]$Rows, [string[]]$ChatIds)
    $chosen = @($Rows | Where-Object { $ChatIds -contains [string]$_.Chat.ChatId } | Sort-Object { [double]$_.Chat.Activity }, { $_.Chat.Updated } -Descending)
    if ($chosen.Count -lt 2) { return $null }
    $keep = [string]$chosen[0].Chat.ChatId
    $old = @{}; foreach ($r in @($chosen | Select-Object -Skip 1)) { $old[[string]$r.Chat.ChatId] = $true }
    $map = Get-ChatParentMap -Rows $Rows
    $moves = New-Object Collections.Generic.List[object]
    foreach ($r in @($Rows)) {
        $id = [string]$r.Chat.ChatId; $p = [string]$map[$id]
        if ($id -ne $keep -and -not $old.ContainsKey($id) -and $p -and $old.ContainsKey($p)) { $moves.Add(@{ ChatId = $id; ParentId = $keep; ParentTitle = [string]$chosen[0].Title; After = $p }) }
    }
    $top = @(Get-ChatAncestorIds -Map $map -ChatId $keep | Where-Object { $old.ContainsKey($_) }) | Select-Object -Last 1
    if ($top) { $moves.Add(@{ ChatId = $keep; ParentId = [string]$map[$top]; ParentTitle = (Get-ChatRowTitle -Rows $Rows -ChatId ([string]$map[$top])); After = [string]$top }) }
    return @{ Keep = $chosen[0]; Older = @($chosen | Select-Object -Skip 1); Moves = $moves.ToArray() }
}

# ---- the parent key in a record ------------------------------------------------------------------------------------------------

# Where the value of a top-level key starts and ends in the JSON text, or $null when the record has no such key.
function Get-JsonTopLevelValueSpan {
    param([Parameter(Mandatory)][string]$Json, [Parameter(Mandatory)][string]$Key)
    if ($Json.IndexOf('"' + $Key + '"', [StringComparison]::Ordinal) -lt 0) { return $null }
    $tokens = [regex]::Matches($Json, '"[^"\\]*(?:\\.[^"\\]*)*"|[{}\[\],:]')
    $depth = 0
    for ($i = 0; $i -lt $tokens.Count; $i++) {
        $t = $tokens[$i].Value
        if ($t -eq '{' -or $t -eq '[') { $depth++ }
        elseif ($t -eq '}' -or $t -eq ']') { $depth-- }
        elseif ($depth -eq 1 -and $t -ceq ('"' + $Key + '"') -and $tokens[$i + 1].Value -eq ':') {
            $nest = 0
            for ($j = $i + 2; $j -lt $tokens.Count; $j++) {
                $v = $tokens[$j].Value
                if ($v -eq '{' -or $v -eq '[') { $nest++ } elseif ($v -eq '}' -or $v -eq ']') { if (-not $nest) { break }; $nest-- } elseif ($v -eq ',' -and -not $nest) { break }
            }
            $start = $tokens[$i + 1].Index + 1; while ([char]::IsWhiteSpace($Json[$start])) { $start++ }
            $end = $tokens[$j].Index; while ([char]::IsWhiteSpace($Json[$end - 1])) { $end-- }
            return @{ Start = $start; Length = $end - $start }
        }
    }
    return $null
}

# The record text with its parent set (-ParentId '' = top level). Only the parent link changes; every other byte stays. The
# title inside the link is the parent's ('' when it is not known): it is what Claude shows for the link.
function Set-ChatParentText {
    param([Parameter(Mandatory)][string]$Json, [string]$ParentId = '', [string]$ParentTitle = '')
    if (-not $ParentId) { return (Remove-JsonTopLevelKeys $Json @('spawnedFrom', 'forkedFromSessionId')) }
    $span = Get-JsonTopLevelValueSpan -Json $Json -Key 'spawnedFrom'
    $old = $(if ($span) { $Json.Substring($span.Start, $span.Length) } else { '' })
    $link = $null
    if ($old.StartsWith('{')) {
        $link = Set-JsonTopLevelString $old 'sessionId' $ParentId
        if ($link) { $link = Remove-JsonTopLevelKeys $link @('userFork') }   # it is no longer the fork the user made
        $had = $(if ($link) { Get-JsonTopLevelValueSpan -Json $link -Key 'title' })
        if ($had) { $link = $link.Substring(0, $had.Start) + (ConvertTo-Json $ParentTitle -Compress) + $link.Substring($had.Start + $had.Length) }
    }
    if (-not $link) { $link = [ordered]@{ sessionId = $ParentId; sideSession = $true; title = $ParentTitle } | ConvertTo-Json -Compress }
    if ($span) { return $Json.Substring(0, $span.Start) + $link + $Json.Substring($span.Start + $span.Length) }
    $close = $Json.LastIndexOf('}')
    $before = $close - 1; while ([char]::IsWhiteSpace($Json[$before])) { $before-- }
    $comma = $(if ($Json[$before] -eq '{') { '' } else { ',' })
    return $Json.Substring(0, $before + 1) + $comma + '"spawnedFrom":' + $link + $Json.Substring($before + 1)
}

# Rewrites one record through a temporary file. Nothing is written when the record changed while it was being edited.
# -BeforeReplace is a hook for tests.
function Set-ChatRecordParent {
    param([Parameter(Mandatory)][string]$Path, [string]$ParentId = '', [string]$ParentTitle = '', [scriptblock]$BeforeReplace)
    $bytes = [IO.File]::ReadAllBytes($Path)
    $bom = ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF)
    $utf8 = New-Object Text.UTF8Encoding($false)
    $text = $utf8.GetString($bytes, $(if ($bom) { 3 } else { 0 }), $bytes.Length - $(if ($bom) { 3 } else { 0 }))
    $new = Set-ChatParentText -Json $text -ParentId $ParentId -ParentTitle $ParentTitle
    if ($new -ceq $text) { return }
    $tmp = $Path + '.tmp-' + [guid]::NewGuid().ToString('N')
    try {
        [IO.File]::WriteAllText($tmp, $new, (New-Object Text.UTF8Encoding($bom)))
        if ($BeforeReplace) { & $BeforeReplace $Path }
        if ([Convert]::ToBase64String([IO.File]::ReadAllBytes($Path)) -cne [Convert]::ToBase64String($bytes)) { throw 'The chat changed while it was being edited; it was left as it is.' }
        [IO.File]::Replace($tmp, $Path, [NullString]::Value)
    } finally { if ([IO.File]::Exists($tmp)) { [IO.File]::Delete($tmp) } }
}

# Every record of a chat in a profile's session folder (an earlier copy can sit under a second account).
function Get-ChatRecordPaths {
    param([Parameter(Mandatory)][string]$SessionRoot, [Parameter(Mandatory)][string]$ChatId)
    if (-not [IO.Directory]::Exists($SessionRoot)) { return }
    foreach ($account in [IO.Directory]::GetDirectories($SessionRoot)) {
        foreach ($org in [IO.Directory]::GetDirectories($account)) {
            $file = Join-Path $org ($ChatId + '.json')
            if ([IO.File]::Exists($file)) { $file }
        }
    }
}

# ---- archiving -----------------------------------------------------------------------------------------------------------------

# The transcript ids that records outside -Skip still use, over every Claude profile.
function Get-ChatTranscriptUsers {
    param([Parameter(Mandatory)]$Roots, [hashtable]$Skip = @{})
    $used = @{}
    foreach ($p in @($Roots.ClaudeProfiles)) {
        if (-not [IO.Directory]::Exists([string]$p.SessionRoot)) { continue }
        foreach ($f in [IO.Directory]::GetFiles([string]$p.SessionRoot, 'local_*.json', 'AllDirectories')) {
            if ($Skip.ContainsKey($f)) { continue }
            $cli = [string](Read-StorageLocalMeta -Path $f)['cli']
            if ($cli) { $used[$cli] = [string]$p.Name }
        }
    }
    return $used
}

# One chat of one profile as a Storage session: its records, and its transcript unless another chat still uses it.
function New-ChatStorageSession {
    param([Parameter(Mandatory)]$Roots, [Parameter(Mandatory)]$Profile, [Parameter(Mandatory)][string]$ChatId, [Parameter(Mandatory)][string[]]$Records, [hashtable]$Used = @{})
    $meta = Read-StorageLocalMeta -Path $Records[0]
    $cli = [string]$meta['cli']
    $id = $(if ($cli) { $cli } else { $ChatId })
    $shared = [bool]($cli -and $Used.ContainsKey($cli))
    $b = New-StorageSessionBuilder -Harness 'claude' -Id $id -Tag $(if ($shared) { $Profile.Id + '/' + $ChatId } else { '' })
    foreach ($r in $Records) { $f = New-Object IO.FileInfo $r; Add-StoragePart -List $b.Parts -Role 'profile-meta' -Path $r -Bytes $f.Length -Ticks $f.LastWriteTimeUtc.Ticks -ProfileId $Profile.Id }
    if ($cli -and -not $shared -and [IO.Directory]::Exists([string]$Roots.ClaudeProjects)) {
        foreach ($slug in [IO.Directory]::GetDirectories([string]$Roots.ClaudeProjects)) {
            $jsonl = Join-Path $slug ($cli + '.jsonl')
            if ([IO.File]::Exists($jsonl)) { $f = New-Object IO.FileInfo $jsonl; Add-StoragePart -List $b.Parts -Role 'transcript' -Path $jsonl -Bytes $f.Length -Ticks $f.LastWriteTimeUtc.Ticks }
            $dir = Join-Path $slug $cli
            if ([IO.Directory]::Exists($dir)) { $m = Measure-StorageDir -Path $dir; Add-StoragePart -List $b.Parts -Role 'cli-dir' -Path $dir -Bytes $m.Bytes -Kind 'dir' -Files $m.Files -Ticks $m.NewestTicks }
        }
    }
    $b.Profiles[$Profile.Id] = $Profile.Name
    $b.RefTitle = [string]$meta['title']; $b.Cwd = [string]$meta['cwd']
    if ($meta['activity']) { $b.Activity = [long]$meta['activity'] }
    return (ConvertTo-StorageSession -Builder $b -Now ([DateTime]::UtcNow))
}

# Archives these chats of a profile with the Storage archive. -Request: Roots, Profile (@{ Id; Name; SessionRoot }), ChatIds,
# Target, MachineId, Running. A chat just used is archived too (the user named it). Returns @{ ChatId; Ok; Reason } each.
function Invoke-ChatArchive {
    param([Parameter(Mandatory)]$Request, $Progress, $CancelToken, [scriptblock]$LockProbe)
    $records = @{}; $skip = @{}
    foreach ($id in @($Request.ChatIds)) {
        $records[$id] = @(Get-ChatRecordPaths -SessionRoot $Request.Profile.SessionRoot -ChatId $id)
        foreach ($r in $records[$id]) { $skip[$r] = $true }
    }
    $used = Get-ChatTranscriptUsers -Roots $Request.Roots -Skip $skip
    foreach ($id in @($Request.ChatIds)) {
        if ($CancelToken -and $CancelToken['Cancel']) { break }
        $row = @{ ChatId = $id; Ok = $false; Reason = '' }
        try {
            if (-not $records[$id].Count) { throw 'Its file is already gone.' }
            $s = New-ChatStorageSession -Roots $Request.Roots -Profile $Request.Profile -ChatId $id -Records $records[$id] -Used $used
            $a = @{ Sessions = @($s); Target = $Request.Target; Roots = $Request.Roots; MachineId = $Request.MachineId; Running = $Request.Running; IncludeRecent = @($s.Key) }
            if ($LockProbe) { $a['LockProbe'] = $LockProbe }
            $done = @(Invoke-StorageArchive @a)[0]
            $row.Ok = [bool]$done.Ok -and -not @(Get-ChatRecordPaths -SessionRoot $Request.Profile.SessionRoot -ChatId $id).Count
            $row.Reason = (@([string]$done.Reason) + @($done.Warnings) | Where-Object { $_ }) -join ' '
        } catch { $row.Reason = $_.Exception.Message }
        $row
        if ($Progress) { $Progress['Done'] = [int]$Progress['Done'] + 1 }
    }
}

# Writes the parent links. A move with After (Merge) happens only when that chat was really archived.
function Invoke-ChatReparent {
    param([Parameter(Mandatory)][string]$SessionRoot, [array]$Moves, [hashtable]$Archived = @{}, $Progress)
    foreach ($m in @($Moves)) {
        if (-not $m) { continue }
        $row = @{ ChatId = [string]$m.ChatId; Ok = $false; Reason = '' }
        if ($m.After -and -not $Archived.ContainsKey([string]$m.After)) { $row.Reason = 'The chat above it was not archived, so it stays where it is.' }
        else {
            try {
                $paths = @(Get-ChatRecordPaths -SessionRoot $SessionRoot -ChatId $m.ChatId)
                if (-not $paths.Count) { throw 'Its file is gone.' }
                foreach ($p in $paths) { Set-ChatRecordParent -Path $p -ParentId ([string]$m.ParentId) -ParentTitle ([string]$m.ParentTitle) }
                $row.Ok = $true
            } catch { $row.Reason = $_.Exception.Message }
        }
        $row
        if ($Progress) { $Progress['Done'] = [int]$Progress['Done'] + 1 }
    }
}

# The whole of one action: archive, then re-parent. Runs in a background job.
function Invoke-ChatOps {
    param([Parameter(Mandatory)]$Request, $Progress, $CancelToken, [scriptblock]$LockProbe)
    $archived = @()
    if (@($Request.ChatIds).Count) { $archived = @(Invoke-ChatArchive -Request $Request -Progress $Progress -CancelToken $CancelToken -LockProbe $LockProbe) }
    $gone = @{}; foreach ($r in $archived) { if ($r.Ok) { $gone[$r.ChatId] = $true } }
    $moved = @(Invoke-ChatReparent -SessionRoot $Request.Profile.SessionRoot -Moves $Request.Moves -Archived $gone -Progress $Progress)
    return @{ Archived = $archived; Moved = $moved }
}
