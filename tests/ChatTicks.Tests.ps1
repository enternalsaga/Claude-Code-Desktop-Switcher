$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '_TestHelper.ps1')
$root = Split-Path $PSScriptRoot -Parent
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
[System.Windows.Forms.Application]::EnableVisualStyles()
foreach ($f in 'Ui.ChatStatus', 'Ui.Main', 'Ui.MainChats', 'Ui.ChatTree', 'Ui.ChatTarget', 'Ui.ChatSelection', 'Ui.ChatRestart', 'Ui.MainChatActions') { . (Join-Path $root "src\$f.ps1") }
Add-Type -Name TickU -Namespace Test -MemberDefinition '[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern System.IntPtr SendMessage(System.IntPtr h, int m, System.IntPtr w, System.IntPtr l); [System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool PostMessage(System.IntPtr h, int m, System.IntPtr w, System.IntPtr l);'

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

# p (top) > k1 > g1 ; p > k2 ; o (alone) ; q (alone)
function New-Chat($id, $parent, $activity) { [pscustomobject]@{ ChatId = $id; Title = "T-$id"; Cwd = 'D:\Proj'; Activity = $activity; Updated = (Get-Date); SpawnedFrom = $parent } }
$chats = @((New-Chat 'p' '' 900), (New-Chat 'k1' 'p' 800), (New-Chat 'g1' 'k1' 700), (New-Chat 'k2' 'p' 600), (New-Chat 'o' '' 500), (New-Chat 'q' '' 400))
$prof = [pscustomobject]@{ Harness = 'claude'; Id = 'Default'; Name = 'Default'; IsDefault = $true }
$h = [pscustomobject]@{ Name = 'claude'; Adapter = @{ Installed = $true; ListChats = { param($p) $chats }.GetNewClosure(); GetProfiles = { @($prof) }.GetNewClosure() } }
$script:Harnesses = @($h)
$ctx = New-HarnessChatPanel -Harness $h -GetProfile { $prof }.GetNewClosure()
$form = New-Object System.Windows.Forms.Form; $form.Controls.Add($ctx.Panel)
[void]$ctx.List.Handle
Update-ChatPanel -Ctx $ctx -Load

$row = { param($id) @($ctx.List.Items | Where-Object { $_.Tag.Chat.ChatId -eq $id })[0] }
$ticked = { (@($ctx.Picked.Keys) | Sort-Object) -join ',' }
$boxes = { (@($ctx.List.Items | Where-Object { $_.Checked } | ForEach-Object { $_.Tag.Chat.ChatId }) | Sort-Object) -join ',' }
$press = { param($keys) $ctx.List.GetType().GetMethod('OnKeyDown', [Reflection.BindingFlags]'NonPublic,Instance').Invoke($ctx.List, [object[]]@([System.Windows.Forms.KeyEventArgs]::new($keys))) }
$reset = { $ctx.TickPress = $null; $ctx.Search.Text = ''; $ctx.Collapsed = @{}; Update-ChatPanel -Ctx $ctx; Clear-ChatPicked -Ctx $ctx }
$ctx.MouseButtonsProbe = { [System.Windows.Forms.MouseButtons]::None }   # the real mouse must not decide the outcome

# the pure subtree
Assert (((Get-ChatSubtreeIds -Rows $ctx.Views -ChatIds @('k1', 'o')) | Sort-Object) -join ',' -ceq 'g1,k1,o') 'subtree of several chats'

# a parent ticks and unticks its subtree; a child never changes its parent
(& $row 'p').Checked = $true
Assert ((& $ticked) -ceq 'g1,k1,k2,p' -and (& $boxes) -ceq 'g1,k1,k2,p') "ticking the parent ticks the subtree: $(& $ticked) / $(& $boxes)"
(& $row 'k1').Checked = $false
Assert ((& $ticked) -ceq 'k2,p') "unticking a child unticks its own subtree, not the parent: $(& $ticked)"
(& $row 'p').Checked = $false
Assert ((& $ticked) -ceq '' -and (& $boxes) -ceq '') 'unticking the parent unticks the whole subtree'
(& $row 'g1').Checked = $true
Assert ((& $ticked) -ceq 'g1') 'ticking a leaf ticks only it'

# a closed branch and a filtered child are ticked too
& $reset
Switch-ChatTreeNode -Ctx $ctx -Item (& $row 'p')
Assert ($ctx.List.Items.Count -eq 3) 'the branch is closed'
(& $row 'p').Checked = $true
Assert ((& $ticked) -ceq 'g1,k1,k2,p') "children of a closed branch are ticked: $(& $ticked)"
Assert ($ctx.Status.Text -eq '4 ticked (3 hidden by the filter)') "hidden ticks are counted: $($ctx.Status.Text)"
Switch-ChatTreeNode -Ctx $ctx -Item (& $row 'p')
Assert ((& $boxes) -ceq 'g1,k1,k2,p') "opening the branch shows the children ticked: $(& $boxes)"
& $reset
$ctx.Search.Text = 'T-p'
(& $row 'p').Checked = $true
Assert ((& $ticked) -ceq 'g1,k1,k2,p') 'children hidden by the filter are ticked'
Assert (@(Get-ChatPanelSelections -Ctx $ctx).Count -eq 4) 'the actions see the hidden ticked chats'
$ctx.Search.Text = ''
Assert ((& $boxes) -ceq 'g1,k1,k2,p') 'and their boxes are ticked when listed again'

# several selected rows: one box applies to all of them, each with its subtree
& $reset
(& $row 'k1').Selected = $true; (& $row 'o').Selected = $true
(& $row 'o').Checked = $true
Assert ((& $ticked) -ceq 'g1,k1,o') "ticking one of the selected ticks all, with subtrees: $(& $ticked)"
(& $row 'k1').Checked = $false
Assert ((& $ticked) -ceq '') 'unticking one of the selected unticks all'
(& $row 'q').Checked = $true
Assert ((& $ticked) -ceq 'q') 'a box outside the selection acts on that row only'
Assert ($ctx.List.SelectedItems.Count -eq 2) 'ticking does not change the selection'

# Space does the same, once per row (the list's own Space toggle is suppressed)
& $reset
(& $row 'k2').Selected = $true; (& $row 'o').Selected = $true; (& $row 'o').Focused = $true
[void][Test.TickU]::SendMessage($ctx.List.Handle, 0x100, [IntPtr]32, [IntPtr]0)
Assert ((& $ticked) -ceq 'k2,o' -and (& $boxes) -ceq 'k2,o') "Space ticks every selected row: $(& $ticked) / $(& $boxes)"
[void][Test.TickU]::SendMessage($ctx.List.Handle, 0x100, [IntPtr]32, [IntPtr]0)
Assert ((& $ticked) -ceq '' -and (& $boxes) -ceq '') 'Space again unticks them'

# a real click: the box ticks and keeps the selection, the text only selects
& $reset
$click = { param($x, $y) $l = [IntPtr](($y -shl 16) -bor $x); [void][Test.TickU]::PostMessage($ctx.List.Handle, 0x202, [IntPtr]0, $l); [void][Test.TickU]::SendMessage($ctx.List.Handle, 0x201, [IntPtr]1, $l); [System.Windows.Forms.Application]::DoEvents() }
$ctx.List.Size = New-Object System.Drawing.Size(900, 400)
$it = & $row 'o'; $y = $it.Bounds.Top + [int]($it.Bounds.Height / 2)
& $click ($it.GetBounds('Icon').Left - 8) $y
Assert ((& $ticked) -ceq 'o') "a click on the box ticks: $(& $ticked)"
& $click ($it.GetBounds('Label').Left + 40) $y
Assert ((& $ticked) -ceq 'o' -and $ctx.List.SelectedItems.Count -eq 1) 'a click on the text selects and leaves the tick alone'

# several highlighted rows, one real click on a box (button down, then up, as messages): Windows toggles every selected row
# itself, one event each, some after the button is up; every highlighted row must end ticked, then unticked, selection kept
& $reset
$clickDownUp = { param($x, $y) $l = [IntPtr](($y -shl 16) -bor $x); [void][Test.TickU]::PostMessage($ctx.List.Handle, 0x201, [IntPtr]1, $l); [System.Windows.Forms.Application]::DoEvents(); [void][Test.TickU]::PostMessage($ctx.List.Handle, 0x202, [IntPtr]0, $l); [System.Windows.Forms.Application]::DoEvents() }
$boxAt = { param($id) $i = & $row $id; $script:boxY = $i.Bounds.Top + [int]($i.Bounds.Height / 2); $script:boxX = $i.GetBounds('Icon').Left - 8 }
foreach ($id in 'k2', 'o', 'q') { (& $row $id).Selected = $true }
& $boxAt 'o'; & $clickDownUp $boxX $boxY
Assert ((& $ticked) -ceq 'k2,o,q' -and (& $boxes) -ceq 'k2,o,q') "one click on a box ticks every highlighted row: $(& $ticked) / $(& $boxes)"
Assert ($ctx.List.SelectedItems.Count -eq 3) 'the click keeps the highlighted rows'
$ctx.TickPress = $null
& $boxAt 'q'; & $clickDownUp $boxX $boxY
Assert ((& $ticked) -ceq '' -and (& $boxes) -ceq '') "the next click unticks every highlighted row: $(& $ticked) / $(& $boxes)"
& $reset
(& $row 'k2').Checked = $true   # mixed: only k2 (the first of the highlighted rows) is ticked, so a click on the unticked o ticks the rest
foreach ($id in 'k2', 'o', 'q') { (& $row $id).Selected = $true }
& $boxAt 'o'; & $clickDownUp $boxX $boxY
Assert ((& $ticked) -ceq 'k2,o,q') "a click on an unticked box ticks all, whatever the first row was: $(& $ticked)"
$ctx.TickPress = $null

# with the left button down and the pointer off the box, the box does not change; on the box it does
& $reset
$realPointer = ${function:Test-ChatPointerOnTickBox}
$ctx.MouseButtonsProbe = { [System.Windows.Forms.MouseButtons]::Left }
function Test-ChatPointerOnTickBox { param($Ctx) return $false }
(& $row 'o').Checked = $true
Assert ((& $ticked) -ceq '' -and (& $boxes) -ceq '') "a button held outside the box blocks the toggle: $(& $ticked) / $(& $boxes)"
function Test-ChatPointerOnTickBox { param($Ctx) return $true }
(& $row 'o').Checked = $true
Assert ((& $ticked) -ceq 'o') 'on the box the toggle goes through'
${function:Test-ChatPointerOnTickBox} = $realPointer
$ctx.MouseButtonsProbe = { [System.Windows.Forms.MouseButtons]::None }

# the actions: ticked first, selected rows when nothing is ticked
& $reset
(& $row 'q').Selected = $true
Assert (@(Get-ChatPanelSelections -Ctx $ctx | ForEach-Object { $_.Chat.ChatId }) -join ',' -ceq 'q') 'nothing ticked: the selected row'
(& $row 'o').Checked = $true
Assert (@(Get-ChatPanelSelections -Ctx $ctx | ForEach-Object { $_.Chat.ChatId }) -join ',' -ceq 'o') 'ticked wins over selected'
Assert ((Get-ChatPanelSelection -Ctx $ctx).Chat.ChatId -ceq 'q') 'the right-click menu still acts on the selected row'

# Ctrl+A and Esc, hidden ticks included
& $reset
$ctx.Search.Text = 'T-o'; & $press ([System.Windows.Forms.Keys]::Control -bor [System.Windows.Forms.Keys]::A)
$ctx.Search.Text = 'T-q'; & $press ([System.Windows.Forms.Keys]::Control -bor [System.Windows.Forms.Keys]::A)
Assert ((& $ticked) -ceq 'o,q') 'Ctrl+A ticks what is listed and keeps the rest'
& $press ([System.Windows.Forms.Keys]::Escape)
Assert ($ctx.Picked.Count -eq 0 -and (& $boxes) -ceq '') 'Esc unticks everything, hidden ticks included'

# a refresh and a sort keep the ticks without ticking anything else
& $reset
(& $row 'k1').Checked = $true
Update-ChatPanel -Ctx $ctx -Load; Set-ChatPanelSort -Ctx $ctx -Index 0
Assert ((& $ticked) -ceq 'g1,k1' -and (& $boxes) -ceq 'g1,k1') "refresh and sort keep the ticks: $(& $ticked) / $(& $boxes)"

# the right-click item ticks the branch only
& $reset
(& $row 'q').Checked = $true; (& $row 'k1').Selected = $true
Select-ChatBranch -Ctx $ctx
Assert ((& $ticked) -ceq 'g1,k1') "Tick with its child sessions: $(& $ticked)"
$form.Dispose()
'PASS: chat ticks - subtree, multi-selection, Space, clicks, hidden ticks, actions, Ctrl+A and Esc.'
