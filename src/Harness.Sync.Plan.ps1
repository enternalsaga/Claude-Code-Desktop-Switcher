# Harness.Sync.Plan.ps1 - what a Drive pull or push will do, worked out before anything is written, the one rule for which of this
# machine's own old bundles go, and where a pulled chat came from (kept in sync-origin.json beside the sync state, never in Claude's
# or Codex's files). Plain functions, no UI. Needs Harness.Sync.Store.ps1. ASCII only.

# ---- retention rule (shared by Remove-SyncOldBundles and the push plan) ------------------------------------------------------

# Every valid row of every machine's index under Root, or @() when there is none.
function Get-SyncAllRows {
    param([Parameter(Mandatory)][string]$Root)
    $all = New-Object Collections.Generic.List[object]
    $indexDir = Join-Path $Root 'index'
    if (-not (Test-Path -LiteralPath $indexDir)) { return @() }
    foreach ($f in @(Get-ChildItem -LiteralPath $indexDir -File -Filter '*.jsonl')) {
        if ($f.Name -notmatch ('\A(' + $script:SyncGuidPattern + ')\.jsonl\z')) { continue }
        foreach ($r in @(Read-SyncIndexRows -Path $f.FullName -MachineId $Matches[1])) { $all.Add($r) }
    }
    return $all.ToArray()
}

# Of this machine's own rows, the ones to delete: everything beyond the newest $Keep of each chat, except a bundle that the newest row
# of another machine names as its previousBundleId (that machine built its version on it). -OtherRows are the other machines' rows.
function Get-SyncBundleDrops {
    param([array]$OwnRows, [array]$OtherRows = @(), [int]$Keep = 3)
    $referenced = @{}
    foreach ($g in ($OtherRows | Group-Object chatKey)) {
        $top = @($g.Group | Sort-Object @{ Expression = { $_.pushedAt }; Descending = $true }, @{ Expression = { $_.lastActivityAt }; Descending = $true })[0]
        if ($top.previousBundleId) { $referenced[[string]$top.previousBundleId] = $true }
    }
    $drop = @{}
    foreach ($g in ($OwnRows | Group-Object chatKey)) {
        $newest = @($g.Group | Sort-Object @{ Expression = { $_.pushedAt }; Descending = $true }, @{ Expression = { $_.lastActivityAt }; Descending = $true })
        foreach ($r in ($newest | Select-Object -Skip $Keep)) { if (-not $referenced.ContainsKey([string]$r.bundleId)) { $drop[[string]$r.bundleId] = $r } }
    }
    return $drop
}

# ---- plans -----------------------------------------------------------------------------------------------------------------

# One entry per row: new | update | same | diverged (Get-SyncDivergence), and who pushed it. Pure: it reads nothing and writes nothing.
# -LocalChats: chatKey -> @{ Activity } of the chats in the target profile. -Machines: machineId -> name, or -> @{ Name }.
function Get-SyncPullPlan {
    param([Parameter(Mandatory)][array]$Rows, $State, [hashtable]$LocalChats = @{}, [hashtable]$Machines = @{})
    foreach ($r in $Rows) {
        $key = [string]$r.chatKey
        $mid = [string]$r.machineId
        $name = ''
        if ($mid -and $Machines.ContainsKey($mid)) { $m = $Machines[$mid]; $name = [string]$(if ($m -is [string]) { $m } else { $m.Name }) }
        elseif ($r.PSObject.Properties['MachineName'] -and [string]$r.MachineName -and [string]$r.MachineName -ne $mid) { $name = [string]$r.MachineName }
        if (-not $name) { $name = '(unknown machine)' }
        $local = $(if ($LocalChats.ContainsKey($key)) { $LocalChats[$key] } else { $null })
        $div = $(if ($PSBoundParameters.ContainsKey('State')) { Get-SyncDivergence -Row $r -LocalChat $local -State $State } else { Get-SyncDivergence -Row $r -LocalChat $local })
        @{ ChatKey = $key; Title = $(if ($r.PSObject.Properties['Title'] -and [string]$r.Title) { [string]$r.Title } else { $key }); Action = $div; BundleId = [string]$r.bundleId
           From = @{ MachineId = $mid; MachineName = $name; ProfileLabel = $(if ($r.PSObject.Properties['ProfileLabel']) { [string]$r.ProfileLabel } else { '' }); PushedAt = [string]$r.pushedAt } }
    }
}

# One entry per chat: push, or same when the chat has not moved since this machine last synced it (and Drive still has that
# version). RetentionDeletes lists the bundle files of this machine's own rows that the push would remove afterwards.
# -Chats: objects with ChatKey and Activity. -Rows: every row on Drive (Get-SyncAllRows).
function Get-SyncPushPlan {
    param([Parameter(Mandatory)][array]$Chats, $State = @{}, [array]$Rows = @(), [int]$Keep = 3)
    $machineId = [string](Get-SyncMachine).Id
    $own = @($Rows | Where-Object { [string]$_.machineId -eq $machineId })
    $other = @($Rows | Where-Object { [string]$_.machineId -ne $machineId })
    foreach ($c in $Chats) {
        $key = [string]$c.ChatKey
        $s = $(if ($State.ContainsKey($key)) { $State[$key] } else { $null })
        $onDrive = [bool]($s -and @($Rows | Where-Object { [string]$_.bundleId -eq [string]$s.lastBundleId }).Count)
        $unchanged = [bool]($onDrive -and $null -ne $s.localActivityAtSync -and $null -ne $c.Activity -and $c.Activity -le $s.localActivityAtSync)
        $deletes = @()
        if (-not $unchanged) {
            $next = [pscustomobject]@{ bundleId = 'new'; chatKey = $key; pushedAt = [DateTime]::UtcNow.ToString('o'); lastActivityAt = [double]::MaxValue; path = ''; previousBundleId = $null }
            $drops = Get-SyncBundleDrops -OwnRows (@($own | Where-Object { [string]$_.chatKey -eq $key }) + $next) -OtherRows @($other | Where-Object { [string]$_.chatKey -eq $key }) -Keep $Keep
            $deletes = @($drops.Values | ForEach-Object { [string]$_.path })
        }
        @{ ChatKey = $key; Action = $(if ($unchanged) { 'same' } else { 'push' }); RetentionDeletes = $deletes }
    }
}

# ---- provenance ------------------------------------------------------------------------------------------------------------

# Whether the row's version is still on Drive: its line in the pushing machine's index and its bundle file.
function Test-SyncRowOnDrive {
    param([Parameter(Mandatory)][string]$Root, [Parameter(Mandatory)]$Row)
    try {
        $mid = [string]$Row.machineId
        if ($mid -notmatch ('\A' + $script:SyncGuidPattern + '\z')) { return $false }
        $rows = @(Read-SyncIndexRows -Path (Join-Path $Root "index\$mid.jsonl") -MachineId $mid 3>$null)
        if (-not @($rows | Where-Object { [string]$_.bundleId -eq [string]$Row.bundleId }).Count) { return $false }
        return (Test-Path -LiteralPath (Resolve-SyncBundlePath -Root $Root -RelPath ([string]$Row.path)) -PathType Leaf)
    } catch { return $false }
}

# What is remembered about a pulled chat: the machine and profile it was pushed from (the bundle's own words win over the catalog's).
function Get-SyncPullOrigin {
    param([Parameter(Mandatory)]$Row, [Parameter(Mandatory)]$Manifest)
    $name = [string]$Manifest.source.machineName
    if (-not $name -and $Row.PSObject.Properties['MachineName']) { $name = [string]$Row.MachineName }
    return @{ MachineId = [string]$Row.machineId; MachineName = $name; ProfileLabel = [string]$Manifest.source.profileLabel; BundleId = [string]$Row.bundleId; PulledAt = (Get-Date).ToUniversalTime().ToString('o') }
}

function Get-SyncOriginPath { return (Join-Path $script:SwitcherHome 'sync-origin.json') }

# chatKey -> @{ MachineId; MachineName; ProfileLabel; BundleId; PulledAt } of the chats this machine pulled.
function Get-SyncOrigins {
    $path = Get-SyncOriginPath
    $map = @{}
    if (-not (Test-Path -LiteralPath $path)) { return $map }
    $doc = Read-SyncJsonFile $path
    if ($doc -isnot [pscustomobject]) { return $map }
    foreach ($p in $doc.PSObject.Properties) { $map[$p.Name] = $p.Value }
    return $map
}

function Set-SyncOrigin {
    param([Parameter(Mandatory)][string]$ChatKey, [Parameter(Mandatory)]$Origin)
    $map = Get-SyncOrigins
    $map[$ChatKey] = $Origin
    Write-SyncFileAtomic -Path (Get-SyncOriginPath) -Text ($map | ConvertTo-Json -Depth 4)
}

function Get-ChatOrigin {
    param([Parameter(Mandatory)][string]$ChatKey)
    $map = Get-SyncOrigins
    return $(if ($map.ContainsKey($ChatKey)) { $map[$ChatKey] } else { $null })
}
