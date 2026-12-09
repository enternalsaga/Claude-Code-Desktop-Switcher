# Ui.ChatMerge.ps1 - "Merge content..." on the chat list of a Claude profile: the dialog that picks the way (join the
# transcripts, or a new chat that opens with their summaries) and the run. The file work is Harness.ChatMerge.ps1. As in
# Ui.ChatOps, a running profile is closed to apply the change and opened again; summarizing happens before that, with the
# app still open, because it only reads. Needs Ui.ChatOps. ASCII only.

# Built apart from Show-ChatMergeDialog so it can be checked and drawn without showing it. The dialog's Tag holds the two
# choices.
function New-ChatMergeDialog {
    param([array]$Rows, [string]$ProfileName, [bool]$Running, [bool]$CanSummarize = $true)
    $s = Get-MainUiStyle
    $dlg = New-Object System.Windows.Forms.Form
    $dlg.Text = "Merge content of $(@($Rows).Count) chats"
    $dlg.ClientSize = New-Object System.Drawing.Size(520, 440); $dlg.FormBorderStyle = 'FixedDialog'; $dlg.MaximizeBox = $false; $dlg.MinimizeBox = $false
    $dlg.StartPosition = 'CenterParent'; $dlg.BackColor = $s.Bg; $dlg.ForeColor = $s.Ink
    $label = { param($text, $x, $y, $w, $h, $color) $l = New-Object System.Windows.Forms.Label; $l.Text = $text; $l.Location = New-Object System.Drawing.Point($x, $y); $l.Size = New-Object System.Drawing.Size($w, $h); $l.ForeColor = $color; $dlg.Controls.Add($l) }
    & $label ("Oldest first. The new chat is named '{0} (merged)'.`n{1}" -f @($Rows)[-1].Title, (Get-ChatOpsTitleList -Rows $Rows -Max 8)) 12 10 496 170 $s.Ink
    $append = New-Object System.Windows.Forms.RadioButton
    $append.Text = 'Append: join the transcripts'; $append.Location = New-Object System.Drawing.Point(12, 188); $append.Size = New-Object System.Drawing.Size(496, 22); $append.Checked = $true
    & $label 'Unofficial format. The result is long and Claude will compact it. History a chat had already compacted stays only in the archive.' 30 212 478 36 $s.Muted
    $summary = New-Object System.Windows.Forms.RadioButton
    $summary.Text = 'Summary into a new chat'; $summary.Location = New-Object System.Drawing.Point(12, 254); $summary.Size = New-Object System.Drawing.Size(496, 22); $summary.Enabled = $CanSummarize
    & $label $(if ($CanSummarize) { 'Sends each transcript (secrets removed) to the provider of the claude or codex command line tool and uses tokens. It can take a few minutes per chat.' } else { 'Needs the claude or codex command line tool.' }) 30 278 478 36 $s.Muted
    $after = 'The originals are archived (Storage > Archived) and their child sessions move under the new chat.'
    if ($Running) { $after += " '$ProfileName' is running: it closes to apply this and then opens again." }
    & $label $after 12 324 496 58 $s.Ink
    $ok = New-MainButton -Text 'Merge' -X 308 -Width 100; $ok.Location = New-Object System.Drawing.Point(308, 394); $ok.DialogResult = 'OK'
    $cancel = New-MainButton -Text 'Cancel' -X 416 -Width 92; $cancel.Location = New-Object System.Drawing.Point(416, 394); $cancel.DialogResult = 'Cancel'
    foreach ($c in $append, $summary, $ok, $cancel) { $dlg.Controls.Add($c) }
    $dlg.AcceptButton = $cancel; $dlg.CancelButton = $cancel   # Enter does not merge by accident
    $dlg.Tag = @{ Append = $append; Summary = $summary }
    return $dlg
}

# 'append', 'summary', or $null when cancelled.
function Show-ChatMergeDialog {
    param([array]$Rows, [string]$ProfileName, [bool]$Running, [bool]$CanSummarize = $true)
    $dlg = New-ChatMergeDialog -Rows $Rows -ProfileName $ProfileName -Running $Running -CanSummarize $CanSummarize
    try {
        if ([string]$dlg.ShowDialog() -ne 'OK') { return $null }
        return $(if ($dlg.Tag.Summary.Checked) { 'summary' } else { 'append' })
    } finally { $dlg.Dispose() }
}

# The names of the chosen chats that are working now.
function Get-ChatMergeBusyTitles {
    param([Parameter(Mandatory)]$Profile, [string[]]$ChatIds)
    return @(Get-ClaudeWorkingSessions -Profile $Profile | Where-Object { $ChatIds -contains [string]$_.Id } | ForEach-Object { [string]$_.Title })
}

function Start-ChatContentMerge {
    param([Parameter(Mandatory)]$Ctx, [string[]]$ChatIds)
    $profile = $Ctx.Profile
    if ($Ctx.Busy -or -not $profile) { return }
    if ($Ctx.Pending -and $Ctx.Pending.Count -and -not (Confirm-ChatPending -Ctx $Ctx)) { return }   # pending moves of the tree: apply or drop them first
    try {
        $plan = Get-ChatContentMergePlan -Rows $Ctx.Views -ChatIds $ChatIds
        if (-not $plan) { Show-ChatPanelResult -Ctx $Ctx -Result @{ Kind = 'warning'; Text = 'Tick two or more chats to merge them.' }; return }
        $busy = @(Get-ChatMergeBusyTitles -Profile $profile -ChatIds $plan.ChatIds)
        if ($busy.Count) { Show-ChatPanelResult -Ctx $Ctx -Result @{ Kind = 'warning'; Text = 'Nothing was merged. Working now: ' + ($busy -join ', ') + '. Wait until it ends.' }; return }
        $target = Get-ChatOpsTarget
        if (-not $target) { return }
        $running = [bool](Get-RunningProfileMap)[([string]$profile.Path).TrimEnd('\')]
        $mode = Show-ChatMergeDialog -Rows $plan.Rows -ProfileName ([string]$profile.Name) -Running $running -CanSummarize (Test-StorageSummarizeReady)
        if (-not $mode) { return }
        $request = @{ Roots = (Get-StorageRootsFromConfig -Config $null); Profile = @{ Id = [string]$profile.Id; Name = [string]$profile.Name; SessionRoot = (Get-CodeSessionRoot -TargetProfile $profile) }
                      ChatIds = $plan.ChatIds; Mode = $mode; Title = $plan.Title; ParentId = $plan.ParentId; ParentTitle = $plan.ParentTitle; Children = @($plan.Children); Target = $target; MachineId = (Get-StorageThisMachine); Summaries = @() }
        $titles = @{}; foreach ($v in $Ctx.Views) { $titles[[string]$v.Chat.ChatId] = [string]$v.Title }
        if ($mode -eq 'append') { Complete-ChatMergeStart -Ctx $Ctx -Profile $profile -Request $request -Titles $titles; return }
        $stamps = Get-ChatMergeStamps -Request $request
        Start-ChatOpsJob -Ctx $Ctx -Script "param(`$A, `$Progress, `$Cancel)`n@(Invoke-ChatSummaries -Request `$A -Progress `$Progress -CancelToken `$Cancel)" -Arguments $request -Total $plan.ChatIds.Count -Text 'Summarizing the chats...' `
            -Done { param($c, $job) Complete-ChatSummaryJob -Ctx $c -Job $job -Profile $profile -Request $request -Titles $titles -Stamps $stamps }.GetNewClosure()
    } catch {
        Write-HarnessLog "Chats merge content: $($_.Exception.Message)"
        Show-ChatPanelResult -Ctx $Ctx -Result @{ Kind = 'error'; Text = "Merge failed: $($_.Exception.Message)" }
    }
}

# What the chosen records say about their last turn, to notice a chat that went on while it was being summarized.
function Get-ChatMergeStamps {
    param([Parameter(Mandatory)]$Request)
    return (@(foreach ($id in $Request.ChatIds) {
        foreach ($p in @(Get-ChatRecordPaths -SessionRoot $Request.Profile.SessionRoot -ChatId $id)) { '{0}={1}' -f $id, (Read-StorageLocalMeta -Path $p)['activity'] }
    }) -join ';')
}

function Complete-ChatSummaryJob {
    param([Parameter(Mandatory)]$Ctx, [Parameter(Mandatory)]$Job, [Parameter(Mandatory)]$Profile, [Parameter(Mandatory)]$Request, [hashtable]$Titles = @{}, [string]$Stamps)
    $p = $Job.Progress
    $Ctx.Busy = $false; Hide-ChatJobProgress -Ctx $Ctx
    try {
        Close-StorageScan -Scan $Job
        Update-ChatButtons -Ctx $Ctx
        if ($p['Error']) { Show-ChatPanelResult -Ctx $Ctx -Result @{ Kind = 'error'; Text = "Merge failed: $($p['Error'])" }; return }
        if (@(Get-ChatMergeBusyTitles -Profile $Profile -ChatIds $Request.ChatIds).Count -or (Get-ChatMergeStamps -Request $Request) -cne $Stamps) {
            Show-ChatPanelResult -Ctx $Ctx -Result @{ Kind = 'warning'; Text = 'Nothing was merged: one of the chats went on while it was being summarized. Merge them again.' }; return
        }
        $Request.Summaries = @($p['Result'])
        Complete-ChatMergeStart -Ctx $Ctx -Profile $Profile -Request $Request -Titles $Titles
    } catch {
        Write-HarnessLog "Chats merge content: finishing the summaries failed: $($_.Exception.Message)"
        $Ctx.Status.Text = "Merge failed: $($_.Exception.Message)"
    }
}

# Closes the profile when it runs, and writes the merged chat in the background.
function Complete-ChatMergeStart {
    param([Parameter(Mandatory)]$Ctx, [Parameter(Mandatory)]$Profile, [Parameter(Mandatory)]$Request, [hashtable]$Titles = @{})
    $closed = $false
    try {
        $live = (Get-RunningProfileMap)[([string]$Profile.Path).TrimEnd('\')]
        if ($live) {
            Save-InterruptedSessions -Profile $Profile -Sessions @(Get-ClaudeWorkingSessions -Profile $Profile)
            if (-not (Stop-ChatOpsProfile -Profile $Profile -ProcessId $live)) {
                Save-InterruptedSessions -Profile $Profile -Sessions @()
                Show-ChatPanelResult -Ctx $Ctx -Result @{ Kind = 'error'; Text = "'$($Profile.Name)' did not quit, so nothing was merged." }
                return
            }
            $closed = $true
        }
        $Request.Running = Get-StorageRunningIds -Roots $Request.Roots
        $reopen = $(if ($closed) { $Profile })
        Start-ChatOpsJob -Ctx $Ctx -Script "param(`$A, `$Progress, `$Cancel)`nInvoke-ChatContentMerge -Request `$A -Progress `$Progress -CancelToken `$Cancel" -Arguments $Request -Total ($Request.ChatIds.Count + @($Request.Children).Count) -Text 'Merging the chats...' `
            -Done { param($c, $job) Complete-ChatOpsJob -Ctx $c -Job $job -Kind 'Merge' -Titles $Titles -Reopen $reopen }.GetNewClosure()
        $closed = $false   # the job opens it again when it ends
    } finally { if ($closed) { Resume-ChatOpsProfile -Profile $Profile } }
}
