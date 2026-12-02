# Ui.ChatSelection.ps1 - what is selected in a chat list. The panel keeps a set of picked chat ids ($Ctx.Picked) next to the
# list's own selection, so a pick survives a search, the Show box, a sort, a closed branch and a refresh: a row that is not
# listed has no selection in the ListView, but it is still picked and the actions still act on it. A plain click (no Ctrl or
# Shift) replaces the whole set, as in any list; Ctrl+A selects every listed row; Esc clears everything. Needs Ui.MainChats.
# ASCII only.

# Ctrl or Shift held now: a click then adds to the picks instead of replacing them. A function so a test can say it.
function Test-ChatPickKeepsHidden {
    return [bool]([System.Windows.Forms.Control]::ModifierKeys -band ([System.Windows.Forms.Keys]::Control -bor [System.Windows.Forms.Keys]::Shift))
}

# "N selected (M hidden by the filter)": every pick, and how many of them the list does not show.
function Get-ChatPickStatusText {
    param([int]$Picked, [int]$Hidden)
    return ('{0} selected ({1} hidden by the filter)' -f $Picked, $Hidden)
}

function Get-ChatListedIds {
    param([Parameter(Mandatory)]$Ctx)
    $ids = @{}
    foreach ($it in $Ctx.List.Items) { $ids[[string]$it.Tag.Chat.ChatId] = $true }
    return $ids
}

# The rows selected in the list, in list order (several with Ctrl or Shift), then the picked rows the list does not show.
function Get-ChatPanelSelections {
    param([Parameter(Mandatory)]$Ctx)
    $shown = @($Ctx.List.SelectedItems | ForEach-Object { $_.Tag })
    if ($null -eq $Ctx.Picked) { return $shown }
    $have = @{}; foreach ($v in $shown) { $have[[string]$v.Chat.ChatId] = $true }
    $hidden = @($Ctx.Views | Where-Object { $Ctx.Picked.ContainsKey([string]$_.Chat.ChatId) -and -not $have.ContainsKey([string]$_.Chat.ChatId) })
    return @($shown) + @($hidden)
}

# The first row selected in the list, or $null: what the right-click menu acts on (a hidden pick has no row to click).
function Get-ChatPanelSelection {
    param([Parameter(Mandatory)]$Ctx)
    return (@($Ctx.List.SelectedItems | ForEach-Object { $_.Tag }) | Select-Object -First 1)
}

# The status line says how many picks the list hides; when none are hidden any more it goes back to its normal text.
function Update-ChatPickStatus {
    param([Parameter(Mandatory)]$Ctx)
    $listed = Get-ChatListedIds -Ctx $Ctx
    $hidden = @($Ctx.Picked.Keys | Where-Object { -not $listed.ContainsKey($_) }).Count
    if ($hidden) { $Ctx.Status.Text = Get-ChatPickStatusText -Picked $Ctx.Picked.Count -Hidden $hidden }
    elseif ($Ctx.Status.Text -like '*hidden by the filter)') { $Ctx.Status.Text = [string]$Ctx.StatusBase }
}

# The list's selection changed (not by the panel filling itself): the set becomes the selected rows, plus the hidden picks
# when Ctrl or Shift is held.
function Sync-ChatPicked {
    param([Parameter(Mandatory)]$Ctx)
    if ($Ctx.Refilling) { return }
    $listed = Get-ChatListedIds -Ctx $Ctx
    $new = @{}
    if (Test-ChatPickKeepsHidden) { foreach ($id in @($Ctx.Picked.Keys)) { if (-not $listed.ContainsKey($id)) { $new[$id] = $true } } }
    foreach ($it in $Ctx.List.SelectedItems) { $new[[string]$it.Tag.Chat.ChatId] = $true }
    $Ctx.Picked = $new
    Update-ChatPickStatus -Ctx $Ctx
    Update-ChatButtons -Ctx $Ctx
}

# Called by Update-ChatPanel once the chats are known: the set belongs to one profile, and a chat that is gone is dropped.
function Update-ChatPicked {
    param([Parameter(Mandatory)]$Ctx, [string]$Key)
    if ($Ctx.PickedFor -ne $Key) { $Ctx.Picked = @{}; $Ctx.PickedFor = $Key }
    $have = @{}; foreach ($v in @($Ctx.Views)) { $have[[string]$v.Chat.ChatId] = $true }
    foreach ($id in @($Ctx.Picked.Keys)) { if (-not $have.ContainsKey($id)) { $Ctx.Picked.Remove($id) } }
}

# Ctrl+A: every listed row is selected; picks the list does not show stay.
function Select-AllChatRows {
    param([Parameter(Mandatory)]$Ctx)
    $Ctx.Refilling = $true
    try {
        $Ctx.List.BeginUpdate()
        foreach ($it in $Ctx.List.Items) { $it.Selected = $true; $Ctx.Picked[[string]$it.Tag.Chat.ChatId] = $true }
        $Ctx.List.EndUpdate()
    } finally { $Ctx.Refilling = $false }
    Update-ChatPickStatus -Ctx $Ctx
    Update-ChatButtons -Ctx $Ctx
}

# Esc: nothing is selected, hidden picks included.
function Clear-ChatPicked {
    param([Parameter(Mandatory)]$Ctx)
    $Ctx.Refilling = $true
    try { $Ctx.List.SelectedItems.Clear(); $Ctx.Picked = @{} } finally { $Ctx.Refilling = $false }
    Update-ChatPickStatus -Ctx $Ctx
    Update-ChatButtons -Ctx $Ctx
}

# Gives a chat panel its set and the handlers that keep it: selection changes, Ctrl+A and Esc.
function Add-ChatSelectionHandlers {
    param([Parameter(Mandatory)]$Ctx)
    $Ctx.Picked = @{}; $Ctx.PickedFor = ''; $Ctx.Refilling = $false; $Ctx.StatusBase = ''
    $ctx = $Ctx
    $Ctx.List.Add_SelectedIndexChanged({ Sync-ChatPicked -Ctx $ctx }.GetNewClosure())
    $Ctx.List.Add_KeyDown({
        if ($_.Control -and $_.KeyCode -eq 'A') { Select-AllChatRows -Ctx $ctx; $_.Handled = $true; $_.SuppressKeyPress = $true }
        elseif ($_.KeyCode -eq 'Escape' -and $ctx.Picked.Count) { Clear-ChatPicked -Ctx $ctx; $_.Handled = $true }
    }.GetNewClosure())
}
