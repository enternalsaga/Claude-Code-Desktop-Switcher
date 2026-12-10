# Harness.ChatRebuild.ps1 - make chats visible again when their files are still on disk but the app lists nothing (write side).
#   claude : recreate a minimal Desktop record (local_*.json) for a transcript that no profile lists.
#   codex  : register a rollout that has no thread row (through the app-server, never SQLite), and add missing session_index.jsonl lines.
# Every write goes through Write-FileSafe (and a transaction for Claude), nothing is written while the profile runs, and nothing here
# throws. The diagnosis ("why is this chat missing") is made by the UI; this file only fixes what it was asked to. Needs
# Harness.SafeWrite.ps1, Harness.ProfileGuard.ps1, Harness.ChatMerge.ps1 and Harness.Codex.Chats.ps1. ASCII only.

# The reasons this code knows how to fix, per harness.
function Get-RebuildFixableReasons {
    param([string]$Harness)
    switch ($Harness) {
        'claude' { return @('no-record') }
        'codex' { return @('no-thread-row', 'not-in-session-index') }
        default { return @() }
    }
}

# One field of an item, whether it is a hashtable or an object. $null when there is none.
function Get-RebuildItemField {
    param($Item, [string]$Name)
    if ($null -eq $Item) { return $null }
    if ($Item -is [Collections.IDictionary]) { return $Item[$Name] }
    if ($Item.PSObject.Properties[$Name]) { return $Item.$Name }
    return $null
}

function New-RebuildResult {
    param($Id, $Path, [string]$Action = 'none', [string]$Status, [string]$Reason = '', $NewChatId = $null)
    return @{ Id = $Id; Path = $Path; Action = $Action; Status = $Status; Reason = $Reason; NewChatId = $NewChatId }
}

# Fixes what the diagnosis found. Items are @{ Harness; ProfileId; Id; Path; Reason; Fixable }. Returns
#   @{ Ok = [bool]; Refused = '' | 'profile-running' | 'no-account-folder'; Results = @(@{ Id; Path; Action; Status; Reason; NewChatId }) }
# with Status done | would-do | skipped | failed, in the order of the items. While the profile runs (or cannot be checked) the whole call is
# refused and nothing is written, -WhatIf included. -WhatIf writes nothing and says what would be done. -IdleCheck is for tests.
function Repair-MissingChats {
    param([Parameter(Mandatory)][string]$Harness, $Profile, $Items, [switch]$WhatIf,
          [scriptblock]$IdleCheck = { param($h, $p) Test-ProfileIdle -Harness $h -Profile $p }, [string[]]$ClaudeRoots, [string]$ClaudeHome)
    $list = @($Items | Where-Object { $null -ne $_ })
    $skip = { param($it, $why) New-RebuildResult -Id (Get-RebuildItemField $it 'Id') -Path (Get-RebuildItemField $it 'Path') -Status 'skipped' -Reason $why }
    try {
        if ($Harness -notin 'claude', 'codex') { return @{ Ok = $false; Refused = ''; Results = @($list | ForEach-Object { & $skip $_ 'unsupported-harness' }) } }
        $idle = $null; try { $idle = & $IdleCheck $Harness $Profile } catch { }
        if (-not $idle -or -not $idle.Idle) { return @{ Ok = $false; Refused = 'profile-running'; Results = @($list | ForEach-Object { & $skip $_ 'profile-running' }) } }
        $fixable = Get-RebuildFixableReasons -Harness $Harness
        $todo = @($list | Where-Object { (Get-RebuildItemField $_ 'Fixable') -eq $true -and $fixable -contains [string](Get-RebuildItemField $_ 'Reason') })
        $done = @{}; $refused = ''
        if ($todo.Count) {
            $outcome = $null
            try {
                $call = @{ Profile = $Profile; Items = $todo; WhatIf = $WhatIf.IsPresent }
                if ($Harness -eq 'claude' -and $PSBoundParameters.ContainsKey('ClaudeRoots')) { $call['Roots'] = $ClaudeRoots }   # the session roots to check for 'already listed' (default: every profile's)
                if ($Harness -eq 'claude' -and $PSBoundParameters.ContainsKey('ClaudeHome')) { $call['ClaudeHome'] = $ClaudeHome }
                $outcome = $(if ($Harness -eq 'claude') { Repair-ClaudeMissingChats @call } else { Repair-CodexMissingThreads @call })
                $refused = [string]$outcome.Refused
                $got = @($outcome.Results); for ($k = 0; $k -lt $todo.Count -and $k -lt $got.Count; $k++) { $done[$todo[$k]] = $got[$k] }   # one result per item, in the order given
            } catch {
                $msg = $_.Exception.Message
                foreach ($it in $todo) { $done[$it] = New-RebuildResult -Id (Get-RebuildItemField $it 'Id') -Path (Get-RebuildItemField $it 'Path') -Status 'failed' -Reason $msg }
            }
        }
        $results = @(foreach ($it in $list) {
            if ($done.ContainsKey($it)) { $done[$it] } else { & $skip $it ([string](Get-RebuildItemField $it 'Reason')) }
        })
        $failed = @($results | Where-Object { $_.Status -eq 'failed' }).Count
        return @{ Ok = ($refused -eq '' -and $failed -eq 0); Refused = $refused; Results = $results }
    } catch {
        $msg = $_.Exception.Message
        return @{ Ok = $false; Refused = ''; Results = @($list | ForEach-Object { New-RebuildResult -Id (Get-RebuildItemField $_ 'Id') -Path (Get-RebuildItemField $_ 'Path') -Status 'failed' -Reason $msg }) }
    }
}

# ---- Claude: recreate the Desktop record of a transcript that no profile lists -------------------------------------------------------

# The first sentence of a text, at most 80 characters, without its closing full stop; '' when there is no text.
function Get-RebuildSentence {
    param([string]$Text, [int]$Max = 80)
    $line = @(($Text -split "`r?`n") | Where-Object { $_.Trim() })[0]
    if (-not $line) { return '' }
    $t = ($line -replace '\s+', ' ').Trim()
    $m = [regex]::Match($t, '^(.+?[.!?])(\s|$)')
    if ($m.Success) { $t = $m.Groups[1].Value.TrimEnd('.', '!', '?') }
    return $(if ($t.Length -gt $Max) { $t.Substring(0, $Max).TrimEnd() } else { $t })
}

# The text of a user message line: a string, or the first text block of a list. '' when it has none.
function Get-RebuildUserText {
    param($Parsed)
    $c = $(if ($Parsed['message'] -is [Collections.IDictionary]) { $Parsed['message']['content'] } else { $null })
    if ($c -is [string]) { return $c }
    foreach ($b in @($c)) { if ($b -is [Collections.IDictionary] -and $b['type'] -eq 'text' -and $b['text']) { return [string]$b['text'] } }
    return ''
}

# What a transcript says about its chat: @{ Id; Cwd; CreatedAt (ms); Title; TitleFound }. Id is the file name; Cwd and CreatedAt come from the
# first lines that have one ($null when none does); Title is the last custom-title, else the last ai-title, else the first sentence of the
# first user message, else 'Recovered chat <8>'. Lines are parsed only while something is still missing, plus the title lines.
function Get-ClaudeTranscriptFacts {
    param([Parameter(Mandatory)][string]$Path)
    $js = Get-ChatJsonParser
    $id = [IO.Path]::GetFileNameWithoutExtension($Path)
    $cwd = $null; $created = $null; $custom = $null; $ai = $null; $first = ''
    foreach ($line in [IO.File]::ReadLines($Path, [Text.Encoding]::UTF8)) {
        $isTitle = $line.Contains('"custom-title"') -or $line.Contains('"ai-title"')
        if (-not $isTitle -and $cwd -and $null -ne $created -and $first) { continue }
        if (-not $line.StartsWith('{')) { continue }
        $o = $null; try { $o = $js.DeserializeObject($line) } catch { continue }
        if ($o['type'] -eq 'custom-title' -and $o['customTitle']) { $custom = [string]$o['customTitle'] }
        elseif ($o['type'] -eq 'ai-title' -and $o['aiTitle']) { $ai = [string]$o['aiTitle'] }
        if (-not $cwd -and $o['cwd'] -is [string] -and $o['cwd']) { $cwd = [string]$o['cwd'] }
        if ($null -eq $created -and $o['timestamp'] -is [string]) { try { $created = [DateTimeOffset]::Parse([string]$o['timestamp'], [Globalization.CultureInfo]::InvariantCulture).ToUnixTimeMilliseconds() } catch { } }
        if (-not $first -and $o['type'] -eq 'user' -and -not $o['isSidechain'] -and -not $o['isMeta']) { $first = Get-RebuildSentence (Get-RebuildUserText $o) }
    }
    $title = $(if ($custom) { $custom } elseif ($ai) { $ai } elseif ($first) { $first } else { 'Recovered chat ' + $id.Substring(0, [Math]::Min(8, $id.Length)) })
    return @{ Id = $id; Cwd = $cwd; CreatedAt = $created; Title = $title; TitleFound = [bool]($custom -or $ai -or $first) }
}

# The session roots (claude-code-sessions folders) of every Claude profile, for the "is it listed anywhere" check.
function Get-RebuildClaudeSessionRoots {
    $roots = @()
    if ((Get-Command Get-ProfileList -CommandType Function -ErrorAction SilentlyContinue) -and (Get-Command Get-CodeSessionRoot -CommandType Function -ErrorAction SilentlyContinue)) {
        foreach ($p in @(Get-ProfileList)) { try { $roots += [string](Get-CodeSessionRoot -TargetProfile $p) } catch { } }
    }
    return @($roots | Where-Object { $_ } | Select-Object -Unique)
}

# The record files of session roots: <root>\<account>\<org>\local_*.json.
function Get-RebuildRecordFiles {
    param([string[]]$Roots)
    foreach ($root in $Roots) {
        if (-not $root -or -not [IO.Directory]::Exists($root)) { continue }
        foreach ($acct in (New-Object IO.DirectoryInfo $root).GetDirectories()) {
            $orgs = @(); try { $orgs = $acct.GetDirectories() } catch { }   # a junction whose target is gone cannot be listed
            foreach ($org in $orgs) { try { $org.GetFiles('local_*.json') } catch { } }
        }
    }
}

function Read-RebuildText {
    param([Parameter(Mandatory)][string]$Path)
    $fs = [IO.File]::Open($Path, [IO.FileMode]::Open, [IO.FileAccess]::Read, ([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
    try { $sr = New-Object IO.StreamReader($fs, (New-Object Text.UTF8Encoding($false)), $true); return $sr.ReadToEnd() } finally { $fs.Dispose() }
}

# Every Claude CLI session id some record lists, as @{ id = @(@{ Path; Root; Archived }) }: its cliSessionId, and the ids in
# priorCliSessionIds (the chat once lived in an older transcript). Read-ChatHead gives the first and the archived flag; the second needs
# the text of the record.
function Get-ClaudeListedIndex {
    param([string[]]$Roots)
    $index = @{}
    $add = { param($id, $f, $root, $arch) if (-not $index.ContainsKey($id)) { $index[$id] = New-Object Collections.Generic.List[object] }; $index[$id].Add(@{ Path = $f.FullName; Root = $root; Archived = $arch }) }
    foreach ($root in $Roots) {
        foreach ($f in @(Get-RebuildRecordFiles -Roots @($root))) {
            $head = Read-ChatHead -File $f
            $arch = [bool]($head -and $head.isArchived -eq $true)
            if ($head -and $head.cliSessionId) { & $add ([string]$head.cliSessionId) $f $root $arch }
            $text = $null; try { $text = Read-RebuildText -Path $f.FullName } catch { continue }
            if (-not $text.Contains('priorCliSessionIds')) { continue }
            $arr = [regex]::Match($text, '"priorCliSessionIds"\s*:\s*\[([^\]]*)\]')
            if ($arr.Success) { foreach ($m in [regex]::Matches($arr.Groups[1].Value, '"([^"]+)"')) { & $add $m.Groups[1].Value $f $root $arch } }
        }
    }
    return $index
}

# The same ids as @{ id = record path }, for callers that only ask whether an id is listed.
function Get-ClaudeListedCliIds {
    param([string[]]$Roots)
    $ids = @{}
    $index = Get-ClaudeListedIndex -Roots $Roots
    foreach ($k in $index.Keys) { $ids[$k] = $index[$k][0].Path }
    return $ids
}
# $true when a record of any profile lists this CLI session (cliSessionId or priorCliSessionIds).
function Test-ClaudeChatListedAnywhere {
    param([Parameter(Mandatory)][string]$CliSessionId, [string[]]$Roots = (Get-RebuildClaudeSessionRoots))
    return (Get-ClaudeListedCliIds -Roots $Roots).ContainsKey($CliSessionId)
}

# Keys of a record that describe the folder of the chat it was made for; they go when the new chat lives in another folder.
function Get-RebuildFolderKeys { return @('gitAnchors', 'folderPlace', 'shellFolders', 'writtenBranches', 'workedBranches', 'sessionPermissionUpdates', 'alwaysAllowedReasons') }

# The Path of an item is not trusted: it must be <ClaudeHome>\projects\<one folder>\<id>.jsonl, with the file name being the id (a GUID).
function Test-RebuildTranscriptPath {
    param([string]$Path, [string]$Id, [string]$ClaudeHome)
    if ($Id -notmatch '\A[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}\z') { return $false }
    try {
        $full = [IO.Path]::GetFullPath($Path)
        if ([IO.Path]::GetExtension($full) -ine '.jsonl' -or [IO.Path]::GetFileNameWithoutExtension($full) -ine $Id) { return $false }
        $projects = [IO.Path]::GetFullPath((Join-Path $ClaudeHome 'projects')).TrimEnd('\')
        return ([IO.Path]::GetDirectoryName([IO.Path]::GetDirectoryName($full)) -ieq $projects)
    } catch { return $false }
}

# True when the full path of a file lies below a folder (.. segments are resolved first).
function Test-RebuildPathUnder {
    param([string]$Path, [string]$Folder)
    try { return [IO.Path]::GetFullPath($Path).StartsWith([IO.Path]::GetFullPath($Folder).TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase) } catch { return $false }
}

# The record to copy: the newest one of the store with the chat's cwd, else the newest one. $null when the store has none.
function Select-RebuildTemplate {
    param([Parameter(Mandatory)]$StoreFolder, [string]$Cwd)
    $files = @($StoreFolder.GetFiles('local_*.json') | Sort-Object LastWriteTimeUtc -Descending)
    if ($Cwd) { foreach ($f in $files) { $h = Read-ChatHead -File $f; if ($h -and [string]$h.cwd -ieq $Cwd) { return $f } } }
    return $files[0]
}

# One transaction for the whole call: a record per fixable item, the transcript untouched. The record goes to the store the newest
# account/org folder of the profile has (Get-CodeSessionStore). Returns @{ Refused; Results } like Repair-MissingChats.
function Repair-ClaudeMissingChats {
    param($Profile, $Items, [switch]$WhatIf, [string[]]$Roots, [string]$ClaudeHome = (Get-ClaudeHomePath))
    $list = @($Items | Where-Object { $null -ne $_ })
    $res = { param($it, $status, $reason, $new, $action) New-RebuildResult -Id (Get-RebuildItemField $it 'Id') -Path (Get-RebuildItemField $it 'Path') -Action $action -Status $status -Reason $reason -NewChatId $new }
    $store = $null; try { $store = Get-CodeSessionStore -Target $Profile } catch { }
    if (-not $store -or -not @($store.GetFiles('local_*.json')).Count) { return @{ Refused = 'no-account-folder'; Results = @($list | ForEach-Object { & $res $_ 'skipped' 'no-account-folder' $null 'none' }) } }
    if (-not $PSBoundParameters.ContainsKey('Roots')) { $Roots = Get-RebuildClaudeSessionRoots }
    $listed = Get-ClaudeListedCliIds -Roots $Roots
    $plan = New-Object Collections.Generic.List[object]; $results = New-Object object[] $list.Count
    for ($n = 0; $n -lt $list.Count; $n++) {
        $it = $list[$n]
        $id = [string](Get-RebuildItemField $it 'Id'); $path = [string](Get-RebuildItemField $it 'Path')
        if (-not $path -or -not [IO.File]::Exists($path)) { $results[$n] = & $res $it 'skipped' 'transcript-missing' $null 'none'; continue }
        if (-not (Test-RebuildTranscriptPath -Path $path -Id $id -ClaudeHome $ClaudeHome)) { $results[$n] = & $res $it 'skipped' 'id-mismatch' $null 'none'; continue }
        if ($listed.ContainsKey($id)) { $results[$n] = & $res $it 'skipped' 'already-listed' $null 'none'; continue }
        $listed[$id] = $path   # a second item for the same transcript in this call gets no second record
        $facts = Get-ClaudeTranscriptFacts -Path $path
        $template = Select-RebuildTemplate -StoreFolder $store -Cwd $facts.Cwd
        $templateCwd = [string](Read-ChatHead -File $template).cwd
        $new = 'local_' + [guid]::NewGuid().ToString()
        $a = @{ Json = (Read-RebuildText -Path $template.FullName); ChatId = $new; SessionId = $id; Title = $facts.Title; LastActivityAt = ([DateTimeOffset](Get-Item -LiteralPath $path).LastWriteTimeUtc).ToUnixTimeMilliseconds() }
        if ($facts.Cwd) { $a['Cwd'] = $facts.Cwd; if ($templateCwd -ine $facts.Cwd) { $a['DropKeys'] = Get-RebuildFolderKeys } }
        if ($null -ne $facts.CreatedAt) { $a['CreatedAt'] = [long]$facts.CreatedAt }
        $plan.Add(@{ Item = $it; At = $n; New = $new; Text = (New-ChatMergedRecord @a) })
    }
    if ($WhatIf) { foreach ($p in $plan) { $results[$p.At] = & $res $p.Item 'would-do' '' $p.New 'recreate-record' } }
    elseif ($plan.Count) {
        $txn = New-ChatWriteTxn -Op 'chat-rebuild'
        try {
            foreach ($p in $plan) { [void](Write-FileSafe -Path (Join-Path $store.FullName ($p.New + '.json')) -Text $p.Text -Txn $txn) }
            Complete-ChatWriteTxn -Txn $txn
            foreach ($p in $plan) { $results[$p.At] = & $res $p.Item 'done' '' $p.New 'recreate-record' }
        } catch {
            $msg = $_.Exception.Message
            $stuck = @(Undo-ChatWriteTxn -Txn $txn)
            if ($stuck.Count) { $msg += ' (could not take back: ' + ($stuck -join ', ') + ')' }
            foreach ($p in $plan) { $results[$p.At] = & $res $p.Item 'failed' $msg $null 'recreate-record' }
        }
    }
    return @{ Refused = ''; Results = @($results) }
}

# ---- Codex: register rollouts that have no thread row, add missing session_index.jsonl lines ---------------------------------------------

# What a rollout says about its thread: @{ Id; Cwd; Provider; FirstUserText; Subagent } from the session_meta line and the first user message that is
# not injected context. $null for a .zst rollout (it cannot be read here) or a file without a session_meta line.
function Get-CodexRolloutFacts {
    param([Parameter(Mandatory)][string]$Path)
    if ($Path -like '*.zst' -or -not [IO.File]::Exists($Path)) { return $null }
    $meta = $null; $first = ''
    $fs = [IO.File]::Open($Path, [IO.FileMode]::Open, [IO.FileAccess]::Read, ([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))   # Codex may be writing it
    $sr = New-Object IO.StreamReader($fs, (New-Object Text.UTF8Encoding($false)), $true)
    try {
        while ($null -ne ($line = $sr.ReadLine())) {
            if (-not $line.StartsWith('{')) { continue }
            $isMeta = (-not $meta) -and $line.Contains('"session_meta"')
            $isUser = (-not $first) -and $line.Contains('"role":"user"')
            if (-not $isMeta -and -not $isUser) { continue }
            $o = $null; try { $o = $line | ConvertFrom-Json } catch { continue }
            if ($isMeta -and $o.type -eq 'session_meta' -and $o.payload) { $meta = $o.payload }
            elseif ($isUser -and $o.type -eq 'response_item' -and $o.payload.type -eq 'message' -and $o.payload.role -eq 'user') {
                $text = (@($o.payload.content | Where-Object { $_.text } | ForEach-Object { [string]$_.text }) -join "`n")
                if ($text -and -not (Test-CodexSystemMessage $text)) { $first = $text.Trim() }
            }
            if ($meta -and $first) { break }
        }
    } finally { $sr.Dispose() }
    if (-not $meta) { return $null }
    $sub = ($meta.source -is [pscustomobject] -and $null -ne $meta.source.PSObject.Properties['subagent'])   # a thread a sub-agent started: it is not a chat of its own
    return @{ Id = [string]$meta.id; Cwd = [string]$meta.cwd; Provider = [string]$meta.model_provider; FirstUserText = $first; Subagent = $sub }
}

# The ids a session_index.jsonl lists, as @{ id = $true }. Lines that do not parse are ignored.
function Get-CodexSessionIndexIds {
    param([Parameter(Mandatory)][string]$CodexHome)
    $ids = @{}
    $file = Join-Path $CodexHome 'session_index.jsonl'
    if (-not [IO.File]::Exists($file)) { return $ids }
    foreach ($line in ((Read-RebuildText -Path $file) -split "`n")) {
        if (-not $line.Trim()) { continue }
        try { $o = $line | ConvertFrom-Json; if ($o.id) { $ids[[string]$o.id] = $true } } catch { }
    }
    return $ids
}

# Adds a line {"id","thread_name","updated_at"} to CODEX_HOME\session_index.jsonl for every entry whose id is not in it yet. Entries are
# @{ Id; Name; UpdatedAtUtc }. The old bytes are kept as they are (CRLF, a last line without \n), a \n is added first when the file does not end
# with one, new lines end with \n, and the file is written once through Write-FileSafe. Returns @{ Added; AlreadyThere }.
function Add-CodexSessionIndexLines {
    param([Parameter(Mandatory)][string]$CodexHome, [Parameter(Mandatory)][array]$Entries, [switch]$WhatIf)
    $file = Join-Path $CodexHome 'session_index.jsonl'
    $have = Get-CodexSessionIndexIds -CodexHome $CodexHome
    $new = New-Object Collections.Generic.List[string]; $there = 0
    foreach ($e in $Entries) {
        $id = [string](Get-RebuildItemField $e 'Id')
        if ($have.ContainsKey($id)) { $there++; continue }
        $have[$id] = $true
        $at = [datetime](Get-RebuildItemField $e 'UpdatedAtUtc')
        $new.Add(([ordered]@{ id = $id; thread_name = [string](Get-RebuildItemField $e 'Name'); updated_at = $at.ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ss.fffffffZ') } | ConvertTo-Json -Compress))
    }
    if ($new.Count -and -not $WhatIf) {
        $old = [byte[]]@(); if ([IO.File]::Exists($file)) { $old = [IO.File]::ReadAllBytes($file) }
        $lead = $(if ($old.Length -and $old[$old.Length - 1] -ne 10) { "`n" } else { '' })
        $add = (New-Object Text.UTF8Encoding($false)).GetBytes($lead + (($new.ToArray() -join "`n") + "`n"))
        $all = New-Object byte[] ($old.Length + $add.Length)
        [Array]::Copy($old, 0, $all, 0, $old.Length); [Array]::Copy($add, 0, $all, $old.Length, $add.Length)
        [void](Write-FileSafe -Path $file -Bytes $all -Op 'chat-rebuild')
    }
    return @{ Added = $new.Count; AlreadyThere = $there }
}

# The name a thread gets in the index: the title of its threads row, else the first sentence of the first user message (80 characters at most).
function Get-CodexIndexName {
    param($Profile, [string]$Id, $Facts)
    $row = $null; try { $row = Get-CodexThreadRow -Profile $Profile -ChatId $Id } catch { }
    if ($row -and $row.title) { return [string]$row.title }
    $name = $(if ($Facts) { Get-RebuildSentence $Facts.FirstUserText } else { '' })
    return $(if ($name) { $name } else { 'Recovered chat ' + $Id.Substring(0, [Math]::Min(8, $Id.Length)) })
}

# Each item is checked again here, because the diagnosis may be stale: the rollout is still there, readable (a .zst one can only get an index
# line), of this thread, and of a provider this home can resume. The app-server writes the threads row itself (Register-CodexThread); the
# switcher never writes SQLite. A registered thread is correct state, so a later failure does not undo it. Every thread registered, and every
# 'not-in-session-index' item, gets its index line; all lines are added with one write at the end.
function Repair-CodexMissingThreads {
    param($Profile, $Items, [switch]$WhatIf, [scriptblock]$Register = { param($p, $id) Register-CodexThread -Profile $p -ThreadId $id })
    $list = @($Items | Where-Object { $null -ne $_ })
    $res = { param($it, $status, $reason, $action) New-RebuildResult -Id (Get-RebuildItemField $it 'Id') -Path (Get-RebuildItemField $it 'Path') -Action $action -Status $status -Reason $reason }
    $results = New-Object object[] $list.Count
    $lines = New-Object Collections.Generic.List[object]; $inIndex = Get-CodexSessionIndexIds -CodexHome ([string]$Profile.CodexHome)
    for ($n = 0; $n -lt $list.Count; $n++) {
        $it = $list[$n]; $id = [string](Get-RebuildItemField $it 'Id'); $path = [string](Get-RebuildItemField $it 'Path'); $reason = [string](Get-RebuildItemField $it 'Reason')
        if (-not $path -or -not [IO.File]::Exists($path)) { $results[$n] = & $res $it 'skipped' 'rollout-missing' 'none'; continue }
        if (-not (Test-RebuildPathUnder -Path $path -Folder (Join-Path ([string]$Profile.CodexHome) 'sessions'))) { $results[$n] = & $res $it 'skipped' 'id-mismatch' 'none'; continue }   # not this home's rollout
        $zst = $path -like '*.zst'
        $facts = $(if ($zst) { $null } else { Get-CodexRolloutFacts -Path $path })
        if ($zst -and $reason -eq 'no-thread-row') { $results[$n] = & $res $it 'skipped' 'compressed-rollout' 'none'; continue }
        if (-not $zst -and -not $facts) { $results[$n] = & $res $it 'skipped' 'unreadable-rollout' 'none'; continue }
        if ($facts -and $facts.Id -ne $id) { $results[$n] = & $res $it 'skipped' 'id-mismatch' 'none'; continue }
        if ($zst -and $id -notmatch '\A[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}\z') { $results[$n] = & $res $it 'skipped' 'id-mismatch' 'none'; continue }
        $entry = @{ Id = $id; Name = (Get-CodexIndexName -Profile $Profile -Id $id -Facts $facts); UpdatedAtUtc = (Get-Item -LiteralPath $path).LastWriteTimeUtc }
        if ($reason -eq 'not-in-session-index') {
            if ($inIndex.ContainsKey($id)) { $results[$n] = & $res $it 'skipped' 'already-in-index' 'none'; continue }
            $inIndex[$id] = $true
            if ($WhatIf) { $results[$n] = & $res $it 'would-do' '' 'add-index-line' } else { $lines.Add(@{ At = $n; Entry = $entry; Item = $it; Action = 'add-index-line' }) }
            continue
        }
        if ($reason -ne 'no-thread-row') { $results[$n] = & $res $it 'skipped' $reason 'none'; continue }
        if (-not (Test-CodexProviderSupported -CodexHome ([string]$Profile.CodexHome) -Provider $facts.Provider)) { $results[$n] = & $res $it 'skipped' 'provider-mismatch' 'none'; continue }
        if ($WhatIf) { $results[$n] = & $res $it 'would-do' '' 'register-thread'; continue }
        try {
            $got = @(& $Register $Profile $id)
            if ($got.Count -and -not $got[-1]) { $results[$n] = & $res $it 'failed' 'not-registered' 'register-thread'; continue }
            $results[$n] = & $res $it 'done' '' 'register-thread'
            if (-not $inIndex.ContainsKey($id)) { $inIndex[$id] = $true; $lines.Add(@{ At = $n; Entry = $entry; Item = $it; Action = 'register-thread' }) }
        } catch { $results[$n] = & $res $it 'failed' ('not-registered: ' + $_.Exception.Message) 'register-thread' }
    }
    if ($lines.Count) {
        try { [void](Add-CodexSessionIndexLines -CodexHome ([string]$Profile.CodexHome) -Entries @($lines | ForEach-Object { $_.Entry })); foreach ($l in $lines) { if ($l.Action -eq 'add-index-line') { $results[$l.At] = & $res $l.Item 'done' '' 'add-index-line' } } }
        catch {
            $msg = 'index-not-updated: ' + $_.Exception.Message
            foreach ($l in $lines) { $results[$l.At] = $(if ($l.Action -eq 'add-index-line') { & $res $l.Item 'failed' $msg 'add-index-line' } else { & $res $l.Item 'done' $msg 'register-thread' }) }
        }
    }
    return @{ Refused = ''; Results = @($results) }
}

# Every function Find-MissingChats and Repair-MissingChats reach, transitively, in src\*.ps1 and ClaudeSwitcher.ps1: what a background
# job (a runspace made of function entries) must be given to run them. tests\ChatRebuild.Tests.ps1 walks the AST and fails when a
# function is missing here or no longer needed; it also runs both in a runspace that has only these.
function Get-MissingChatsBackgroundFunctionNames {
    return @(
        'Add-CodexSessionIndexLines', 'Add-SafeWriteIndexLine', 'Close-Sqlite', 'Complete-ChatWriteTxn', 'ConvertTo-RebuildIso', 'ConvertTo-SqliteUtf8',
        'Copy-SafeWriteBackup', 'Copy-SqliteSnapshot', 'Find-AgyMainProcessId', 'Find-ClaudeMissingChats', 'Find-CodexInstall', 'Find-CodexMissingChats',
        'Find-MissingChats', 'Get-AgyHooks', 'Get-ChatJsonParser', 'Get-ClaudeListedCliIds', 'Get-ClaudeListedIndex', 'Get-ClaudeTranscriptFacts',
        'Get-CodeSessionRoot', 'Get-CodeSessionStore', 'Get-CodexConfigProvider', 'Get-CodexIndexName', 'Get-CodexRolloutFacts', 'Get-CodexRunningMap',
        'Get-CodexSessionIndexIds', 'Get-CodexStderrTail', 'Get-CodexThreadRow', 'Get-DesktopExePattern', 'Get-FindCodexRollouts', 'Get-FindCodexRows',
        'Get-FindOwnSessionRoot', 'Get-JsonTopLevelValueSpan', 'Get-LastUsed', 'Get-ProfileLabels', 'Get-ProfileList', 'Get-ProfilePath',
        'Get-RebuildClaudeSessionRoots', 'Get-RebuildFixableReasons', 'Get-RebuildFolderKeys', 'Get-RebuildItemField', 'Get-RebuildProfileId',
        'Get-RebuildRecordFiles', 'Get-RebuildSentence', 'Get-RebuildUserText', 'Get-RunningProfileMap', 'Get-SafeWriteBackupRoot', 'Get-SafeWriteOpenTxns',
        'Get-SafeWriteSha256', 'Get-Setting', 'Initialize-Native', 'Initialize-WinSqlite', 'Invoke-CodexRpc', 'Invoke-SafeWriteRetention',
        'Invoke-SqliteQuery', 'New-ChatMergedRecord', 'New-ChatWriteTxn', 'New-FindItem', 'New-RebuildResult', 'New-SafeWriteFolder', 'Open-SqliteReadOnly',
        'Read-ChatHead', 'Read-CodexLine', 'Read-RebuildText', 'Register-CodexThread', 'Remove-JsonTopLevelKeys', 'Repair-ClaudeMissingChats',
        'Repair-CodexMissingThreads', 'Repair-MissingChats', 'Resolve-CodexExePath', 'Select-RebuildTemplate', 'Set-ChatParentText', 'Set-JsonTopLevelString',
        'Show-ProfileWindow', 'Sort-FindItems', 'Start-CodexAppServer', 'Stop-CodexAppServer', 'Test-CodexProviderSupported', 'Test-CodexSystemMessage',
        'Test-FindSameFolder', 'Test-Junction', 'Test-ProfileIdle', 'Undo-ChatWriteTxn', 'Write-FileSafe', 'Write-HarnessLog', 'Write-RebuildLog',
        'Write-SafeWriteLog',
        'Get-ClaudeHomePath', 'Test-RebuildPathUnder', 'Test-RebuildTranscriptPath'
    )
}
