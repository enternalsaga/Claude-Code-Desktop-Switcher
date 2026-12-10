# Harness.ChatRebuild.Find.ps1 - the read-only finder behind Repair-MissingChats: which chats are on disk but not listed, and why.
# It reads transcripts, rollouts, session records and a snapshot of Codex's database, and writes nothing. It never throws (an error gives an
# empty list and one log line) and is meant for a background job. Needs Harness.ChatRebuild.ps1 (the facts readers, the listed-ids index),
# Harness.ChatMerge.ps1 (Get-ChatJsonParser), Harness.Codex.Chats.ps1 and Harness.Sqlite.ps1. ASCII only.

function Write-RebuildLog {
    param([string]$Message)
    if (Get-Command Write-HarnessLog -CommandType Function -ErrorAction SilentlyContinue) { try { Write-HarnessLog $Message } catch { } }
}

function Get-RebuildProfileId {
    param($Profile)
    if ($null -eq $Profile) { return '' }
    if ($Profile.PSObject.Properties['Id'] -and $Profile.Id) { return [string]$Profile.Id }
    if ($Profile.PSObject.Properties['Name'] -and $Profile.Name) { return [string]$Profile.Name }
    return ''
}

function ConvertTo-RebuildIso {
    param([datetime]$Utc)
    return $Utc.ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
}

function New-FindItem {
    param([string]$Harness, [string]$ProfileId, [string]$Id, [string]$Path, [string]$Reason, [bool]$Fixable, [string]$Title, [datetime]$Mtime)
    return @{ Harness = $Harness; ProfileId = $ProfileId; Id = $Id; Path = $Path; Reason = $Reason; Fixable = $Fixable; Title = $Title; LastActivity = $(if ($Mtime) { ConvertTo-RebuildIso $Mtime } else { '' }) }
}

# Items newest first (LastActivity is an ISO string, so the text order is the time order); an item with none comes last.
function Sort-FindItems {
    param([array]$Items)
    return @($Items | Sort-Object { [string]$_.LastActivity } -Descending)
}

# ---- Claude -----------------------------------------------------------------------------------------------------------------------

# The root of this profile's records: the profile's own SessionRoot when it has one, else Get-CodeSessionRoot. $null when neither is known.
function Get-FindOwnSessionRoot {
    param($Profile)
    if ($Profile -and $Profile.PSObject.Properties['SessionRoot'] -and $Profile.SessionRoot) { return [string]$Profile.SessionRoot }
    if ($Profile -and (Get-Command Get-CodeSessionRoot -CommandType Function -ErrorAction SilentlyContinue)) { try { return [string](Get-CodeSessionRoot -TargetProfile $Profile) } catch { } }
    return $null
}

function Test-FindSameFolder {
    param([string]$A, [string]$B)
    return ($A -and $B -and $A.TrimEnd('\') -ieq $B.TrimEnd('\'))
}

# Transcripts of ~\.claude\projects\<slug>\<uuid>.jsonl (the top level of each project folder only), not listed by a record that is
# visible in this profile: no-record (fixable), archived here, or listed only by another profile (with -IncludeListedElsewhere).
function Find-ClaudeMissingChats {
    param($Profile, [string[]]$Roots, [string]$ClaudeHome, [switch]$IncludeListedElsewhere)
    if (-not $ClaudeHome) { $ClaudeHome = Join-Path $env:USERPROFILE '.claude' }
    $projects = Join-Path $ClaudeHome 'projects'
    if (-not [IO.Directory]::Exists($projects)) { return @() }
    $mine = Get-FindOwnSessionRoot -Profile $Profile
    $index = Get-ClaudeListedIndex -Roots $Roots
    $pid2 = Get-RebuildProfileId $Profile
    $items = New-Object Collections.Generic.List[object]
    foreach ($dir in (New-Object IO.DirectoryInfo $projects).GetDirectories()) {
        $found = @(); try { $found = $dir.GetFiles('*.jsonl') } catch { }   # a junction whose target is gone has nothing to list
        foreach ($f in $found) {
            if ($f.Name -notmatch '\A([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\.jsonl\z') { continue }
            $id = $Matches[1]; $reason = $null; $fixable = $false
            $entries = @(); if ($index.ContainsKey($id)) { $entries = $index[$id].ToArray() }
            if (-not $entries.Count) { $reason = 'no-record'; $fixable = $true }
            else {
                $own = @($entries | Where-Object { Test-FindSameFolder $_.Root $mine })
                if ($own.Count -and -not @($own | Where-Object { -not $_.Archived }).Count) { $reason = 'archived' }
                elseif (-not $own.Count -and $IncludeListedElsewhere) { $reason = 'listed-in-other-profile' }
            }
            if (-not $reason) { continue }
            $facts = Get-ClaudeTranscriptFacts -Path $f.FullName
            $items.Add((New-FindItem -Harness 'claude' -ProfileId $pid2 -Id $id -Path $f.FullName -Reason $reason -Fixable $fixable -Title $(if ($facts.TitleFound) { $facts.Title } else { '' }) -Mtime $f.LastWriteTimeUtc))
        }
    }
    return (Sort-FindItems $items.ToArray())
}

# ---- Codex ------------------------------------------------------------------------------------------------------------------------

# id -> @{ Archived; Provider } for every row of threads, from a snapshot copy of state_5.sqlite. No database file: no rows. A database that
# cannot be read throws, and the finder then reports nothing rather than call every rollout unlisted.
function Get-FindCodexRows {
    param([Parameter(Mandatory)][string]$CodexHome)
    $rows = @{}
    $db = Join-Path $CodexHome 'state_5.sqlite'
    if (-not [IO.File]::Exists($db)) { return $rows }
    $snap = Copy-SqliteSnapshot -Path $db
    try {
        $h = Open-SqliteReadOnly -Path $snap
        try { foreach ($r in @(Invoke-SqliteQuery -Handle $h -Sql 'select id, archived, model_provider from threads')) { $rows[[string]$r.id] = @{ Archived = ([long]$r.archived -ne 0); Provider = [string]$r.model_provider } } } finally { Close-Sqlite -Handle $h }
    } finally { if ($snap) { Remove-Item -LiteralPath (Split-Path -Parent $snap) -Recurse -Force -ErrorAction SilentlyContinue } }
    return $rows
}

# Rollouts under CODEX_HOME\sessions (plain and .zst), the newest file per thread id. A .zst rollout gets its id from its name.
function Get-FindCodexRollouts {
    param([Parameter(Mandatory)][string]$CodexHome)
    $sessions = Join-Path $CodexHome 'sessions'
    $byId = @{}
    if (-not [IO.Directory]::Exists($sessions)) { return $byId }
    foreach ($f in (New-Object IO.DirectoryInfo $sessions).EnumerateFiles('rollout-*', [IO.SearchOption]::AllDirectories)) {
        if ($f.Name -notmatch '\.jsonl(\.zst)?\z') { continue }
        $zst = $f.Name.EndsWith('.zst')
        $facts = $null; $id = $null
        if ($zst) { if ($f.Name -match '([0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12})\.jsonl\.zst\z') { $id = $Matches[1] } }
        else { $facts = Get-CodexRolloutFacts -Path $f.FullName; if ($facts) { $id = $facts.Id } }
        if (-not $id -or ($facts -and $facts.Subagent)) { continue }
        if (-not $byId.ContainsKey($id) -or $byId[$id].File.LastWriteTimeUtc -lt $f.LastWriteTimeUtc) { $byId[$id] = @{ File = $f; Facts = $facts; Zst = $zst } }
    }
    return $byId
}

# Rollouts that Codex does not list properly: no row in threads (no-thread-row, or compressed-rollout for a .zst), a row with no line in
# session_index.jsonl (not-in-session-index), a row whose provider this config cannot resume (provider-mismatch) and archived rows.
function Find-CodexMissingChats {
    param($Profile)
    $codexHome = [string]$Profile.CodexHome
    $rows = Get-FindCodexRows -CodexHome $codexHome
    $indexed = Get-CodexSessionIndexIds -CodexHome $codexHome
    $pid2 = Get-RebuildProfileId $Profile
    $items = New-Object Collections.Generic.List[object]
    $rollouts = Get-FindCodexRollouts -CodexHome $codexHome
    foreach ($id in $rollouts.Keys) {
        $r = $rollouts[$id]; $reason = $null; $fixable = $false
        if (-not $rows.ContainsKey($id)) { if ($r.Zst) { $reason = 'compressed-rollout' } else { $reason = 'no-thread-row'; $fixable = $true } }
        elseif ($rows[$id].Archived) { $reason = 'archived' }
        elseif (-not (Test-CodexProviderSupported -CodexHome $codexHome -Provider $rows[$id].Provider)) { $reason = 'provider-mismatch' }
        elseif (-not $indexed.ContainsKey($id)) { $reason = 'not-in-session-index'; $fixable = $true }
        if (-not $reason) { continue }
        $title = $(if ($r.Facts) { Get-RebuildSentence $r.Facts.FirstUserText } else { '' })
        $items.Add((New-FindItem -Harness 'codex' -ProfileId $pid2 -Id $id -Path $r.File.FullName -Reason $reason -Fixable $fixable -Title $title -Mtime $r.File.LastWriteTimeUtc))
    }
    return (Sort-FindItems $items.ToArray())
}

# The finder. Items: @{ Harness; ProfileId; Id; Path; Reason; Fixable; Title; LastActivity }, newest first, the same shape Repair-MissingChats takes.
# -ClaudeRoots (default: every Claude profile's session root) and -ClaudeHome (default ~\.claude) are for tests and for a UI that already knows them.
function Find-MissingChats {
    param([Parameter(Mandatory)][string]$Harness, $Profile, [switch]$IncludeListedElsewhere, [string[]]$ClaudeRoots, [string]$ClaudeHome)
    try {
        switch ($Harness) {
            'claude' {
                if (-not $PSBoundParameters.ContainsKey('ClaudeRoots')) { $ClaudeRoots = Get-RebuildClaudeSessionRoots }
                return @(Find-ClaudeMissingChats -Profile $Profile -Roots $ClaudeRoots -ClaudeHome $ClaudeHome -IncludeListedElsewhere:$IncludeListedElsewhere)
            }
            'codex' { return @(Find-CodexMissingChats -Profile $Profile) }
            default { return @() }
        }
    } catch {
        Write-RebuildLog ("Find-MissingChats ($Harness) failed: " + $_.Exception.Message)
        return @()
    }
}
