# Ui.ChatOps.ps1 - Archive, Set parent and Merge on the chat list of a Claude profile: the right-click menu, the Delete key,
# the parent picker, drag and drop, the questions and the background run. The file work is Harness.ChatOps.ps1. They act on
# the ticked chats, else the selected ones. Claude writes its records back from memory, so a running profile is closed
# normally first and opened again after the change. Needs Ui.MainChats, Ui.ChatRestart and Ui.StorageActions. ASCII only.

function Get-ChatOpsTitleList {
    param([array]$Rows, [int]$Max = 10)
    $lines = @(@($Rows) | Select-Object -First $Max | ForEach-Object { '  - ' + $_.Title })
    if (@($Rows).Count -gt $Max) { $lines += '  ... and {0} more' -f (@($Rows).Count - $Max) }
    return ($lines -join "`n")
}

# The one question before a change. -Refused: @{ Title; Reason } left out. -Running: the profile has to restart.
function Get-ChatOpsPrompt {
    param([Parameter(Mandatory)][ValidateSet('Archive', 'SetParent', 'Merge')][string]$Kind, [array]$Rows, [array]$Refused = @(), $Keep, [string]$ParentTitle = '',
          [string]$ProfileName = '', [bool]$Running, [array]$Working = @(), [string]$TargetText = '')
    $n = @($Rows).Count
    $text = switch ($Kind) {
        'Archive' { "Archive {0} chat(s) of '{1}'?`n{2}`n`nThey are zipped into the archive ({3}) and can be restored from Storage > Archived." -f $n, $ProfileName, (Get-ChatOpsTitleList $Rows), $TargetText }
        'Merge' { "Keep '{0}' ({1}), archive {2} older:`n{3}`n`nTheir child sessions move under the kept chat. The older ones can be restored from Storage > Archived." -f $Keep.Title, $Keep.When, $n, (Get-ChatOpsTitleList $Rows) }
        'SetParent' { "{0}`n{1}" -f $(if ($ParentTitle) { "Put {0} chat(s) under '{1}'?" -f $n, $ParentTitle } else { 'Make {0} chat(s) top level?' -f $n }), (Get-ChatOpsTitleList $Rows) }
    }
    if (@($Refused).Count) { $text += "`n`nLeft out:`n" + ((@($Refused) | Select-Object -First 10 | ForEach-Object { '  - {0}: {1}' -f $_.Title, $_.Reason }) -join "`n") }
    if ($Running) {
        $stops = $(if (@($Working).Count) { 'This stops these Code sessions that are working now: ' + (@($Working | ForEach-Object { [string]$_.Title }) -join ', ') + '.' } else { 'No Code session is working now.' })
        $text += "`n`n'{0}' is running, so it closes to apply this and then opens again. {1}" -f $ProfileName, $stops
    }
    return $text
}

function Get-ChatOpsResultText {
    param([Parameter(Mandatory)][string]$Kind, [Parameter(Mandatory)]$Result, [hashtable]$Titles = @{})
    $parts = @(); $failed = @()
    $a = @($Result.Archived | Where-Object { $_ }); $m = @($Result.Moved | Where-Object { $_ })
    if ($a.Count) { $parts += 'Archived {0} of {1} chat(s).' -f @($a | Where-Object { $_.Ok }).Count, $a.Count }
    if ($m.Count) { $parts += 'Moved {0} of {1} chat(s) in the tree.' -f @($m | Where-Object { $_.Ok }).Count, $m.Count }
    foreach ($r in @($a + $m | Where-Object { -not $_.Ok })) { $failed += '"{0}": {1}' -f $(if ($Titles[$r.ChatId]) { $Titles[$r.ChatId] } else { $r.ChatId }), $r.Reason }
    return @{ Kind = $(if ($failed.Count) { 'warning' } else { 'message' }); Text = (($parts + $failed) -join ' ') }
}

# What to do: @{ Rows (shown in the question); ChatIds (to archive); Moves; Refused; Keep }, or @{ Problem } when nothing is left.
function Get-ChatOpsWork {
    param([Parameter(Mandatory)][string]$Kind, [array]$Views, [string[]]$ChatIds, [string]$ParentId = '', [array]$Working = @())
    $byId = @{}; foreach ($v in @($Views)) { $byId[[string]$v.Chat.ChatId] = $v }
    $busy = @{}; foreach ($w in @($Working)) { $busy[[string]$w.Id] = $true }
    $ids = @($ChatIds | Where-Object { $byId.ContainsKey($_) } | Select-Object -Unique)
    if ($Kind -eq 'SetParent') {
        $plan = Get-ChatReparentPlan -Rows $Views -ChatIds $ids -ParentId $ParentId
        $refused = @($plan.Refused | ForEach-Object { @{ Title = $byId[$_.ChatId].Title; Reason = $_.Reason } })
        if (-not $plan.Moves.Count) { return @{ Problem = $(if ($refused.Count) { $refused[0].Reason } else { 'Nothing to change.' }) } }
        return @{ Rows = @($plan.Moves | ForEach-Object { $byId[$_.ChatId] }); ChatIds = @(); Moves = $plan.Moves; Refused = $refused }
    }
    $refused = @($ids | Where-Object { $busy.ContainsKey($_) } | ForEach-Object { @{ Title = $byId[$_].Title; Reason = 'it is working now; wait until it ends.' } })
    $free = @($ids | Where-Object { -not $busy.ContainsKey($_) })
    if ($Kind -eq 'Archive') {
        if (-not $free.Count) { return @{ Problem = 'Nothing was archived: ' + $(if ($refused.Count) { 'the chosen chats are working now.' } else { 'no chat is chosen.' }) } }
        return @{ Rows = @($free | ForEach-Object { $byId[$_] }); ChatIds = $free; Moves = @(); Refused = $refused }
    }
    # Merge: a working chat can be the one that is kept, never one that is archived.
    $plan = Get-ChatMergePlan -Rows $Views -ChatIds $ids
    if (-not $plan) { return @{ Problem = 'Tick two or more chats to merge them.' } }
    $keepId = [string]$plan.Keep.Chat.ChatId
    $merge = Get-ChatMergePlan -Rows $Views -ChatIds (@($keepId) + @($free | Where-Object { $_ -ne $keepId }))
    if (-not $merge) { return @{ Problem = 'Nothing was merged: the older chats are working now.' } }
    $refused = @($refused | Where-Object { $_.Title -ne $plan.Keep.Title })
    return @{ Rows = $merge.Older; ChatIds = @($merge.Older | ForEach-Object { [string]$_.Chat.ChatId }); Moves = $merge.Moves; Refused = $refused; Keep = $merge.Keep }
}

# Closes a running profile the normal way. $false when it is still running afterwards.
function Stop-ChatOpsProfile {
    param([Parameter(Mandatory)]$Profile, [Parameter(Mandatory)][int]$ProcessId)
    $script:LastClaudeQuitMode = Stop-ProcessGracefully -ProcessId $ProcessId
    $deadline = (Get-Date).AddSeconds(15)
    while ((Get-RunningProfileMap)[([string]$Profile.Path).TrimEnd('\')] -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 300 }
    return (-not (Get-RunningProfileMap)[([string]$Profile.Path).TrimEnd('\')])
}

# Opens a profile again that Stop-ChatOpsProfile closed, and names what was working.
function Resume-ChatOpsProfile {
    param([Parameter(Mandatory)]$Profile)
    if (Invoke-LaunchProfile -Target $Profile) { Show-InterruptedNotice -Profile $Profile -QuitMode ([string]$script:LastClaudeQuitMode) }
}

# The archive target, asked for the first time like the Storage tab does. $null = the user cancelled.
function Get-ChatOpsTarget {
    if (-not (Get-StorageTargetSetting)) {
        $pick = Read-StorageTargetChoice -Choices (Get-StorageTargetChoices -SyncReady (Test-SyncReady))
        if (-not $pick) { return $null }
        Set-StorageTargetSetting -Kind $pick.Kind -Path $pick.Path
    }
    return (Resolve-StorageTarget)
}

# Asks, closes the profile when it runs, and starts the change in the background.
function Start-ChatOpsAction {
    param([Parameter(Mandatory)]$Ctx, [Parameter(Mandatory)][string]$Kind, [string[]]$ChatIds, [string]$ParentId = '')
    $profile = $Ctx.Profile
    if ($Ctx.Busy -or -not $profile -or -not @($ChatIds).Count) { return }
    $closed = $false
    try {
        $working = @(Get-ClaudeWorkingSessions -Profile $profile)
        $work = Get-ChatOpsWork -Kind $Kind -Views $Ctx.Views -ChatIds $ChatIds -ParentId $ParentId -Working $working
        if ($work.Problem) { Show-ChatPanelResult -Ctx $Ctx -Result @{ Kind = 'warning'; Text = $work.Problem }; return }
        $target = $null
        if ($work.ChatIds.Count) { $target = Get-ChatOpsTarget; if (-not $target) { return } }
        $live = (Get-RunningProfileMap)[([string]$profile.Path).TrimEnd('\')]
        $parent = @($Ctx.Views | Where-Object { [string]$_.Chat.ChatId -eq $ParentId })[0]
        $ask = Get-ChatOpsPrompt -Kind $Kind -Rows $work.Rows -Refused $work.Refused -Keep $work.Keep -ParentTitle ([string]$parent.Title) -ProfileName ([string]$profile.Name) -Running ([bool]$live) -Working $working -TargetText $(if ($target) { Get-StorageTargetText })
        if ((Show-Message $ask 'Chats' 'YesNo' 'Warning') -ne 'Yes') { return }
        if ($live) {
            Save-InterruptedSessions -Profile $profile -Sessions @(Get-ClaudeWorkingSessions -Profile $profile)   # read again: the box may have been open for a while
            if (-not (Stop-ChatOpsProfile -Profile $profile -ProcessId $live)) {
                Save-InterruptedSessions -Profile $profile -Sessions @()
                Show-ChatPanelResult -Ctx $Ctx -Result @{ Kind = 'error'; Text = "'$($profile.Name)' did not quit, so nothing was changed." }
                return
            }
            $closed = $true
        }
        $roots = Get-StorageRootsFromConfig -Config $null
        $request = @{ Roots = $roots; Profile = @{ Id = [string]$profile.Id; Name = [string]$profile.Name; SessionRoot = (Get-CodeSessionRoot -TargetProfile $profile) }
                      ChatIds = @($work.ChatIds); Moves = @($work.Moves); Target = $target; MachineId = (Get-StorageThisMachine); Running = (Get-StorageRunningIds -Roots $roots) }
        $titles = @{}; foreach ($v in $Ctx.Views) { $titles[[string]$v.Chat.ChatId] = [string]$v.Title }
        $reopen = $(if ($closed) { $profile })
        Start-ChatOpsJob -Ctx $Ctx -Script "param(`$A, `$Progress, `$Cancel)`nInvoke-ChatOps -Request `$A -Progress `$Progress -CancelToken `$Cancel" -Arguments $request -Total ($request.ChatIds.Count + $request.Moves.Count) `
            -Done { param($c, $job) Complete-ChatOpsJob -Ctx $c -Job $job -Kind $Kind -Titles $titles -Reopen $reopen }.GetNewClosure()
        $closed = $false   # the job opens it again when it ends
    } catch {
        Write-HarnessLog "Chats ${Kind}: $($_.Exception.Message)"
        Show-ChatPanelResult -Ctx $Ctx -Result @{ Kind = 'error'; Text = "$Kind failed: $($_.Exception.Message)" }
    } finally { if ($closed) { Resume-ChatOpsProfile -Profile $profile } }
}

# Runs script text in the background with the progress bar of the panel; -Done (Ctx, Job) runs on the window's thread.
function Start-ChatOpsJob {
    param([Parameter(Mandatory)]$Ctx, [Parameter(Mandatory)][string]$Script, [Parameter(Mandatory)]$Arguments, [int]$Total = 0, [string]$Text = 'Working on the chats...', [Parameter(Mandatory)][scriptblock]$Done)
    $job = Start-StorageJob -Script $Script -Arguments $Arguments -Total $Total
    $Ctx.Busy = $true; Update-ChatButtons -Ctx $Ctx
    $Ctx.Status.Text = $Text; Set-ChatJobProgress -Ctx $Ctx -Progress $job.Progress
    $timer = New-Object System.Windows.Forms.Timer
    $timer.Interval = 300
    $state = @{ Ctx = $Ctx; Job = $job; Timer = $timer; Done = $Done }
    $timer.Add_Tick({
        if (-not $state.Job.Progress['Finished']) { Set-ChatJobProgress -Ctx $state.Ctx -Progress $state.Job.Progress; return }
        $state.Timer.Stop(); $state.Timer.Dispose()
        & $state.Done $state.Ctx $state.Job
    }.GetNewClosure())
    $timer.Start()
}

function Complete-ChatOpsJob {
    param([Parameter(Mandatory)]$Ctx, [Parameter(Mandatory)]$Job, [Parameter(Mandatory)][string]$Kind, [hashtable]$Titles = @{}, $Reopen)
    $p = $Job.Progress
    $Ctx.Busy = $false; Hide-ChatJobProgress -Ctx $Ctx
    # Runs in a timer tick: an error here must not reach WinForms' "Unhandled exception" box.
    try {
        Close-StorageScan -Scan $Job
        $res = $(if ($p['Error']) { @{ Kind = 'error'; Text = "$Kind failed: $($p['Error'])" } } else { Get-ChatOpsResultText -Kind $Kind -Result @($p['Result'])[0] -Titles $Titles })
        $Ctx.Picked = @{}
        try { Update-ChatPanel -Ctx $Ctx -Load } catch { Write-HarnessLog "Chats ${Kind}: reading the chats again failed: $($_.Exception.Message)" }
        Show-ChatPanelResult -Ctx $Ctx -Result $res
    } catch {
        Write-HarnessLog "Chats ${Kind}: finishing failed: $($_.Exception.Message)"
        $Ctx.Status.Text = "$Kind ended, but finishing it failed: $($_.Exception.Message)"
    }
    if ($Reopen) { Resume-ChatOpsProfile -Profile $Reopen }
}

# ---- the parent picker -------------------------------------------------------------------------------------------------------

# Built apart from Show-ChatParentPicker so it can be checked and drawn without showing it. The dialog's Tag holds the
# controls; DialogResult OK = the row in the list, Yes = Make top level.
function New-ChatParentPicker {
    param([array]$Candidates, [int]$Count = 1)
    $s = Get-MainUiStyle
    $dlg = New-Object System.Windows.Forms.Form
    $dlg.Text = $(if ($Count -eq 1) { 'Set parent' } else { "Set parent of $Count chats" })
    $dlg.ClientSize = New-Object System.Drawing.Size(520, 420); $dlg.FormBorderStyle = 'FixedDialog'; $dlg.MaximizeBox = $false; $dlg.MinimizeBox = $false
    $dlg.StartPosition = 'CenterParent'; $dlg.BackColor = $s.Bg; $dlg.ForeColor = $s.Ink
    $search = New-Object System.Windows.Forms.TextBox
    $search.Location = New-Object System.Drawing.Point(12, 12); $search.Size = New-Object System.Drawing.Size(496, 24)
    $list = New-Object System.Windows.Forms.ListView
    $list.View = 'Details'; $list.FullRowSelect = $true; $list.MultiSelect = $false; $list.HideSelection = $false
    $list.Location = New-Object System.Drawing.Point(12, 44); $list.Size = New-Object System.Drawing.Size(496, 322)
    foreach ($c in @(@('Title', 260), @('Folder', 120), @('Last active', 90))) { [void]$list.Columns.Add($c[0], $c[1]) }
    $top = New-MainButton -Text 'Make top level' -X 12 -Width 130; $top.Location = New-Object System.Drawing.Point(12, 378); $top.DialogResult = 'Yes'
    $ok = New-MainButton -Text 'Set parent' -X 308 -Width 100; $ok.Location = New-Object System.Drawing.Point(308, 378); $ok.DialogResult = 'OK'; $ok.Enabled = $false
    $cancel = New-MainButton -Text 'Cancel' -X 416 -Width 92; $cancel.Location = New-Object System.Drawing.Point(416, 378); $cancel.DialogResult = 'Cancel'
    foreach ($c in $search, $list, $top, $ok, $cancel) { $dlg.Controls.Add($c) }
    $dlg.AcceptButton = $ok; $dlg.CancelButton = $cancel
    $ui = @{ Search = $search; List = $list; Ok = $ok; Top = $top; Candidates = @($Candidates) }
    $dlg.Tag = $ui
    $search.Add_TextChanged({ Update-ChatParentPicker -Ui $ui }.GetNewClosure())
    $list.Add_SelectedIndexChanged({ $ui.Ok.Enabled = ($ui.List.SelectedItems.Count -eq 1) }.GetNewClosure())
    $list.Add_DoubleClick({ if ($ui.List.SelectedItems.Count -eq 1) { $ui.Ok.FindForm().DialogResult = 'OK' } }.GetNewClosure())
    Update-ChatParentPicker -Ui $ui
    return $dlg
}

function Update-ChatParentPicker {
    param([Parameter(Mandatory)]$Ui)
    $text = $Ui.Search.Text.Trim()
    $Ui.List.BeginUpdate(); $Ui.List.Items.Clear()
    foreach ($v in $Ui.Candidates) {
        if ($text -and ([string]$v.Title + ' ' + [string]$v.Folder).IndexOf($text, [StringComparison]::OrdinalIgnoreCase) -lt 0) { continue }
        $it = New-Object System.Windows.Forms.ListViewItem([string]$v.Title)
        $it.Tag = [string]$v.Chat.ChatId
        foreach ($t in $v.Folder, $v.When) { [void]$it.SubItems.Add([string]$t) }
        [void]$Ui.List.Items.Add($it)
    }
    $Ui.List.EndUpdate()
    $Ui.Ok.Enabled = $false
}

# The chosen parent id, '' for top level, $null when cancelled.
function Show-ChatParentPicker {
    param([array]$Candidates, [int]$Count = 1)
    $dlg = New-ChatParentPicker -Candidates $Candidates -Count $Count
    try {
        switch ([string]$dlg.ShowDialog()) {
            'Yes' { return '' }
            'OK' { if ($dlg.Tag.List.SelectedItems.Count) { return [string]$dlg.Tag.List.SelectedItems[0].Tag } }
        }
        return $null
    } finally { $dlg.Dispose() }
}

# ---- the menu, the Delete key, drag and drop ----------------------------------------------------------------------------------

function Get-ChatOpsIds {
    param([Parameter(Mandatory)]$Ctx)
    return @(Get-ChatPanelSelections -Ctx $Ctx | ForEach-Object { [string]$_.Chat.ChatId })
}

# A dragged row takes all ticked chats with it when it is ticked, else the selected rows when it is one of them.
function Get-ChatDragIds {
    param([Parameter(Mandatory)]$Ctx, [Parameter(Mandatory)]$Item)
    $id = [string]$Item.Tag.Chat.ChatId
    if ($Ctx.Picked.ContainsKey($id)) { return @($Ctx.Picked.Keys) }
    if ($Item.Selected) { return @($Ctx.List.SelectedItems | ForEach-Object { [string]$_.Tag.Chat.ChatId }) }
    return @($id)
}

# The chat under a screen point, '' for empty space or a group header.
function Get-ChatDropHit {
    param([Parameter(Mandatory)]$Ctx, [int]$X, [int]$Y)
    $pt = $Ctx.List.PointToClient((New-Object System.Drawing.Point($X, $Y)))
    $item = $Ctx.List.GetItemAt($pt.X, $pt.Y)
    return $(if ($item) { [string]$item.Tag.Chat.ChatId } else { '' })
}

function Add-ChatOpsDragDrop {
    param([Parameter(Mandatory)]$Ctx)
    $ctx = $Ctx
    $Ctx.List.AllowDrop = $true
    $Ctx.List.Add_ItemDrag({
        if ($_.Button -ne 'Left' -or $ctx.Busy) { return }
        $ctx.Dragged = @(Get-ChatDragIds -Ctx $ctx -Item $_.Item); $ctx.DragHit = $null
        try { [void]$ctx.List.DoDragDrop('chat-rows', [System.Windows.Forms.DragDropEffects]::Move) } finally { $ctx.Dragged = $null }
    }.GetNewClosure())
    $Ctx.List.Add_DragOver({
        if (-not $ctx.Dragged) { $_.Effect = [System.Windows.Forms.DragDropEffects]::None; return }
        $hit = Get-ChatDropHit -Ctx $ctx -X $_.X -Y $_.Y
        # this event repeats with every mouse move: the answer is worked out once per row
        if ($ctx.DragHit -cne $hit) { $ctx.DragHit = $hit; $ctx.DragOk = (Get-ChatDropPlan -Rows $ctx.Views -ChatIds $ctx.Dragged -HitChatId $hit).Ok }
        $_.Effect = $(if ($ctx.DragOk) { [System.Windows.Forms.DragDropEffects]::Move } else { [System.Windows.Forms.DragDropEffects]::None })
    }.GetNewClosure())
    $Ctx.List.Add_DragDrop({
        if (-not $ctx.Dragged) { return }
        $ids = @($ctx.Dragged); $hit = Get-ChatDropHit -Ctx $ctx -X $_.X -Y $_.Y
        # asked after the drag has ended: a box opened inside it would leave the drag source frozen
        [void]$ctx.List.BeginInvoke([Action]({ Start-ChatOpsAction -Ctx $ctx -Kind 'SetParent' -ChatIds $ids -ParentId $hit }.GetNewClosure()))
    }.GetNewClosure())
}

function Invoke-ChatSetParent {
    param([Parameter(Mandatory)]$Ctx)
    $ids = @(Get-ChatOpsIds -Ctx $Ctx)
    if (-not $ids.Count) { return }
    $parent = Show-ChatParentPicker -Candidates @(Get-ChatParentCandidates -Rows $Ctx.Views -ChatIds $ids) -Count $ids.Count
    if ($null -ne $parent) { Start-ChatOpsAction -Ctx $Ctx -Kind 'SetParent' -ChatIds $ids -ParentId $parent }
}

# Claude profiles only: other harnesses keep their chats differently.
function Add-ChatOpsMenu {
    param([Parameter(Mandatory)]$Ctx)
    if ([string]$Ctx.Harness.Name -ne 'claude') { return }
    $ctx = $Ctx
    $menu = $Ctx.List.ContextMenuStrip
    [void]$menu.Items.Add((New-Object System.Windows.Forms.ToolStripSeparator))
    $items = @{}
    foreach ($d in @(@('SetParent', 'Set parent...'), @('TopLevel', 'Make top level'), @('Merge', 'Merge into the newer'), @('Content', 'Merge content...'), @('Archive', 'Archive...'))) {
        $mi = New-Object System.Windows.Forms.ToolStripMenuItem($d[1])
        $mi.Tag = $d[0]
        [void]$menu.Items.Add($mi); $items[$d[0]] = $mi
    }
    $items.Archive.ShortcutKeyDisplayString = 'Del'
    $items.SetParent.Add_Click({ Invoke-ChatSetParent -Ctx $ctx }.GetNewClosure())
    $items.TopLevel.Add_Click({ Start-ChatOpsAction -Ctx $ctx -Kind 'SetParent' -ChatIds (Get-ChatOpsIds -Ctx $ctx) -ParentId '' }.GetNewClosure())
    $items.Merge.Add_Click({ Start-ChatOpsAction -Ctx $ctx -Kind 'Merge' -ChatIds (Get-ChatOpsIds -Ctx $ctx) }.GetNewClosure())
    $items.Content.Add_Click({ Start-ChatContentMerge -Ctx $ctx -ChatIds (Get-ChatOpsIds -Ctx $ctx) }.GetNewClosure())
    $items.Archive.Add_Click({ Start-ChatOpsAction -Ctx $ctx -Kind 'Archive' -ChatIds (Get-ChatOpsIds -Ctx $ctx) }.GetNewClosure())
    $menu.Add_Opening({
        $n = @(Get-ChatOpsIds -Ctx $ctx).Count
        foreach ($k in 'SetParent', 'TopLevel', 'Archive') { $items[$k].Enabled = ($n -ge 1 -and -not $ctx.Busy) }
        foreach ($k in 'Merge', 'Content') { $items[$k].Enabled = ($n -ge 2 -and -not $ctx.Busy) }
    }.GetNewClosure())
    $Ctx.OpsMenu = $items
    $Ctx.List.Add_KeyDown({
        if ($_.KeyCode -eq 'Delete') { Start-ChatOpsAction -Ctx $ctx -Kind 'Archive' -ChatIds (Get-ChatOpsIds -Ctx $ctx); $_.Handled = $true }
    }.GetNewClosure())
    Add-ChatOpsDragDrop -Ctx $Ctx
}
