# Ui.ChatSelection.ps1 - the ticks of a chat list. Every row has a checkbox; the panel keeps the set of ticked chat ids
# ($Ctx.Picked), so a tick survives a search, the Show box, a sort, a closed branch and a refresh. Ticking a chat ticks its
# whole subtree (listed or not); unticking it unticks the subtree; a child never changes its parent. With several rows
# selected, ticking one of them (or Space) does the same to all of them. The actions work on the ticked chats, and on the
# selected rows when nothing is ticked. Ctrl+A ticks every listed row; Esc clears the ticks and the selection.
# Needs Ui.MainChats and Ui.ChatTree. ASCII only.

# "N ticked (M hidden by the filter)": every tick, and how many of them the list does not show.
function Get-ChatPickStatusText {
    param([int]$Picked, [int]$Hidden)
    return ('{0} ticked ({1} hidden by the filter)' -f $Picked, $Hidden)
}

function Get-ChatListedIds {
    param([Parameter(Mandatory)]$Ctx)
    $ids = @{}
    foreach ($it in $Ctx.List.Items) { $ids[[string]$it.Tag.Chat.ChatId] = $true }
    return $ids
}

# What the actions act on: the ticked chats (the listed ones in list order, then the ones the list does not show); with
# nothing ticked, the rows selected in the list.
function Get-ChatPanelSelections {
    param([Parameter(Mandatory)]$Ctx)
    if (-not $Ctx.Picked -or -not $Ctx.Picked.Count) { return @($Ctx.List.SelectedItems | ForEach-Object { $_.Tag }) }
    $shown = @($Ctx.List.Items | Where-Object { $Ctx.Picked.ContainsKey([string]$_.Tag.Chat.ChatId) } | ForEach-Object { $_.Tag })
    $have = @{}; foreach ($v in $shown) { $have[[string]$v.Chat.ChatId] = $true }
    $hidden = @($Ctx.Views | Where-Object { $Ctx.Picked.ContainsKey([string]$_.Chat.ChatId) -and -not $have.ContainsKey([string]$_.Chat.ChatId) })
    return @($shown) + @($hidden)
}

# The first row selected in the list, or $null: what the right-click menu acts on (a hidden pick has no row to click).
function Get-ChatPanelSelection {
    param([Parameter(Mandatory)]$Ctx)
    return (@($Ctx.List.SelectedItems | ForEach-Object { $_.Tag }) | Select-Object -First 1)
}

# The status line says how many ticks the list hides; when none are hidden any more it goes back to its normal text.
function Update-ChatPickStatus {
    param([Parameter(Mandatory)]$Ctx)
    $listed = Get-ChatListedIds -Ctx $Ctx
    $hidden = @($Ctx.Picked.Keys | Where-Object { -not $listed.ContainsKey($_) }).Count
    if ($hidden) { $Ctx.Status.Text = Get-ChatPickStatusText -Picked $Ctx.Picked.Count -Hidden $hidden }
    elseif ($Ctx.Status.Text -like '*hidden by the filter)') { $Ctx.Status.Text = [string]$Ctx.StatusBase }
}

# Makes the boxes of the listed rows match the set. -Except: the row whose own box is being changed right now.
function Update-ChatTickBoxes {
    param([Parameter(Mandatory)]$Ctx, $Except)
    $was = $Ctx.Refilling; $Ctx.Refilling = $true
    try {
        $Ctx.List.BeginUpdate()
        foreach ($it in $Ctx.List.Items) {
            if ($Except -and [object]::ReferenceEquals($it, $Except)) { continue }
            $on = $Ctx.Picked.ContainsKey([string]$it.Tag.Chat.ChatId)
            if ($it.Checked -ne $on) { $it.Checked = $on }
        }
        $Ctx.List.EndUpdate()
    } finally { $Ctx.Refilling = $was }
}

# Ticks or unticks these chats, each with everything under it.
function Set-ChatTicks {
    param([Parameter(Mandatory)]$Ctx, [string[]]$ChatIds, [bool]$Ticked, $Except)
    foreach ($id in @(Get-ChatSubtreeIds -Rows $Ctx.Views -ChatIds $ChatIds)) {
        if ($Ticked) { $Ctx.Picked[$id] = $true } else { $Ctx.Picked.Remove($id) }
    }
    Update-ChatTickBoxes -Ctx $Ctx -Except $Except
    Update-ChatPickStatus -Ctx $Ctx
    Update-ChatButtons -Ctx $Ctx
}

# The ids a tick on this row applies to: every selected row when it is one of several selected, else only this one.
function Get-ChatTickTargets {
    param([Parameter(Mandatory)]$Ctx, [Parameter(Mandatory)]$Item)
    if ($Item.Selected -and $Ctx.List.SelectedItems.Count -gt 1) { return @($Ctx.List.SelectedItems | ForEach-Object { [string]$_.Tag.Chat.ChatId }) }
    return @([string]$Item.Tag.Chat.ChatId)
}

# The mouse pointer is on the checkbox of a row.
function Test-ChatPointerOnTickBox {
    param([Parameter(Mandatory)]$Ctx)
    return ($Ctx.List.HitTest($Ctx.List.PointToClient([System.Windows.Forms.Cursor]::Position)).Location -eq 'StateImage')
}

# The list also toggles a box on a double click on the row's text; a click anywhere but the box only selects.
# $Ctx.MouseButtonsProbe replaces the real mouse in tests: a button held anywhere on the machine would count.
function Test-ChatTickBlocked {
    param([Parameter(Mandatory)]$Ctx)
    $buttons = $(if ($Ctx.MouseButtonsProbe) { & $Ctx.MouseButtonsProbe } else { [System.Windows.Forms.Control]::MouseButtons })
    if (-not ($buttons -band [System.Windows.Forms.MouseButtons]::Left)) { return $false }
    return (-not (Test-ChatPointerOnTickBox -Ctx $Ctx))
}

# A click on a box of a selected row: Windows itself applies it to every selected row, one ItemCheck per row, a part of them
# after the button is up. The panel has already ticked all of them at the first event, so the later ones flipped them back
# (the owner saw "nothing happens" with several rows highlighted). So the press decides, not the events: the mouse-down on a
# box notes the row and the value it will get (the opposite of that row's tick); every ItemCheck of the press, until 250 ms
# after the button is up, takes that value, and only the first one applies it. $Ctx.TickPress = $null forgets the press.
function Get-ChatPressedTick {
    param([Parameter(Mandatory)]$Ctx)
    $p = $Ctx.TickPress
    if ($p -and [Environment]::TickCount -le $p.Until) { return $p }
    $Ctx.TickPress = $null
    return $null
}

# The mouse went down on the list: when it is on a box, remember the row and what the click has to do to it.
function Start-ChatTickPress {
    param([Parameter(Mandatory)]$Ctx, [Parameter(Mandatory)]$Location)
    $press = @{ Item = $null; Want = $null; Applied = $false; Until = ([Environment]::TickCount + 5000) }
    $hit = $Ctx.List.HitTest($Location)
    if ($hit.Location -eq 'StateImage' -and $hit.Item) { $press.Item = $hit.Item; $press.Want = (-not $Ctx.Picked.ContainsKey([string]$hit.Item.Tag.Chat.ChatId)) }
    $Ctx.TickPress = $press
}

# A box is about to change. The list also reports this while it creates its rows, then with the state the set already has.
function Invoke-ChatItemCheck {
    param([Parameter(Mandatory)]$Ctx, [Parameter(Mandatory)]$EventArgs)
    if ($Ctx.Refilling) { return }
    $press = Get-ChatPressedTick -Ctx $Ctx
    if ($press -and $null -ne $press.Want) {
        $EventArgs.NewValue = $(if ($press.Want) { [System.Windows.Forms.CheckState]::Checked } else { [System.Windows.Forms.CheckState]::Unchecked })
        if (-not $press.Applied) {
            $press.Applied = $true
            Set-ChatTicks -Ctx $Ctx -ChatIds (Get-ChatTickTargets -Ctx $Ctx -Item $press.Item) -Ticked $press.Want -Except $Ctx.List.Items[$EventArgs.Index]
        }
        return
    }
    $item = $Ctx.List.Items[$EventArgs.Index]
    $want = ($EventArgs.NewValue -eq [System.Windows.Forms.CheckState]::Checked)
    if ($want -eq $Ctx.Picked.ContainsKey([string]$item.Tag.Chat.ChatId)) { return }
    if (Test-ChatTickBlocked -Ctx $Ctx) { $EventArgs.NewValue = $EventArgs.CurrentValue; return }
    Set-ChatTicks -Ctx $Ctx -ChatIds (Get-ChatTickTargets -Ctx $Ctx -Item $item) -Ticked $want -Except $item
}

# Space on the selection: every selected row gets the opposite of the focused (or first) selected row's tick.
function Switch-ChatSelectionTicks {
    param([Parameter(Mandatory)]$Ctx)
    $selected = @($Ctx.List.SelectedItems)
    if (-not $selected.Count) { return }
    $lead = $(if ($Ctx.List.FocusedItem -and $Ctx.List.FocusedItem.Selected) { $Ctx.List.FocusedItem } else { $selected[0] })
    $ids = @($selected | ForEach-Object { [string]$_.Tag.Chat.ChatId })
    Set-ChatTicks -Ctx $Ctx -ChatIds $ids -Ticked (-not $Ctx.Picked.ContainsKey([string]$lead.Tag.Chat.ChatId))
}

# Called by Update-ChatPanel once the chats are known: the set belongs to one profile, and a chat that is gone is dropped.
function Update-ChatPicked {
    param([Parameter(Mandatory)]$Ctx, [string]$Key)
    if ($Ctx.PickedFor -ne $Key) { $Ctx.Picked = @{}; $Ctx.PickedFor = $Key }
    $have = @{}; foreach ($v in @($Ctx.Views)) { $have[[string]$v.Chat.ChatId] = $true }
    foreach ($id in @($Ctx.Picked.Keys)) { if (-not $have.ContainsKey($id)) { $Ctx.Picked.Remove($id) } }
}

# Ctrl+A: every listed row is ticked (with its subtree); ticks the list does not show stay.
function Select-AllChatRows {
    param([Parameter(Mandatory)]$Ctx)
    Set-ChatTicks -Ctx $Ctx -ChatIds @($Ctx.List.Items | ForEach-Object { [string]$_.Tag.Chat.ChatId }) -Ticked $true
}

# Esc: nothing is ticked or selected, hidden ticks included.
function Clear-ChatPicked {
    param([Parameter(Mandatory)]$Ctx)
    $Ctx.Picked = @{}
    $Ctx.Refilling = $true
    try { $Ctx.List.SelectedItems.Clear() } finally { $Ctx.Refilling = $false }
    Update-ChatTickBoxes -Ctx $Ctx
    Update-ChatPickStatus -Ctx $Ctx
    Update-ChatButtons -Ctx $Ctx
}

# Gives a chat panel its boxes, its set and the handlers that keep it: a box, the selection, Space, Ctrl+A and Esc.
function Add-ChatSelectionHandlers {
    param([Parameter(Mandatory)]$Ctx)
    $Ctx.Picked = @{}; $Ctx.PickedFor = ''; $Ctx.Refilling = $false; $Ctx.StatusBase = ''
    $Ctx.List.CheckBoxes = $true
    $ctx = $Ctx
    $Ctx.List.Add_MouseDown({ Start-ChatTickPress -Ctx $ctx -Location $_.Location }.GetNewClosure())
    $Ctx.List.Add_MouseUp({ if ($ctx.TickPress) { $ctx.TickPress.Until = [Environment]::TickCount + 250 } }.GetNewClosure())
    $Ctx.List.Add_ItemCheck({ Invoke-ChatItemCheck -Ctx $ctx -EventArgs $_ }.GetNewClosure())
    $Ctx.List.Add_SelectedIndexChanged({ if (-not $ctx.Refilling) { Update-ChatButtons -Ctx $ctx } }.GetNewClosure())
    $Ctx.List.Add_KeyDown({
        if ($_.Control -and $_.KeyCode -eq 'A') { Select-AllChatRows -Ctx $ctx; $_.Handled = $true; $_.SuppressKeyPress = $true }
        elseif ($_.KeyCode -eq 'Space') { Switch-ChatSelectionTicks -Ctx $ctx; $_.Handled = $true; $_.SuppressKeyPress = $true }
        elseif ($_.KeyCode -eq 'Escape' -and ($ctx.Picked.Count -or $ctx.List.SelectedItems.Count)) { Clear-ChatPicked -Ctx $ctx; $_.Handled = $true }
    }.GetNewClosure())
}
