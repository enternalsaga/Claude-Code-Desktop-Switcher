# Ui.ChatStaging.ps1 - drag and drop, "Set parent..." and "Make top level" do not write at once: each records a pending
# parent change in $Ctx.Pending (chat id -> new parent id, '' = top level). The tree is drawn with the pending parents applied
# and the moved rows are marked; Apply (N) writes them in one batch (the re-parent job of Ui.ChatOps), Discard drops them.
# A pending change that ends where the chat already is is removed. Needs Ui.MainChats, Ui.ChatTree and Harness.ChatOps.
# ASCII only.

# ---- the pending set (pure) ----------------------------------------------------------------------------------------------------

# The rows with the pending parents applied: a moved row is a copy whose chat has the new parent and a Moved mark. $Pending
# is chat id -> parent id; ids that are not in $Views are ignored.
function Get-ChatViewsWithPending {
    param([array]$Views, [hashtable]$Pending)
    if (-not $Pending -or -not $Pending.Count) { return @($Views) }
    return @(foreach ($v in @($Views)) {
        if (-not $v) { continue }
        $id = [string]$v.Chat.ChatId
        if (-not $Pending.ContainsKey($id)) { $v; continue }
        $chat = $v.Chat.PSObject.Copy()
        $chat | Add-Member -NotePropertyName SpawnedFrom -NotePropertyValue ([string]$Pending[$id]) -Force
        $chat | Add-Member -NotePropertyName Parent -NotePropertyValue '' -Force
        $row = $v.PSObject.Copy(); $row.Chat = $chat
        $row | Add-Member -NotePropertyName Moved -NotePropertyValue $true -Force
        $row
    })
}

# Adds the moves of a plan (@{ ChatId; ParentId }) to the set; one that puts a chat back under the parent it has in the
# records is taken out again.
function Set-ChatPendingMoves {
    param([Parameter(Mandatory)]$Ctx, [array]$Moves)
    $orig = @{}; foreach ($v in @($Ctx.BaseViews)) { if ($v) { $orig[[string]$v.Chat.ChatId] = Get-ChatParentId $v.Chat } }
    foreach ($m in @($Moves)) {
        $id = [string]$m.ChatId
        if (-not $orig.ContainsKey($id)) { continue }
        if ([string]$orig[$id] -ceq [string]$m.ParentId) { $Ctx.Pending.Remove($id) } else { $Ctx.Pending[$id] = [string]$m.ParentId }
    }
    if ($Ctx.Pending.Count -and -not $Ctx.PendingFor) { $Ctx.PendingFor = Get-MainCacheKey -Harness $Ctx.Harness.Name -Profile $Ctx.Profile }
    if (-not $Ctx.Pending.Count) { $Ctx.PendingFor = '' }
}

# The pending set as the moves the re-parent job takes, in list order.
function Get-ChatPendingMoves {
    param([Parameter(Mandatory)]$Ctx)
    return @(foreach ($v in @($Ctx.BaseViews)) {
        $id = [string]$v.Chat.ChatId
        if ($Ctx.Pending.ContainsKey($id)) { @{ ChatId = $id; ParentId = [string]$Ctx.Pending[$id]; ParentTitle = (Get-ChatRowTitle -Rows $Ctx.BaseViews -ChatId ([string]$Ctx.Pending[$id])) } }
    })
}

# What Start-ChatOpsAction needs for a set of pending moves: the moved rows in the order of the moves.
function Get-ChatOpsMovesWork {
    param([array]$Views, [array]$Moves)
    $byId = @{}; foreach ($v in @($Views)) { $byId[[string]$v.Chat.ChatId] = $v }
    $moves = @($Moves | Where-Object { $byId.ContainsKey([string]$_.ChatId) })
    if (-not $moves.Count) { return @{ Problem = 'Nothing to change.' } }
    return @{ Rows = @($moves | ForEach-Object { $byId[[string]$_.ChatId] }); ChatIds = @(); Moves = $moves; Refused = @() }
}

# ---- the panel -------------------------------------------------------------------------------------------------------------------

function Get-ChatMovedColor { return [System.Drawing.Color]::FromArgb(30, 90, 200) }

# A moved row: blue text and a hint in the tooltip.
function Set-ChatMovedMark {
    param([Parameter(Mandatory)]$Item)
    $Item.ForeColor = Get-ChatMovedColor
    $Item.ToolTipText = 'Moved, not written yet. Apply writes it, Discard drops it.'
}

# Apply (N) and Discard sit in a strip under the head, shown only while something is pending.
function Add-ChatStagingControls {
    param([Parameter(Mandatory)]$Ctx)
    $Ctx.Pending = @{}; $Ctx.PendingFor = ''; $Ctx.BaseViews = @()
    $s = Get-MainUiStyle
    # a strip under the head of the panel, shown only while something is pending (the button bar below the list is full)
    $bar = New-Object System.Windows.Forms.Panel
    $bar.Dock = 'Top'; $bar.Height = 40; $bar.Visible = $false; $bar.BackColor = [System.Drawing.Color]::FromArgb(232, 240, 252)
    $hint = New-Object System.Windows.Forms.Label
    $hint.AutoSize = $false; $hint.Location = New-Object System.Drawing.Point(8, 0); $hint.Size = New-Object System.Drawing.Size(380, 40); $hint.TextAlign = 'MiddleLeft'; $hint.ForeColor = (Get-ChatMovedColor)
    $apply = New-MainButton -Text 'Apply (0)' -X 396 -Width 110; $apply.BackColor = $s.Accent; $apply.ForeColor = [System.Drawing.Color]::White
    $discard = New-MainButton -Text 'Discard' -X 514 -Width 84
    foreach ($c in $hint, $apply, $discard) { $bar.Controls.Add($c) }
    $Ctx.Panel.Controls.Add($bar)
    $Ctx.Panel.Controls.SetChildIndex($bar, $Ctx.Panel.Controls.GetChildIndex($Ctx.Title.Parent))   # right under the head
    $Ctx.PendingBar = $bar; $Ctx.PendingHint = $hint; $Ctx.ApplyButton = $apply; $Ctx.DiscardButton = $discard
    $ctx = $Ctx
    $apply.Add_Click({ Invoke-ChatPendingApply -Ctx $ctx }.GetNewClosure())
    $discard.Add_Click({ Clear-ChatPending -Ctx $ctx -Redraw }.GetNewClosure())
}

function Update-ChatPendingBar {
    param([Parameter(Mandatory)]$Ctx)
    if (-not $Ctx.ApplyButton) { return }
    $n = $Ctx.Pending.Count
    $Ctx.ApplyButton.Text = "Apply ($n)"
    $Ctx.PendingHint.Text = "$n chat(s) moved. Nothing is written until Apply."
    foreach ($b in $Ctx.ApplyButton, $Ctx.DiscardButton) { $b.Enabled = -not $Ctx.Busy }
    $Ctx.PendingBar.Visible = [bool]$n
}

function Clear-ChatPending {
    param([Parameter(Mandatory)]$Ctx, [switch]$Redraw)
    $Ctx.Pending = @{}; $Ctx.PendingFor = ''
    $Ctx.Views = $Ctx.BaseViews   # what the action that asked goes on with must see the records, not the dropped moves
    if ($Redraw) { Update-ChatPanel -Ctx $Ctx; Show-ChatPanelResult -Ctx $Ctx -Result @{ Kind = 'message'; Text = 'The pending moves were dropped.' } }
}

# Stages "these chats go under this parent" ('' = top level). The plan is made on the tree as it is drawn (pending moves
# applied), so a second move builds on the first. A refused move says why.
function Set-ChatPendingParent {
    param([Parameter(Mandatory)]$Ctx, [string[]]$ChatIds, [string]$ParentId = '')
    if ($Ctx.Busy -or -not @($ChatIds).Count) { return }
    $plan = Get-ChatReparentPlan -Rows $Ctx.Views -ChatIds $ChatIds -ParentId $ParentId
    if (-not $plan.Moves.Count) {
        Show-ChatPanelResult -Ctx $Ctx -Result @{ Kind = 'warning'; Text = $(if ($plan.Refused.Count) { [string]$plan.Refused[0].Reason } else { 'Nothing to change.' }) }
        return
    }
    Set-ChatPendingMoves -Ctx $Ctx -Moves $plan.Moves
    Update-ChatPanel -Ctx $Ctx
    $n = $Ctx.Pending.Count
    Show-ChatPanelResult -Ctx $Ctx -Result @{ Kind = 'message'; Text = $(if ($n) { "$n move(s) pending: Apply writes them, Discard drops them." } else { 'Back to where it was: nothing is pending.' }) }
}

# Writes the pending moves in one batch (the question, closing a running profile and the job are Start-ChatOpsAction's).
function Invoke-ChatPendingApply {
    param([Parameter(Mandatory)]$Ctx)
    $moves = @(Get-ChatPendingMoves -Ctx $Ctx)
    if ($moves.Count) { Start-ChatOpsAction -Ctx $Ctx -Kind 'SetParent' -Moves $moves }
}

# ---- before something else would lose the pending moves ------------------------------------------------------------------------

# "N pending moves": Yes applies them, No drops them, Cancel goes back (-NoCancel: the profile is already switched, so there
# is nothing to go back to). Returns what was done: Apply | Discard | Cancel.
function Request-ChatPendingDecision {
    param([Parameter(Mandatory)]$Ctx, [switch]$NoCancel)
    $text = "{0} pending move(s) in the chat tree are not written yet.`n`nYes: apply them`nNo: drop them{1}" -f $Ctx.Pending.Count, $(if ($NoCancel) { '' } else { "`nCancel: go back" })
    $answer = [string](Show-Message $text 'Chats' $(if ($NoCancel) { 'YesNo' } else { 'YesNoCancel' }) 'Question')
    if ($answer -eq 'Yes') { Invoke-ChatPendingApply -Ctx $Ctx; return 'Apply' }
    if ($answer -eq 'No') { Clear-ChatPending -Ctx $Ctx; return 'Discard' }
    return 'Cancel'
}

# $true when the caller may go on with its own action: nothing was pending, or it was dropped. Applying is a job that ends
# later, so after Apply (and Cancel) the action does not run; the user does it again.
function Confirm-ChatPending {
    param([Parameter(Mandatory)]$Ctx)
    if (-not $Ctx.Pending -or -not $Ctx.Pending.Count) { return $true }
    return ((Request-ChatPendingDecision -Ctx $Ctx) -eq 'Discard')
}

# Called by Update-ChatPanel before it redraws: a refresh asks like Confirm-ChatPending; a switch to another profile has
# already happened in the profile list, so it can only apply or drop.
function Test-ChatPanelMayRedraw {
    param([Parameter(Mandatory)]$Ctx, $Profile, [switch]$Load)
    if (-not $Ctx.Pending -or -not $Ctx.Pending.Count) { return $true }
    if ((Get-MainCacheKey -Harness $Ctx.Harness.Name -Profile $Profile) -cne [string]$Ctx.PendingFor) { return ((Request-ChatPendingDecision -Ctx $Ctx -NoCancel) -ne 'Cancel') }
    if ($Load) { return (Confirm-ChatPending -Ctx $Ctx) }
    return $true
}

# Closing the window ends the app: every panel with pending moves asks. $false = do not close.
function Confirm-ChatPendingAll {
    foreach ($ctx in @((Get-MainState).Panels.Values)) {
        if ($ctx.Pending -and $ctx.Pending.Count -and -not (Confirm-ChatPending -Ctx $ctx)) { return $false }
    }
    return $true
}
