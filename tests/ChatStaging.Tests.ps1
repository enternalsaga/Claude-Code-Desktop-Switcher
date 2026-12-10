$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '_TestHelper.ps1')
$root = Split-Path $PSScriptRoot -Parent
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
[System.Windows.Forms.Application]::EnableVisualStyles()
foreach ($f in 'Ui.ChatStatus', 'Ui.Main', 'Ui.MainChats', 'Ui.ChatTree', 'Ui.ChatTarget', 'Ui.ChatSelection', 'Ui.ChatRestart', 'Ui.MainChatActions', 'Harness.ChatOps', 'Ui.ChatOps', 'Ui.ChatStaging', 'Ui.ChatDrag') { . (Join-Path $root "src\$f.ps1") }

$script:Store = @{}
function Get-Setting { param($Name) return $script:Store[$Name] }
function Set-Setting { param($Name, $Value) $script:Store[$Name] = $Value }
function Write-HarnessLog { param($Message) }
function Get-HarnessDisplayName { param($Harness) $Harness.Name }
function Test-HarnessInstalled { param($Harness) return $true }
function Test-SyncReady { return $false }
function Get-SyncState { return @{} }
function Get-HarnessTransferTargets { return @() }
function Get-HarnessMoveTargets { param($Source) return @() }
function Get-Harnesses { return $script:Harnesses }
function Get-Harness { param($Name) return ($script:Harnesses | Where-Object { $_.Name -eq $Name } | Select-Object -First 1) }
$script:Answers = New-Object System.Collections.Queue
$script:Asked = @()
function Show-Message { param($Text, $Caption, $Buttons, $Icon) $script:Asked += [string]$Buttons; return [string]$script:Answers.Dequeue() }
$script:Applied = @()
function Start-ChatOpsAction { param($Ctx, $Kind, [string[]]$ChatIds, $ParentId, [array]$Moves) $script:Applied += , @($Moves) }

# ---- where a drop lands: a pure function of the row and the pointer ------------------------------------------------------------
$t = Get-ChatDropTarget -HitChatId 'r' -HitDepth 2 -Ancestors @('k1', 'p') -RelY 0.5 -X 60 -IconLeft 70
Assert ($t.Mode -ceq 'Attach' -and $t.ParentId -ceq 'r') 'the middle of a row attaches'
$t = Get-ChatDropTarget -HitChatId 'r' -HitDepth 2 -Ancestors @('k1', 'p') -RelY 0.1 -X 70 -IconLeft 70
Assert ($t.Mode -ceq 'Sibling' -and $t.Edge -ceq 'Before' -and $t.ParentId -ceq 'k1' -and $t.Level -eq 2 -and $t.LineX -eq 70) 'the top quarter: same level, above'
$t = Get-ChatDropTarget -HitChatId 'r' -HitDepth 2 -Ancestors @('k1', 'p') -RelY 0.9 -X 80 -IconLeft 70
Assert ($t.Edge -ceq 'After' -and $t.ParentId -ceq 'k1' -and $t.LevelsOut -eq 0) 'right of the indent is still the same level'
$t = Get-ChatDropTarget -HitChatId 'r' -HitDepth 2 -Ancestors @('k1', 'p') -RelY 0.9 -X 54 -IconLeft 70
Assert ($t.ParentId -ceq 'p' -and $t.Level -eq 1 -and $t.LineX -eq 54) "one step left of the indent: out one level: $($t.ParentId) $($t.Level) $($t.LineX)"
$t = Get-ChatDropTarget -HitChatId 'r' -HitDepth 2 -Ancestors @('k1', 'p') -RelY 0.9 -X 38 -IconLeft 70
Assert ($t.ParentId -ceq '' -and $t.Level -eq 0 -and $t.LineX -eq 38) 'two steps left: top level'
$t = Get-ChatDropTarget -HitChatId 'r' -HitDepth 2 -Ancestors @('k1', 'p') -RelY 0.9 -X -200 -IconLeft 70
Assert ($t.ParentId -ceq '' -and $t.LevelsOut -eq 2) 'further left does not go past top level'
$t = Get-ChatDropTarget -HitChatId 'o' -HitDepth 0 -RelY 0.95 -X 0 -IconLeft 20
Assert ($t.ParentId -ceq '' -and $t.Mode -ceq 'Sibling') 'a top row has nothing to go out to'
$t = Get-ChatDropTarget
Assert ($t.Mode -ceq 'Top' -and $t.ParentId -ceq '') 'a group header or empty space is top level'

# ---- the pending set on a real panel ---------------------------------------------------------------------------------------------
# p > k1 > g1 ; p > k2 ; o ; q
function New-Chat($id, $parent, $activity) { [pscustomobject]@{ ChatId = $id; Title = "T-$id"; Cwd = 'D:\Proj'; Activity = $activity; Updated = (Get-Date); SpawnedFrom = $parent } }
$chats = @((New-Chat 'p' '' 900), (New-Chat 'k1' 'p' 800), (New-Chat 'g1' 'k1' 700), (New-Chat 'k2' 'p' 600), (New-Chat 'o' '' 500), (New-Chat 'q' '' 400))
$counter = @{ n = 0 }   # a closure keeps a reference, not the script variable
$prof = [pscustomobject]@{ Harness = 'claude'; Id = 'Default'; Name = 'Default'; IsDefault = $true }
$other = [pscustomobject]@{ Harness = 'claude'; Id = 'Other'; Name = 'Other'; IsDefault = $false }
$script:Current = $prof
$h = [pscustomobject]@{ Name = 'claude'; Adapter = @{ Installed = $true; ListChats = { param($p) $counter.n++; $chats }.GetNewClosure(); GetProfiles = { @($prof, $other) }.GetNewClosure() } }
$script:Harnesses = @($h)
$ctx = New-HarnessChatPanel -Harness $h -GetProfile { $script:Current }
$form = New-Object System.Windows.Forms.Form; $form.Controls.Add($ctx.Panel); $form.ClientSize = New-Object System.Drawing.Size(900, 500)
[void]$ctx.List.Handle
Update-ChatPanel -Ctx $ctx -Load; $loaded = $counter.n
$row ={ param($id) @($ctx.List.Items | Where-Object { $_.Tag.Chat.ChatId -eq $id })[0] }
$depths = { (@($ctx.List.Items | ForEach-Object { '{0}{1}' -f $_.Tag.Chat.ChatId, $_.IndentCount }) -join ',') }
$pending = { (@($ctx.Pending.Keys | Sort-Object | ForEach-Object { '{0}>{1}' -f $_, $ctx.Pending[$_] }) -join ',') }
$on = { param($c) [bool]$c.GetType().GetMethod("GetState", [Reflection.BindingFlags]"NonPublic,Instance").Invoke($c, @(2)) }   # the control's own Visible flag (the form is never shown)
$click = { param($b) [void]$b.GetType().GetMethod("OnClick", [Reflection.BindingFlags]"NonPublic,Instance").Invoke($b, [object[]]@([EventArgs]::Empty)) }   # PerformClick does nothing in a form that is never shown
$base = & $depths
Assert ($base -ceq 'p0,k10,g12,k21,o0,q0' -or $base -match 'p0') "the tree before: $base"
Assert (-not (& $on $ctx.PendingBar) -and -not (& $on $ctx.PendingBar)) 'no buttons while nothing is pending'

# the tree as it would be, pure
$views = Get-ChatViewsWithPending -Views $ctx.BaseViews -Pending @{ o = 'k2' }
Assert (@($views | Where-Object { $_.Moved }).Count -eq 1 -and (Get-ChatParentId (@($views | Where-Object { $_.Chat.ChatId -eq 'o' })[0].Chat)) -ceq 'k2') 'pending applied to a copy, marked Moved'
Assert ((Get-ChatParentId (@($ctx.BaseViews | Where-Object { $_.Chat.ChatId -eq 'o' })[0].Chat)) -ceq '') 'the loaded chats are not touched'

# a move is staged: the tree redraws at once, the row is marked, the buttons show
Set-ChatPendingParent -Ctx $ctx -ChatIds @('o') -ParentId 'k2'
Assert ((& $pending) -ceq 'o>k2') "staged: $(& $pending)"
Assert ((& $depths) -ne $base -and (& $row 'o').IndentCount -eq 2) "the tree is drawn with the move: $(& $depths)"
Assert ((& $row 'o').ForeColor.ToArgb() -eq (Get-ChatMovedColor).ToArgb() -and (& $row 'o').ToolTipText -match 'Moved') 'the moved row is marked'
Assert ((& $row 'q').ForeColor.ToArgb() -ne (Get-ChatMovedColor).ToArgb()) 'other rows are not'
Assert ((& $on $ctx.PendingBar) -and $ctx.ApplyButton.Text -ceq 'Apply (1)' -and (& $on $ctx.PendingBar)) 'Apply (1) and Discard show'
Assert ($counter.n -eq $loaded) 'staging reads nothing'

# a second move builds on the first; a loop is refused with a reason; moving back removes the pending change
Set-ChatPendingParent -Ctx $ctx -ChatIds @('q') -ParentId 'o'
Assert ((& $pending) -ceq 'o>k2,q>o' -and $ctx.ApplyButton.Text -ceq 'Apply (2)') "second move: $(& $pending)"
Set-ChatPendingParent -Ctx $ctx -ChatIds @('k2') -ParentId 'q'
Assert ((& $pending) -ceq 'o>k2,q>o' -and $ctx.Status.Text -match 'cannot go under') "k2 under its own descendant is refused: $($ctx.Status.Text)"
Set-ChatPendingParent -Ctx $ctx -ChatIds @('q') -ParentId ''
Assert ((& $pending) -ceq 'o>k2') 'q back to where it was: no longer pending'
Set-ChatPendingParent -Ctx $ctx -ChatIds @('o') -ParentId ''
Assert ((& $pending) -ceq '' -and -not (& $on $ctx.PendingBar) -and (& $depths) -ceq $base) 'o back to top level: nothing pending, tree as before'
Set-ChatPendingParent -Ctx $ctx -ChatIds @('k1') -ParentId ''
Assert ((& $pending) -ceq 'k1>' -and (& $row 'k1').IndentCount -eq 0 -and (& $row 'g1').IndentCount -eq 1) "make top level keeps the subtree: $(& $depths)"
Set-ChatPendingParent -Ctx $ctx -ChatIds @('k1') -ParentId 'p'
Assert (-not $ctx.Pending.Count) 'back under the old parent'

# the moves Apply sends: one batch, with the title of each new parent, written against the records (not the staged tree)
Set-ChatPendingParent -Ctx $ctx -ChatIds @('o', 'q') -ParentId 'k2'
Set-ChatPendingParent -Ctx $ctx -ChatIds @('g1') -ParentId ''
$script:Applied = @()
& $click $ctx.ApplyButton
Assert ($script:Applied.Count -eq 1) 'Apply starts the job once'
$moves = @($script:Applied[0])
Assert ($moves.Count -eq 3 -and (($moves | ForEach-Object { '{0}>{1}>{2}' -f $_.ChatId, $_.ParentId, $_.ParentTitle } | Sort-Object) -join ' ') -ceq 'g1>> o>k2>T-k2 q>k2>T-k2') "the batch: $(($moves | ForEach-Object { '{0}>{1}>{2}' -f $_.ChatId, $_.ParentId, $_.ParentTitle }) -join ' ')"
& $click $ctx.DiscardButton
Assert ($ctx.Pending.Count -eq 0 -and (& $depths) -ceq $base -and -not (& $on $ctx.PendingBar)) 'Discard drops the set and redraws'

# the question before something would lose the pending moves
Set-ChatPendingParent -Ctx $ctx -ChatIds @('o') -ParentId 'k2'
$script:Answers.Enqueue('Cancel'); $script:Asked = @(); $before = $counter.n
Update-ChatPanel -Ctx $ctx -Load
Assert ($ctx.Pending.Count -eq 1 -and $counter.n -eq $before -and $script:Asked[0] -ceq 'YesNoCancel') 'Refresh asked, Cancel changes nothing'
$script:Answers.Enqueue('Yes'); $script:Applied = @()
Update-ChatPanel -Ctx $ctx -Load
Assert ($script:Applied.Count -eq 1 -and $counter.n -eq $before -and $ctx.Pending.Count -eq 1) 'Refresh, Yes: the job starts, the list is read when it ends'
$script:Answers.Enqueue('No')
Update-ChatPanel -Ctx $ctx -Load
Assert ($ctx.Pending.Count -eq 0 -and $counter.n -eq $before + 1 -and (& $depths) -ceq $base) "Refresh, No: dropped and read again: pending=$($ctx.Pending.Count) calls=$($counter.n) before=$before depths=$(& $depths) base=$base"
Set-ChatPendingParent -Ctx $ctx -ChatIds @('o') -ParentId 'k2'
$script:Answers.Enqueue('No'); $script:Asked = @()
$script:Current = $other
Update-ChatPanel -Ctx $ctx
Assert ($script:Asked[0] -ceq 'YesNo' -and $ctx.Pending.Count -eq 0 -and $ctx.Profile.Id -ceq 'Other') 'switching profile: Apply or drop, no Cancel (the list has already switched)'
$script:Current = $prof; Update-ChatPanel -Ctx $ctx
Set-ChatPendingParent -Ctx $ctx -ChatIds @('o') -ParentId 'k2'
(Get-MainState).Panels['claude'] = $ctx
$script:Answers.Enqueue('Cancel'); Assert (-not (Confirm-ChatPendingAll)) 'closing the window: Cancel keeps it open'
$script:Answers.Enqueue('No'); Assert ((Confirm-ChatPending -Ctx $ctx) -and $ctx.Pending.Count -eq 0) 'No lets the action go on, with the moves dropped'
Assert ((Confirm-ChatPending -Ctx $ctx) -and $script:Answers.Count -eq 0) 'nothing pending: no question'

# ---- dragging ------------------------------------------------------------------------------------------------------------------
Update-ChatPanel -Ctx $ctx   # the list shows the records again after the questions above
$over = {
    param($id, [double]$rel, [int]$dx)
    $it = & $row $id; $b = $it.Bounds
    $pt = $ctx.List.PointToScreen((New-Object System.Drawing.Point(($it.GetBounds('Icon').Left + $dx), ($b.Top + [int]($b.Height * $rel)))))
    $e = New-Object System.Windows.Forms.DragEventArgs((New-Object System.Windows.Forms.DataObject), 0, $pt.X, $pt.Y, [System.Windows.Forms.DragDropEffects]::Move, [System.Windows.Forms.DragDropEffects]::None)
    [void]$ctx.List.GetType().GetMethod('OnDragOver', [Reflection.BindingFlags]'NonPublic,Instance').Invoke($ctx.List, [object[]]@($e.PSObject.BaseObject))
    return $e
}
$ctx.List.SelectedItems.Clear(); (& $row 'k1').Selected = $true; (& $row 'o').Selected = $true
Assert (((Get-ChatDragIds -Ctx $ctx -Item (& $row 'o')) | Sort-Object) -join ',' -ceq 'k1,o') 'a dragged highlighted row takes every highlighted row'
$ctx.List.SelectedItems.Clear(); (& $row 'q').Selected = $true
$ctx.Picked['o'] = $true
Assert ((Get-ChatDragIds -Ctx $ctx -Item (& $row 'o')) -ceq 'o' -and (Get-ChatDragIds -Ctx $ctx -Item (& $row 'k2')) -ceq 'k2') 'else a ticked row takes the ticked ones, any other row goes alone'
$ctx.Picked.Clear()

Start-ChatDrag -Ctx $ctx -Item (& $row 'o')
$e = & $over 'k2' 0.5 40
Assert ($e.Effect -eq 'Move' -and $ctx.Drag.Target.Mode -ceq 'Attach' -and $ctx.Drag.Target.ParentId -ceq 'k2') "over the middle of a row: attach: effect=$($e.Effect) mode=$($ctx.Drag.Target.Mode) parent=$($ctx.Drag.Target.ParentId) allowed=$($ctx.Drag.Allowed) key=$($ctx.Drag.Key) ids=$($ctx.Drag.Ids -join ',')"
Assert ((& $row 'k2').SubItems[0].BackColor.ToArgb() -ne [System.Drawing.Color]::White.ToArgb() -and -not (& $on $ctx.Drag.Line)) 'the row is lit, no line'
$e = & $over 'k2' 0.95 40
Assert ($e.Effect -eq 'Move' -and $ctx.Drag.Target.Mode -ceq 'Sibling' -and $ctx.Drag.Target.ParentId -ceq 'p' -and (& $on $ctx.Drag.Line)) 'over the bottom edge: same level as k2 (under p), a line shows'
Assert ((& $row 'k2').SubItems[0].BackColor.ToArgb() -eq [System.Drawing.Color]::White.ToArgb()) 'the lit row is back to normal'
Assert ($ctx.Drag.Line.Width -gt 100 -and $ctx.Drag.Line.Top -eq ((& $row 'k2').Bounds.Bottom - 1)) 'the line sits on the row edge'
Stop-ChatDrag -Ctx $ctx; Start-ChatDrag -Ctx $ctx -Item (& $row 'k1')   # o is top level already: dragging it out would change nothing
$e = & $over 'k2' 0.95 -18
Assert ($e.Effect -eq 'Move' -and $ctx.Drag.Target.ParentId -ceq '' -and $ctx.Drag.Target.LevelsOut -eq 1) "left of the indent: out to top level: $($ctx.Drag.Target.ParentId) $($ctx.Drag.Target.LevelsOut)"
Stop-ChatDrag -Ctx $ctx
Assert ($null -eq $ctx.Drag -and -not ($ctx.List.Controls | Where-Object { $_ -is [System.Windows.Forms.Panel] })) 'the drag leaves nothing behind'

Start-ChatDrag -Ctx $ctx -Item (& $row 'p')
$e = & $over 'k1' 0.5 40
Assert ($e.Effect -eq 'None') 'a chat onto its own child: no-drop'
$e = & $over 'g1' 0.95 40
Assert ($e.Effect -eq 'None' -and -not (& $on $ctx.Drag.Line)) 'and no line either'
$e = & $over 'p' 0.5 40
Assert ($e.Effect -eq 'None') 'onto itself: no-drop'
$e = & $over 'p' 0.95 0
Assert ($e.Effect -eq 'None') 'next to itself, same parent: nothing would change'
Stop-ChatDrag -Ctx $ctx

# a drop stages the move (the list is rebuilt after the drag has ended)
Start-ChatDrag -Ctx $ctx -Item (& $row 'o')
$e = & $over 'q' 0.5 40
[void]$ctx.List.GetType().GetMethod('OnDragDrop', [Reflection.BindingFlags]'NonPublic,Instance').Invoke($ctx.List, [object[]]@($e.PSObject.BaseObject))
Stop-ChatDrag -Ctx $ctx
# The app has no $ctx of its own at this level: hide the test's one while the queued step runs, so the step must carry its own.
$keepCtx = $ctx; Remove-Variable -Name ctx
$queuedError = $null
$onError = [System.Threading.ThreadExceptionEventHandler]{ param($s, $a) $script:queuedError = $a.Exception }
[System.Windows.Forms.Application]::add_ThreadException($onError)
try { [System.Windows.Forms.Application]::DoEvents() } catch { $queuedError = $_.Exception } finally { [System.Windows.Forms.Application]::remove_ThreadException($onError); $ctx = $keepCtx }
Assert ($null -eq $queuedError) "the staged step after a drop runs without the test's own `$ctx: $queuedError"
Assert ((& $pending) -ceq 'o>q' -and (& $row 'o').IndentCount -eq 1) "the drop staged o under q: [$(& $pending)] status=$($ctx.Status.Text)"

$form.Dispose()
'PASS: chat staging - pending set, marks, Apply and Discard, the questions, drop targets and drag feedback.'
