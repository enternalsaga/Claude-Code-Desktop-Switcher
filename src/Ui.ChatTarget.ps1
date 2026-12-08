# Ui.ChatTarget.ps1 - the "To" box next to Move in the chat panel, what Move does with it, and the "In target" column.
# The profile to move to is chosen once in the box; Move then sends the selected chats straight there. The column tells, per
# chat, how that profile's copy compares. The functions at the top are plain logic (tested without a window). Needs
# Ui.MainChats, Ui.MainChatActions and Ui.Harness. ASCII only.

# ---- plain logic ---------------------------------------------------------------------------------------------------------

# "<Harness> / <Profile>", as the move dialog listed it.
function Get-ChatTargetLabel {
    param([Parameter(Mandatory)]$Target)
    $h = Get-Harness -Name $Target.Harness
    return ('{0} / {1}' -f $(if ($h) { Get-HarnessDisplayName $h } else { [string]$Target.Harness }), $Target.Name)
}

# What the box remembers: harness|profile id.
function Get-ChatTargetKey {
    param([Parameter(Mandatory)]$Target)
    return ('{0}|{1}' -f $Target.Harness, $Target.Id)
}

# The index of the target the box shows first: the remembered one when it is still listed, else the first; -1 for none.
function Select-ChatTargetDefault {
    param([array]$Targets, [string]$Remembered)
    $Targets = @($Targets)
    for ($i = 0; $i -lt $Targets.Count; $i++) { if ($Remembered -and (Get-ChatTargetKey -Target $Targets[$i]) -eq $Remembered) { return $i } }
    return $(if ($Targets.Count) { 0 } else { -1 })
}

# Cheap sign that a chat store changed: how many chat files and the newest write time (a listing, no file is opened).
function Get-ChatTargetStampOf {
    param([array]$Files)
    $newest = [long]0; foreach ($f in @($Files)) { if ($f.LastWriteTimeUtc.Ticks -gt $newest) { $newest = $f.LastWriteTimeUtc.Ticks } }
    return ('{0}|{1}' -f @($Files).Count, $newest)
}

function Get-ChatTargetStamp {
    param($Target)
    try {
        $store = Get-CodeSessionStore -Target $Target
        if (-not $store) { return '' }
        return (Get-ChatTargetStampOf -Files @(Get-ChildItem -LiteralPath $store.FullName -File -Filter 'local_*.json' -ErrorAction SilentlyContinue))
    } catch { return '' }
}

# The chats a Claude profile holds, read once: ChatId (the file name) -> @{ At; Title; Previous } (activity in ms, title,
# earlier titles). Empty for any other harness and for a profile without a chat store.
function Read-ChatTargetIndex {
    param($Target, [ref]$Stamp)
    $index = @{}
    if ($Stamp) { $Stamp.Value = '' }
    if (-not $Target -or [string]$Target.Harness -ne 'claude') { return $index }
    try {
        $store = Get-CodeSessionStore -Target $Target
        if (-not $store) { return $index }
        $files = @(Get-ChildItem -LiteralPath $store.FullName -File -Filter 'local_*.json' -ErrorAction SilentlyContinue)
        if ($Stamp) { $Stamp.Value = Get-ChatTargetStampOf -Files $files }
        foreach ($f in $files) {
            $d = Read-ChatHead $f
            $index[$f.BaseName] = [pscustomobject]@{ At = (Get-SessionActivity $d $f); Title = $(if ($d) { [string]$d.title }); Previous = $(if ($d) { $d.previousTitles }) }
        }
    } catch { }
    return $index
}

# The "In target" text of a chat against the index of the target: '' (not there, or no comparison), older (Move updates the
# copy), renamed (Move only renames it, whether the copy is equal or newer), newer (Move keeps it), up to date.
function Get-ChatTargetStatus {
    param([Parameter(Mandatory)]$Chat, $Index)
    if ($null -eq $Index) { return '' }
    $there = $Index[[string]$Chat.ChatId]
    if ($null -eq $there) { return '' }
    $mine = [double]$Chat.Activity
    if ($there.At -lt $mine) { return 'older' }
    # Equal or newer target: Move keeps its content but still gives it the source's title when the target did not rename it last.
    if (Test-TitleNeedsSync ([string]$Chat.Title) ([string]$there.Title) $there.Previous) { return 'renamed' }
    return $(if ($there.At -gt $mine) { 'newer' } else { 'up to date' })
}

# ---- the panel -----------------------------------------------------------------------------------------------------------

# Puts "To [box]" right of the Move button. The bar lays itself out again whenever it is resized: the buttons in a row, the box
# taking what is left before the MCP bridge button at the right edge (between 60 and 190 px, so nothing overlaps at the
# smallest window); its list is wider than the box so a long profile name still reads in full.
function Add-ChatTargetControls {
    param([Parameter(Mandatory)]$Ctx)
    $s = Get-MainUiStyle
    $label = New-Object System.Windows.Forms.Label
    $label.Text = 'To'; $label.ForeColor = $s.Muted; $label.Top = 14; $label.Size = New-Object System.Drawing.Size(22, 18)
    $box = New-Object System.Windows.Forms.ComboBox
    $box.DropDownStyle = 'DropDownList'; $box.Top = 9; $box.Height = 24; $box.DropDownWidth = 240
    $Ctx.ButtonBar.Controls.Add($label); $Ctx.ButtonBar.Controls.Add($box)
    $Ctx.TargetBox = $box; $Ctx.Targets = @(); $Ctx.TargetsFor = $null; $Ctx.TargetIndexFor = ''; $Ctx.TargetIndex = $null; $Ctx.TargetTip = New-Object System.Windows.Forms.ToolTip
    $ctx = $Ctx
    $place = {
        $b = $ctx.Buttons; $x = 8
        foreach ($n in 'Continue', 'Move') { $b[$n].Left = $x; $x += $b[$n].Width + 8 }
        $label.Left = $x; $box.Left = $label.Right + 2
        $after = 0; foreach ($n in 'Push', 'Pull', 'Choose') { $after += $b[$n].Width + 8 }
        $mcp = $(if ($ctx.McpButton) { $ctx.McpButton.Width + 12 + 8 } else { 12 })
        $box.Width = [Math]::Max(60, [Math]::Min(190, $ctx.ButtonBar.ClientSize.Width - $mcp - $box.Left - 8 - $after))
        $x = $box.Right + 8
        foreach ($n in 'Push', 'Pull', 'Choose') { $b[$n].Left = $x; $x += $b[$n].Width + 8 }
    }.GetNewClosure()
    $Ctx.ButtonBar.Add_Layout($place); & $place
    $box.Add_SelectedIndexChanged({ if (-not $ctx.TargetFilling) { Set-ChatTargetChoice -Ctx $ctx } }.GetNewClosure())
}

# The profile chosen in the box, or $null.
function Get-ChatTargetSelected {
    param([Parameter(Mandatory)]$Ctx)
    if (-not $Ctx.TargetBox) { return $null }
    $i = $Ctx.TargetBox.SelectedIndex
    if ($i -lt 0 -or $i -ge @($Ctx.Targets).Count) { return $null }
    return @($Ctx.Targets)[$i]
}

# Fills the box with the profiles the chats of the panel's profile can move to. Redone only when the panel's profile changes
# (or -Force, after Load): it asks every harness for its profiles. Keeps the choice when it is still listed.
function Update-ChatTargetChoices {
    param([Parameter(Mandatory)]$Ctx, [switch]$Force)
    if (-not $Ctx.TargetBox) { return }
    $key = Get-MainCacheKey -Harness $Ctx.Harness.Name -Profile $Ctx.Profile
    if (-not $Force -and $null -ne $Ctx.TargetsFor -and $Ctx.TargetsFor -eq $key) { return }
    $all = @(); try { $all = @(Get-HarnessTransferTargets) } catch { }
    $keep = $(if (Get-ChatTargetSelected -Ctx $Ctx) { Get-ChatTargetKey -Target (Get-ChatTargetSelected -Ctx $Ctx) } else { [string](Get-Setting ('Ui.ChatTarget.' + $Ctx.Harness.Name)) })
    $Ctx.Targets = @(Get-HarnessMoveTargets -Chat ([pscustomobject]@{ Profile = $Ctx.Profile }) -SourceHarness $Ctx.Harness.Name -Targets $all)
    $Ctx.TargetFilling = $true
    try {
        $Ctx.TargetBox.Items.Clear()
        foreach ($t in $Ctx.Targets) { [void]$Ctx.TargetBox.Items.Add((Get-ChatTargetLabel -Target $t)) }
        $Ctx.TargetBox.SelectedIndex = Select-ChatTargetDefault -Targets $Ctx.Targets -Remembered $keep
    } finally { $Ctx.TargetFilling = $false }
    $Ctx.TargetsFor = $key; $Ctx.TargetIndexFor = ''
}

# The box changed: remember the choice, read the new target again and redraw the list (the In target column).
function Set-ChatTargetChoice {
    param([Parameter(Mandatory)]$Ctx)
    $t = Get-ChatTargetSelected -Ctx $Ctx
    if ($t) { Set-Setting ('Ui.ChatTarget.' + $Ctx.Harness.Name) (Get-ChatTargetKey -Target $t) }
    $Ctx.TargetIndexFor = ''
    Update-ChatPanel -Ctx $Ctx
}

# The In target text of a chat row. The target's chat store is read the first time it is needed after the target changed or
# the list was loaded, not for every redraw.
function Get-ChatTargetCellText {
    param([Parameter(Mandatory)]$Ctx, [Parameter(Mandatory)]$Chat)
    $t = Get-ChatTargetSelected -Ctx $Ctx
    if (-not $t -or [string]$Ctx.Harness.Name -ne 'claude' -or [string]$t.Harness -ne 'claude') { return '' }
    $key = Get-ChatTargetKey -Target $t
    # Read the store when the target changed, or (checked at most once a second) when its files changed since the last read:
    # Claude or another Move may have written there between two Loads.
    $now = [Environment]::TickCount
    if ($Ctx.TargetIndexFor -eq $key -and [Math]::Abs($now - [int]$Ctx.TargetCheckedAt) -ge 1000) {
        $Ctx.TargetCheckedAt = $now
        if ((Get-ChatTargetStamp -Target $t) -ne $Ctx.TargetStamp) { $Ctx.TargetIndexFor = '' }
    }
    if ($Ctx.TargetIndexFor -ne $key) {
        $stamp = ''; $Ctx.TargetIndex = Read-ChatTargetIndex -Target $t -Stamp ([ref]$stamp)
        $Ctx.TargetStamp = $stamp; $Ctx.TargetIndexFor = $key; $Ctx.TargetCheckedAt = $now
    }
    return (Get-ChatTargetStatus -Chat $Chat -Index $Ctx.TargetIndex)
}

# How a chat moves to the target (Resolve-TransferMode); a handoff when the harness is unknown, which is the careful answer.
function Get-ChatTargetMode {
    param([Parameter(Mandatory)]$Ctx, [Parameter(Mandatory)]$Target)
    try { return (Resolve-TransferMode -Source $Ctx.Harness.Name -Target $Target.Harness) } catch { return 'handoff' }
}

# Move needs a target; its tooltip names it.
function Set-ChatTargetMoveState {
    param([Parameter(Mandatory)]$Ctx)
    if (-not $Ctx.TargetBox) { return }
    $t = Get-ChatTargetSelected -Ctx $Ctx
    if (-not $t) { $Ctx.Buttons['Move'].Enabled = $false }
    $tip = 'No other profile to move to'
    if ($t) { $name = Get-ChatTargetLabel -Target $t; $tip = 'Move the selected chats to {0}. {1}' -f $name, (Get-HarnessMoveHint -Mode (Get-ChatTargetMode -Ctx $Ctx -Target $t) -TargetName $name) }
    $Ctx.TargetTip.SetToolTip($Ctx.Buttons['Move'], $tip)
}

# ---- Move ----------------------------------------------------------------------------------------------------------------

# "Move whole project": every chat of the project of the selected chat (children included), also the ones the search or the
# Show box hides, moved to the profile in the box. The list (selection, closed branches) is left as it is.
function Invoke-ChatMoveWholeProject {
    param([Parameter(Mandatory)]$Ctx)
    $v = Get-ChatPanelSelection -Ctx $Ctx
    if (-not $v) { return }
    $ids = @(Get-ChatGroupIds -Rows $Ctx.Views -ChatId ([string]$v.Chat.ChatId))
    $views = @($Ctx.Views | Where-Object { $ids -contains [string]$_.Chat.ChatId })
    Invoke-ChatPanelAction -Ctx $Ctx -Name 'Move' -Views $views
}

# Asks what a Move needs before it starts: the target in the box, the transfer mode, one question for several chats. Returns
# the target, or $null when nothing is to be moved (no target, a handoff of several chats, or No).
function Confirm-ChatMove {
    param([Parameter(Mandatory)]$Ctx, [Parameter(Mandatory)][array]$Chats)
    $t = Get-ChatTargetSelected -Ctx $Ctx
    if (-not $t) { Show-ChatPanelResult -Ctx $Ctx -Result @{ Kind = 'warning'; Text = 'Choose the profile to move to in the To box first.' }; return $null }
    $label = Get-ChatTargetLabel -Target $t
    $block = Get-HarnessMoveBlock -Mode (Get-ChatTargetMode -Ctx $Ctx -Target $t) -Count $Chats.Count
    if ($block) { Show-ChatPanelResult -Ctx $Ctx -Result @{ Kind = 'warning'; Text = $block }; return $null }
    if ($Chats.Count -gt 1 -and (Show-Message ('Move {0} chats to {1}?' -f $Chats.Count, $label) 'Move' 'YesNo' 'Question') -ne 'Yes') { return $null }
    return $t
}

# One chat to the target: @{ Kind; Text; Prompt }. An error is an answer, not an exception, so the rest of the batch still moves.
function Invoke-ChatMoveOne {
    param([Parameter(Mandatory)][string]$HarnessName, [Parameter(Mandatory)]$Target, [Parameter(Mandatory)]$Chat)
    try {
        $r = Invoke-HarnessTransfer -Chat $Chat -SourceHarness $HarnessName -Target $Target
        $kind = $(if ($r.Status -eq 'close-first') { 'warning' } else { 'message' })
        return @{ Kind = $kind; Text = (Get-HarnessTransferMessage -Result $r -Target $Target); Prompt = $r.Prompt; Restart = (Test-ChatPullNeedsRestart -Profile $Target -Status ([string]$r.Status))
            Note = $(if ($r.PSObject.Properties['TargetNewer'] -and $r.TargetNewer) { 'the copy there is newer, so it was kept' }) }
    } catch { return @{ Kind = 'error'; Text = (Get-SyncErrorMessage -Message $_.Exception.Message); Prompt = $null } }
}

# Moves the chats to the profile in the box, in the background (Claude to Claude is a plain copy, the rest goes through a
# bundle that can take half a minute a chat). Asks once when there are several. Returns $true when the job was started;
# the job shows its own result when it ends.
function Invoke-ChatMoveToTarget {
    param([Parameter(Mandatory)]$Ctx, [Parameter(Mandatory)][array]$Chats, [int]$Skipped = 0)
    $t = Confirm-ChatMove -Ctx $Ctx -Chats $Chats
    if (-not $t) { return $false }
    Start-ChatMoveJob -Ctx $Ctx -Chats $Chats -Target $t -Skipped $Skipped
    return $true
}

# ---- Move in the background ---------------------------------------------------------------------------------------------
# Like Push: a runspace of its own (Start-StorageJob) that registers its harnesses, and a timer that shows "Moving i of N".

function Get-ChatMoveJobScript {
    return @'
param($A, $Progress, $Cancel)
Register-Harnesses
foreach ($c in @($A.Chats)) {
    $Progress['Current'] = [string]$c.Title
    @{ Title = [string]$c.Title; Result = (Invoke-ChatMoveOne -HarnessName $A.HarnessName -Target $A.Target -Chat $c) }
    $Progress['Done'] = [int]$Progress['Done'] + 1
}
'@
}

# The bar under the list while a Move or Push job runs: Maximum is the chat count, Value the chats done. Hidden when it ends.
function Set-ChatJobProgress {
    param([Parameter(Mandatory)]$Ctx, [Parameter(Mandatory)]$Progress)
    if (-not $Ctx.Progress) { return }
    $Ctx.Progress.Maximum = [Math]::Max(1, [int]$Progress['Total'])
    $Ctx.Progress.Value = [Math]::Min($Ctx.Progress.Maximum, [Math]::Max(0, [int]$Progress['Done']))
    $Ctx.Progress.Visible = $true
}

function Hide-ChatJobProgress {
    param([Parameter(Mandatory)]$Ctx)
    if ($Ctx.Progress) { $Ctx.Progress.Visible = $false }
}

function Get-ChatMoveProgressText {
    param([Parameter(Mandatory)]$Progress)
    $n = [Math]::Min([int]$Progress['Done'] + 1, [int]$Progress['Total'])
    return ('Moving {0} of {1}: {2}...' -f $n, $Progress['Total'], $Progress['Current'])
}

function Start-ChatMoveJob {
    param([Parameter(Mandatory)]$Ctx, [Parameter(Mandatory)][array]$Chats, [Parameter(Mandatory)]$Target, [int]$Skipped = 0)
    $job = Start-StorageJob -Script (Get-ChatMoveJobScript) -Arguments @{ HarnessName = $Ctx.Harness.Name; Target = $Target; Chats = $Chats } -Total $Chats.Count
    $job.Progress['Current'] = [string]$Chats[0].Title
    $Ctx.Busy = $true; Update-ChatButtons -Ctx $Ctx
    $Ctx.Status.Text = Get-ChatMoveProgressText -Progress $job.Progress; Set-ChatJobProgress -Ctx $Ctx -Progress $job.Progress
    $timer = New-Object System.Windows.Forms.Timer
    $timer.Interval = 400
    $state = @{ Ctx = $Ctx; Job = $job; Timer = $timer; Skipped = $Skipped; Target = $Target; ChatIds = @($Chats | ForEach-Object { [string]$_.ChatId }) }
    $timer.Add_Tick({
        if (-not $state.Job.Progress['Finished']) { $state.Ctx.Status.Text = Get-ChatMoveProgressText -Progress $state.Job.Progress; Set-ChatJobProgress -Ctx $state.Ctx -Progress $state.Job.Progress; return }
        $state.Timer.Stop(); $state.Timer.Dispose()
        [void](Complete-ChatMoveJob -Ctx $state.Ctx -Job $state.Job -Target $state.Target -Skipped $state.Skipped -ChatIds $state.ChatIds)
    }.GetNewClosure())
    $timer.Start()
}

# The end of a move: frees the runspace, unlocks the buttons, forgets what was read of the target, reads this profile again,
# shows the result.
function Complete-ChatMoveJob {
    param([Parameter(Mandatory)]$Ctx, [Parameter(Mandatory)]$Job, [Parameter(Mandatory)]$Target, [int]$Skipped = 0, [string[]]$ChatIds = @())
    $p = $Job.Progress
    $Ctx.Busy = $false; Hide-ChatJobProgress -Ctx $Ctx   # first: whatever fails below, the buttons are free again
    $res = $null
    # Runs in a timer tick: an error here must not reach WinForms' "Unhandled exception" box.
    try {
        Close-StorageScan -Scan $Job
        Clear-MainChatCache -Harness $Target.Harness -Profile $Target
        $res = $(if ($p['Error']) { @{ Kind = 'error'; Text = (Get-SyncErrorMessage -Message ([string]$p['Error'])) } }
                 else { Get-ChatBatchResult -Verb 'Moved' -Results @($p['Result']) -Skipped $Skipped -SkipReason 'their chat file is missing' })
        try { Update-ChatPanel -Ctx $Ctx -Load } catch { Write-HarnessLog "Move: reading the chats again failed: $($_.Exception.Message)" }
        (Get-MainState).DriveStale = $true
        Show-ChatPanelResult -Ctx $Ctx -Result $res
        Request-ChatPullRestart -Profile $Target -Result $res -Verb 'moved' -Ctx $Ctx -ExcludeIds $ChatIds
    } catch {
        Write-HarnessLog "Move: finishing failed: $($_.Exception.Message)"
        $Ctx.Status.Text = 'The move ended, but finishing it failed: ' + $_.Exception.Message
    }
    return $res
}

# Reads the chat folders of the panel's profile and of the profile in the To box in a runspace of its own, once, right after
# the window is up. Read-ChatHead remembers what it read for the whole process, so the first Load and the first "In target"
# column find the records already parsed instead of reading hundreds of MB on the window's thread.
function Start-ChatListWarmup {
    param([Parameter(Mandatory)]$Ctx)
    $profiles = @($Ctx.Profile, (Get-ChatTargetSelected -Ctx $Ctx)) | Where-Object { $_ -and [string]$_.Harness -eq 'claude' }
    if (-not $profiles) { return }
    $job = Start-StorageJob -Script "param(`$A, `$Progress, `$Cancel)`nforeach (`$p in @(`$A.Profiles)) { if (`$Cancel['Cancel']) { break }; [void](Get-CodeSessions -Source `$p) }" -Arguments @{ Profiles = @($profiles) }
    $timer = New-Object System.Windows.Forms.Timer
    $timer.Interval = 500
    $done = @{ Closed = $false }
    $finish = { if ($done.Closed) { return }; $done.Closed = $true; try { $timer.Stop(); $timer.Dispose() } catch { }; try { Close-StorageScan -Scan $job } catch { } }.GetNewClosure()
    $timer.Add_Tick({ if ($job.Progress['Finished']) { & $finish } }.GetNewClosure())
    $timer.Start()
    # the window closes while it still reads: stop the timer and the runspace with it
    $form = $(if ($Ctx.Panel) { $Ctx.Panel.FindForm() })
    if ($form) { $form.Add_FormClosed({ & $finish }.GetNewClosure()) }
}
