# Ui.ChatDrag.ps1 - drag and drop of chat rows in the chat tree. Over the middle of a row the row lights up: the dragged
# chats become its children (attach). Over the top or bottom quarter of a row a line shows at that row's indent: the dragged
# chats get the same parent as that row (same level); with the pointer left of the indent the line moves out one level per
# step, up to top level (detach). Over a group header or empty space: top level. A drop onto the chat itself or onto its
# own subtree shows the no-drop cursor. A drop only stages the move (Ui.ChatStaging). The order among siblings is not
# stored: Claude has no order field, the list is sorted by the chosen column, so the line only decides the parent.
# Needs Ui.ChatStaging, Ui.ChatTree and Harness.ChatOps. ASCII only.

# ---- where a drop lands (pure) ---------------------------------------------------------------------------------------------------

# RelY is the pointer's place in the row, 0 = top edge, 1 = bottom edge; X and IconLeft are in the list's client pixels and
# Step is the width of one indent level. Ancestors are the chat ids above the row, nearest first. No HitChatId (a group header
# or empty space) is top level. Mode: Top | Attach | Sibling. A Sibling drop says the Edge (Before | After), the Level it
# lands on (the row's own depth minus LevelsOut) and the x of its line.
function Get-ChatDropTarget {
    param([string]$HitChatId = '', [int]$HitDepth = 0, [string[]]$Ancestors = @(), [double]$RelY = 0.5, [int]$X = 0, [int]$IconLeft = 0, [int]$Step = 16)
    if (-not $HitChatId) { return @{ Mode = 'Top'; ParentId = ''; HitChatId = ''; Edge = ''; Level = 0; LevelsOut = 0; LineX = 0 } }
    if ($RelY -ge 0.25 -and $RelY -le 0.75) { return @{ Mode = 'Attach'; ParentId = $HitChatId; HitChatId = $HitChatId; Edge = ''; Level = ($HitDepth + 1); LevelsOut = 0; LineX = 0 } }
    $above = @($Ancestors | Where-Object { $_ })
    $out = [Math]::Max(0, [int][Math]::Floor(($IconLeft - $X) / [double][Math]::Max(1, $Step)))
    $out = [Math]::Min($out, $above.Count)
    $parent = $(if ($out -lt $above.Count) { [string]$above[$out] } else { '' })
    return @{ Mode = 'Sibling'; ParentId = $parent; HitChatId = $HitChatId; Edge = $(if ($RelY -lt 0.25) { 'Before' } else { 'After' })
              Level = ([Math]::Max(0, $HitDepth - $out)); LevelsOut = $out; LineX = ($IconLeft - $out * $Step) }
}

# The chats a drag carries: all highlighted rows when the dragged row is one of several; else the ticked ones when the dragged
# row is ticked; else only that row.
function Get-ChatDragIds {
    param([Parameter(Mandatory)]$Ctx, [Parameter(Mandatory)]$Item)
    $id = [string]$Item.Tag.Chat.ChatId
    if ($Item.Selected -and $Ctx.List.SelectedItems.Count -gt 1) { return @($Ctx.List.SelectedItems | ForEach-Object { [string]$_.Tag.Chat.ChatId }) }
    if ($Ctx.Picked.ContainsKey($id)) { return @($Ctx.Picked.Keys) }
    return @($id)
}

# ---- feedback while dragging -------------------------------------------------------------------------------------------------

# What the pointer is over, as Get-ChatDropTarget says, for a point in the list's client area.
function Get-ChatDropTargetAt {
    param([Parameter(Mandatory)]$Ctx, [int]$X, [int]$Y)
    $d = $Ctx.Drag
    $item = $Ctx.List.GetItemAt($X, $Y)
    if (-not $item) { return (Get-ChatDropTarget) }
    $id = [string]$item.Tag.Chat.ChatId
    if (-not $d.Ancestors.ContainsKey($id)) { $d.Ancestors[$id] = @(Get-ChatAncestorIds -Map $d.Map -ChatId $id) }
    $b = $item.Bounds
    $step = [Math]::Max(1, $Ctx.List.SmallImageList.ImageSize.Width)
    $t = Get-ChatDropTarget -HitChatId $id -HitDepth $item.IndentCount -Ancestors $d.Ancestors[$id] -RelY (($Y - $b.Top) / [double][Math]::Max(1, $b.Height)) -X $X -IconLeft $item.GetBounds('Icon').Left -Step $step
    $t.Item = $item; $t.Top = $b.Top; $t.Bottom = $b.Bottom
    return $t
}

# Can the dragged chats go there? Worked out once per parent.
function Test-ChatDropAllowed {
    param([Parameter(Mandatory)]$Ctx, [string]$ParentId)
    $d = $Ctx.Drag
    if (-not $d.Plans.ContainsKey($ParentId)) { $d.Plans[$ParentId] = [bool](Get-ChatDropPlan -Rows $Ctx.Views -ChatIds $d.Ids -HitChatId $ParentId).Ok }
    return $d.Plans[$ParentId]
}

# The words for the status line while dragging.
function Get-ChatDropHint {
    param([Parameter(Mandatory)]$Ctx, $Target, [bool]$Allowed)
    $n = @($Ctx.Drag.Ids).Count; $what = $(if ($n -eq 1) { 'this chat' } else { "$n chats" })
    if (-not $Allowed) { return 'Not here: a chat cannot go under itself or under its own child sessions, and this would change nothing.' }
    $parent = Get-ChatRowTitle -Rows $Ctx.Views -ChatId $Target.ParentId
    if (-not $Target.ParentId) { return "Make $what top level." }
    return $(if ($Target.Mode -eq 'Attach') { "Put $what under '$parent'." } else { "Put $what at the same level, under '$parent'." })
}

# Lights the attach row, or shows the insertion line; nothing for a refused drop.
function Show-ChatDropMark {
    param([Parameter(Mandatory)]$Ctx, $Target, [bool]$Allowed)
    $d = $Ctx.Drag
    if ($d.Lit) { foreach ($sub in $d.Lit.Item.SubItems) { $sub.BackColor = $d.Lit.Back }; $d.Lit = $null }
    $d.Line.Visible = $false
    if (-not $Allowed -or -not $Target.Item) { return }
    if ($Target.Mode -eq 'Attach') {
        $d.Lit = @{ Item = $Target.Item; Back = $Target.Item.BackColor }
        foreach ($sub in $Target.Item.SubItems) { $sub.BackColor = [System.Drawing.Color]::FromArgb(205, 224, 250) }
    } elseif ($Target.Mode -eq 'Sibling') {
        $y = $(if ($Target.Edge -eq 'Before') { $Target.Top } else { $Target.Bottom })
        $d.Line.SetBounds([Math]::Max(0, $Target.LineX), ($y - 1), [Math]::Max(20, $Ctx.List.ClientSize.Width - $Target.LineX), 3)
        $d.Line.Visible = $true; $d.Line.BringToFront()
    }
}

function Start-ChatDrag {
    param([Parameter(Mandatory)]$Ctx, [Parameter(Mandatory)]$Item)
    $line = New-Object System.Windows.Forms.Panel
    $line.Height = 3; $line.BackColor = (Get-MainUiStyle).Accent; $line.Visible = $false; $line.Enabled = $false
    $Ctx.List.Controls.Add($line)
    $Ctx.Drag = @{ Ids = @(Get-ChatDragIds -Ctx $Ctx -Item $Item); Map = (Get-ChatParentMap -Rows $Ctx.Views); Ancestors = @{}; Plans = @{}; Key = $null; Lit = $null; Line = $line; Allowed = $false; Target = $null }
}

function Stop-ChatDrag {
    param([Parameter(Mandatory)]$Ctx)
    $d = $Ctx.Drag
    if (-not $d) { return }
    Show-ChatDropMark -Ctx $Ctx -Target $null -Allowed $false
    $Ctx.List.Controls.Remove($d.Line); $d.Line.Dispose()
    $Ctx.Drag = $null
}

# The pointer moved over the list while dragging (screen point): feedback and the effect.
function Update-ChatDragOver {
    param([Parameter(Mandatory)]$Ctx, [int]$ScreenX, [int]$ScreenY)
    $d = $Ctx.Drag
    if (-not $d) { return [System.Windows.Forms.DragDropEffects]::None }
    $pt = $Ctx.List.PointToClient((New-Object System.Drawing.Point($ScreenX, $ScreenY)))
    $t = Get-ChatDropTargetAt -Ctx $Ctx -X $pt.X -Y $pt.Y
    # the pointer moves a pixel at a time: the marks only change when the answer does
    $key = '{0}|{1}|{2}|{3}|{4}' -f $t.Mode, $t.HitChatId, $t.Edge, $t.LevelsOut, $t.ParentId
    if ($key -cne $d.Key) {
        $d.Key = $key; $d.Target = $t; $d.Allowed = (Test-ChatDropAllowed -Ctx $Ctx -ParentId $t.ParentId)
        Show-ChatDropMark -Ctx $Ctx -Target $t -Allowed $d.Allowed
        $Ctx.Status.Text = Get-ChatDropHint -Ctx $Ctx -Target $t -Allowed $d.Allowed
    }
    return $(if ($d.Allowed) { [System.Windows.Forms.DragDropEffects]::Move } else { [System.Windows.Forms.DragDropEffects]::None })
}

function Add-ChatDragDrop {
    param([Parameter(Mandatory)]$Ctx)
    $ctx = $Ctx
    $Ctx.List.AllowDrop = $true
    $Ctx.List.Add_ItemDrag({
        if ($_.Button -ne 'Left' -or $ctx.Busy) { return }
        Start-ChatDrag -Ctx $ctx -Item $_.Item
        try { [void]$ctx.List.DoDragDrop('chat-rows', [System.Windows.Forms.DragDropEffects]::Move) } finally { Stop-ChatDrag -Ctx $ctx; Update-ChatPanelStatusLine -Ctx $ctx }
    }.GetNewClosure())
    $Ctx.List.Add_DragOver({ $_.Effect = Update-ChatDragOver -Ctx $ctx -ScreenX $_.X -ScreenY $_.Y }.GetNewClosure())
    $Ctx.List.Add_DragLeave({ if ($ctx.Drag) { $ctx.Drag.Key = $null; Show-ChatDropMark -Ctx $ctx -Target $null -Allowed $false } }.GetNewClosure())
    $Ctx.List.Add_DragDrop({
        $d = $ctx.Drag
        if (-not $d) { return }
        [void](Update-ChatDragOver -Ctx $ctx -ScreenX $_.X -ScreenY $_.Y)
        if (-not $d.Allowed) { return }
        $ids = @($d.Ids); $parent = [string]$d.Target.ParentId
        # $ctx is this handler's closure variable, which an inner GetNewClosure does not capture: copy it to a local first
        $c = $ctx
        # staged after the drag has ended: the list is rebuilt, which must not happen inside the drag
        [void]$ctx.List.BeginInvoke([Action]({ Set-ChatPendingParent -Ctx $c -ChatIds $ids -ParentId $parent }.GetNewClosure()))
    }.GetNewClosure())
}

# The status line says "Loaded ... N chat(s)" again when a drag ends without a drop.
function Update-ChatPanelStatusLine {
    param([Parameter(Mandatory)]$Ctx)
    if ($Ctx.Pending -and $Ctx.Pending.Count) { return }
    $Ctx.Status.Text = [string]$Ctx.StatusBase
}
