# Ui.ChatTree.ps1 - the chat list of a harness tab as a tree: project (working folder) > the session that started or forked
# a chat > that chat. Plain logic, no window: Ui.MainChats.ps1 draws it. Split from Ui.MainChats.ps1 to keep each file under
# 500 lines. ASCII only.

# The chat a chat hangs under: the session that started it (SpawnedFrom), else the one it was forked from (Parent).
function Get-ChatParentId {
    param($Chat)
    foreach ($k in 'SpawnedFrom', 'Parent') { if ($Chat -and $Chat.PSObject.Properties[$k] -and $Chat.$k) { return [string]$Chat.$k } }
    return ''
}

# The rows as a tree, in the order to draw them: one group per project (the working folder of the top chat of each tree, in
# the order the groups first appear), then each top chat followed by its children, depth first. Siblings keep the order of
# $Rows, so sort first. A chat whose parent is not in $Rows is a top chat. The children of a chat in $Collapsed are left
# out. Returns @{ Row; Depth; HasChildren; Collapsed; Group } per row shown.
function Get-ChatTreeRows {
    param([array]$Rows, [hashtable]$Collapsed = @{})
    $rows = @(@($Rows) | Where-Object { $null -ne $_ })
    $byId = @{}; foreach ($r in $rows) { $byId[[string]$r.Chat.ChatId] = $r }
    $kids = @{}; $tops = New-Object Collections.Generic.List[object]
    foreach ($r in $rows) {
        $id = [string]$r.Chat.ChatId; $p = Get-ChatParentId $r.Chat
        if ($p -and $p -ne $id -and $byId.ContainsKey($p)) {
            if (-not $kids.ContainsKey($p)) { $kids[$p] = New-Object Collections.Generic.List[object] }
            $kids[$p].Add($r)
        } else { $tops.Add($r) }
    }
    $out = New-Object Collections.Generic.List[object]; $seen = @{}
    $emit = {
        param($top)
        $group = Get-ChatProjectFolder $top
        $stack = New-Object Collections.Generic.Stack[object]
        $stack.Push(@($top, 0))
        while ($stack.Count) {
            $item = $stack.Pop(); $r = $item[0]; $id = [string]$r.Chat.ChatId
            if ($seen.ContainsKey($id)) { continue }
            $seen[$id] = $true
            $children = @($(if ($kids.ContainsKey($id)) { $kids[$id] }))
            $closed = [bool]$Collapsed[$id]
            $out.Add([pscustomobject]@{ Row = $r; Depth = $item[1]; HasChildren = [bool]$children.Count; Collapsed = $closed; Group = $group })
            if ($closed) { foreach ($c in $children) { Add-ChatTreeSeen -Seen $seen -Kids $kids -Id ([string]$c.Chat.ChatId) } ; continue }
            for ($i = $children.Count - 1; $i -ge 0; $i--) { $stack.Push(@($children[$i], ($item[1] + 1))) }
        }
    }
    $groups = New-Object System.Collections.Specialized.OrderedDictionary
    foreach ($t in $tops) { $g = (Get-ChatProjectFolder $t).ToLowerInvariant(); if (-not $groups.Contains($g)) { $groups[$g] = New-Object Collections.Generic.List[object] }; $groups[$g].Add($t) }
    foreach ($g in @($groups.Keys)) { foreach ($t in $groups[$g]) { & $emit $t } }
    # Chats that are each other's parent have no top chat; they are drawn as top chats rather than lost.
    foreach ($r in $rows) { if (-not $seen.ContainsKey([string]$r.Chat.ChatId)) { & $emit $r } }
    return $out.ToArray()
}

# The project a row belongs to: its working folder without a trailing backslash; '' for none and for the scratch folders
# Claude makes for chats started without one (each is its own folder, so they would all be groups of one).
function Get-ChatProjectFolder {
    param($Row)
    $cwd = ([string]$Row.Tooltip).TrimEnd('\')
    if ($cwd -match '\\scratch-workspaces\\') { return '' }
    return $cwd
}

# Marks a chat and everything under it as handled (the children of a collapsed chat are not drawn).
function Add-ChatTreeSeen {
    param([hashtable]$Seen, [hashtable]$Kids, [string]$Id)
    $queue = New-Object Collections.Generic.Queue[string]; $queue.Enqueue($Id)
    while ($queue.Count) {
        $n = $queue.Dequeue()
        if ($Seen.ContainsKey($n)) { continue }
        $Seen[$n] = $true
        if ($Kids.ContainsKey($n)) { foreach ($c in $Kids[$n]) { $queue.Enqueue([string]$c.Chat.ChatId) } }
    }
}

# The ids of these chats and of every chat under them, among $Rows.
function Get-ChatSubtreeIds {
    param([array]$Rows, [string[]]$ChatIds)
    $kids = @{}
    foreach ($r in @(@($Rows) | Where-Object { $null -ne $_ })) {
        $p = Get-ChatParentId $r.Chat
        if ($p) { if (-not $kids.ContainsKey($p)) { $kids[$p] = New-Object Collections.Generic.List[object] }; $kids[$p].Add($r) }
    }
    $seen = @{}
    foreach ($id in @($ChatIds)) { if ($id) { Add-ChatTreeSeen -Seen $seen -Kids $kids -Id $id } }
    return @($seen.Keys)
}

# The ids of a chat and of every chat under it, among $Rows.
function Get-ChatBranchIds {
    param([array]$Rows, [Parameter(Mandatory)][string]$ChatId)
    return @(Get-ChatSubtreeIds -Rows $Rows -ChatIds @($ChatId))
}

# The ids of every chat of the project a chat belongs to (all the trees of that folder, children included, open or closed).
# Empty when the chat is not among $Rows.
function Get-ChatGroupIds {
    param([array]$Rows, [Parameter(Mandatory)][string]$ChatId)
    $nodes = @(Get-ChatTreeRows -Rows $Rows)
    $me = $nodes | Where-Object { [string]$_.Row.Chat.ChatId -eq $ChatId } | Select-Object -First 1
    if (-not $me) { return @() }
    # No folder (or a scratch folder) is no project: each such chat is its own group, so only it and its children.
    if (-not $me.Group) { return @(Get-ChatBranchIds -Rows $Rows -ChatId $ChatId) }
    return @($nodes | Where-Object { $_.Group -ieq $me.Group } | ForEach-Object { [string]$_.Row.Chat.ChatId })
}

# The header of a project group: the folder's name and how many chats are shown under it.
function Get-ChatGroupHeader {
    param([string]$Cwd, [int]$Count)
    $name = $(if ($Cwd) { Split-Path $Cwd -Leaf } else { 'No folder' })
    return ('{0} ({1})' -f $name, $Count)
}
