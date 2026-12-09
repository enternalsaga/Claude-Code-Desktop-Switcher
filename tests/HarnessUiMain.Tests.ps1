$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '_TestHelper.ps1')
$root = Split-Path $PSScriptRoot -Parent
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
foreach ($f in 'Ui.ChatStatus', 'Ui.Main', 'Ui.MainChats', 'Ui.ChatTree', 'Ui.ChatTarget', 'Ui.ChatSelection', 'Ui.ChatRestart', 'Ui.MainChatActions', 'Ui.MainDrive', 'Storage.Scan', 'Ui.Storage', 'Ui.StorageActions') { . (Join-Path $root "src\$f.ps1") }

# ---- fakes for what ClaudeSwitcher.ps1 and the harness layer give the window --------------------------------------------
$script:Store = @{}
function Get-Setting { param($Name) return $script:Store[$Name] }
function Set-Setting { param($Name, $Value) $script:Store[$Name] = $Value }
function Write-HarnessLog { param($Message) $script:Logged += , $Message }
$script:Logged = @()
function Get-HarnessDisplayName { param($Harness) $Harness.Name.Substring(0, 1).ToUpperInvariant() + $Harness.Name.Substring(1) }
function Test-HarnessInstalled { param($Harness) return [bool]$Harness.Adapter.Installed }
$script:FakeCatalog = @()
$script:FakeState = @{}
$script:SyncOn = $true
function Test-SyncReady { return $script:SyncOn }
function Get-SyncSession { return [pscustomobject]@{ Root = 'X:\none'; Key = [byte[]](1..4) } }
function Get-SyncCatalog { param($Root, $Key) return $script:FakeCatalog }
function Get-SyncState { return $script:FakeState }
function Get-SyncPathRoots { return @{ Work = 'D:\Work' } }
$script:Harnesses = @()
$script:FakeTargets = @([pscustomobject]@{ Harness = 'claude'; Id = 'Default'; Name = 'Default' }, [pscustomobject]@{ Harness = 'claude'; Id = 'Work2'; Name = 'Work2' }, [pscustomobject]@{ Harness = 'codex'; Id = 'Default'; Name = 'Default' })
function Get-HarnessTransferTargets { return $script:FakeTargets }
function Get-Harnesses { return $script:Harnesses }
function Get-Harness { param($Name) return ($script:Harnesses | Where-Object { $_.Name -eq $Name } | Select-Object -First 1) }
function New-FakeHarness($name, $installed, $chats, [switch]$NoNew) {
    $profiles = @([pscustomobject]@{ Harness = $name; Id = 'Default'; Name = 'Default'; Pid = $null; IsDefault = $true })
    $ad = @{ Installed = $installed; Detect = { [pscustomobject]@{ Installed = $true } }; GetProfiles = { $profiles }.GetNewClosure(); Launch = { param($p) 'launched' }; ListChats = { param($p) $chats }.GetNewClosure() }
    if (-not $NoNew) { $ad['NewProfile'] = { param($n) 'ok' }; $ad['NewShortcut'] = { param($p, $d) 'ok' } }
    [pscustomobject]@{ Name = $name; Adapter = $ad }
}

# ---- pure helpers ---------------------------------------------------------------------------------------------------------
$bullet = [string][char]0x25CF
Assert ((Get-DriveTabBadge -Statuses @('UpToDate', 'NotHere')) -eq $false) 'badge: nothing to do'
Assert ((Get-DriveTabBadge -Statuses @('UpToDate', 'DriveNewer')) -eq $true) 'badge: newer on drive'
Assert ((Get-DriveTabBadge -Statuses @('Diverged')) -eq $true) 'badge: diverged'
Assert ((Get-DriveTabBadge -Statuses @()) -eq $false) 'badge: empty'
Assert ((Get-DriveTabText -Badge $false) -eq 'Drive') 'tab text plain'

# a pull into an open Claude profile offers a restart: Claude lists new chats only at start-up
$claudeP = [pscustomobject]@{ Harness = 'claude'; Id = 'Account 2'; Name = 'DL1'; Path = 'C:\p\Account 2\' }
Assert (Test-ChatPullNeedsRestart -Profile $claudeP -Status 'copied') 'restart: copied into Claude'
Assert (-not (Test-ChatPullNeedsRestart -Profile $claudeP -Status 'same')) 'restart: nothing changed'
Assert (-not (Test-ChatPullNeedsRestart -Profile ([pscustomobject]@{ Harness = 'codex' }) -Status 'copied')) 'restart: Codex is not Claude'
$script:Running = @{}; $script:Answer = 'Yes'; $script:Asked = @(); $script:Restarted = @()
function Get-RunningProfileMap { return $script:Running }
function Show-Message { param($Text, $Title, $Buttons, $Icon) $script:Asked += $Text; return $script:Answer }
function Restart-ClaudeProfile { param($Target, $ProcessId) $script:Restarted += "$($Target.Id)|$ProcessId" }
function Get-ClaudeWorkingSessions { param($Profile) return @() }
function Save-InterruptedSessions { param($Profile, $Sessions) }
function Show-InterruptedNotice { param($Profile) }
$pulled = @{ Kind = 'message'; Text = 'Copied into Claude / DL1.'; Restart = $true }
Request-ChatPullRestart -Profile $claudeP -Result $pulled
Assert ($script:Asked.Count -eq 0) 'a closed profile is not asked about'
$script:Running = @{ 'C:\p\Account 2' = 42 }
Request-ChatPullRestart -Profile $claudeP -Result $pulled
Assert ($script:Asked.Count -eq 1 -and $script:Asked[0] -like '*Restart now?*' -and ($script:Restarted -join ',') -eq 'Account 2|42') "an open profile is restarted on Yes: $($script:Restarted -join ',')"
$script:Answer = 'No'
Request-ChatPullRestart -Profile $claudeP -Result $pulled
Assert ($script:Restarted.Count -eq 1) 'No leaves it running'
Request-ChatPullRestart -Profile $claudeP -Result @{ Kind = 'message'; Text = 'same'; Restart = $false }
Assert ($script:Asked.Count -eq 2) 'no question when nothing changed'
Remove-Item Function:\Get-RunningProfileMap, Function:\Show-Message, Function:\Restart-ClaudeProfile, Function:\Get-ClaudeWorkingSessions, Function:\Save-InterruptedSessions, Function:\Show-InterruptedNotice
Assert ((Get-DriveTabText -Badge $true) -eq "Drive $bullet") 'tab text with dot'

Assert ((Get-MainLastTab) -eq 'claude') 'default tab'
Set-MainLastTab -Key 'drive'
Assert ((Get-MainLastTab) -eq 'drive' -and $script:Store['Ui.LastTab'] -eq 'drive') 'tab is stored and read back'
$script:Store['Ui.LastTab'] = 'nonsense'
Assert ((Get-MainLastTab) -eq 'claude') 'an unknown stored tab falls back to claude'
Set-MainLastTab -Key 'bogus'
Assert ($script:Store['Ui.LastTab'] -eq 'nonsense') 'an unknown tab is not stored'

# chat rows: one per state
$chat = [pscustomobject]@{ ChatId = 'c1'; Title = 'Fix login'; Cwd = $root; Activity = 1000 }
$gone = [pscustomobject]@{ ChatId = 'c2'; Title = 'Notes'; Cwd = 'Q:\no\such\folder'; Activity = 2000 }
$none = [pscustomobject]@{ ChatId = 'c3'; Title = 'Loose'; Cwd = $null; Activity = 3000 }
$rowOf = { param($sync, $c, [bool]$miss = $false) Get-ChatListRow -Chat $c -Status ([pscustomobject]@{ Sync = $sync; Row = [pscustomobject]@{ MachineName = 'LAPTOP'; pushedAt = 1000; lastActivityAt = 1000 }; FromMachine = 'LAPTOP'; CwdMissing = $miss }) }
$expect = @(
    @('NoSync', 'Set up Drive sync', 'none'), @('NotOnDrive', 'Not on Drive', 'off'), @('LocalNewer', 'Changed here, push to update', 'up'),
    @('DriveNewer', 'Newer on Drive (from LAPTOP)', 'down'), @('Diverged', 'Changed on both machines', 'warn'))
foreach ($e in $expect) {
    $r = & $rowOf $e[0] $chat
    Assert ($r.DriveText -eq $e[1] -and $r.ImageKey -eq $e[2]) "row view $($e[0]): '$($r.DriveText)' / $($r.ImageKey)"
}
$syn = & $rowOf 'Synced' $chat
Assert ($syn.DriveText -like 'On Drive, *' -and $syn.ImageKey -eq 'ok') "synced row view: $($syn.DriveText)"
$m = & $rowOf 'NotOnDrive' $gone $true
Assert ($m.CwdMissing -and $m.Folder -eq 'folder (not found)' -and $m.Tooltip -eq 'Q:\no\such\folder') "missing folder view: $($m.Folder)"
Assert ((& $rowOf 'NotOnDrive' $none).Folder -eq 'no folder') 'a chat without folder'
Assert ((& $rowOf 'NotOnDrive' $chat).Folder -eq (Split-Path $root -Leaf)) 'folder column shows the leaf'

# buttons
$a = Get-ChatPanelActions -Sync 'NotOnDrive' -HasSelection $false -CwdMissing $false -Gone $false
Assert ($a.Continue -and -not $a.Move -and -not $a.Push -and -not $a.Pull -and -not $a.Choose) 'no selection: only Continue'
$a = Get-ChatPanelActions -Sync 'NotOnDrive' -HasSelection $true -CwdMissing $false -Gone $false
Assert ($a.Move -and $a.Push -and -not $a.Pull -and -not $a.Choose -and $a.Highlight -eq 'Push') 'NotOnDrive: push is the move'
$a = Get-ChatPanelActions -Sync 'Synced' -HasSelection $true -CwdMissing $false -Gone $false
Assert ($a.Push -and -not $a.Pull -and -not $a.Highlight) 'Synced: nothing highlighted'
$a = Get-ChatPanelActions -Sync 'DriveNewer' -HasSelection $true -CwdMissing $false -Gone $false
Assert ($a.Pull -and $a.Highlight -eq 'Pull') 'DriveNewer: pull'
$a = Get-ChatPanelActions -Sync 'Diverged' -HasSelection $true -CwdMissing $true -Gone $false
Assert ($a.Pull -and $a.Choose -and $a.Highlight -eq 'Pull') 'Diverged with missing folder'
$a = Get-ChatPanelActions -Sync 'LocalNewer' -HasSelection $true -CwdMissing $false -Gone $false
Assert ($a.Highlight -eq 'Push' -and -not $a.Pull) 'LocalNewer: push'
$a = Get-ChatPanelActions -Sync 'NoSync' -HasSelection $true -CwdMissing $false -Gone $false
Assert ($a.Push -and $a.Pull) 'no sync yet: push and pull open the setup'
$a = Get-ChatPanelActions -Sync 'NotOnDrive' -HasSelection $true -CwdMissing $false -Gone $true
Assert (-not $a.Move -and -not $a.Push) 'a chat whose file is gone cannot be moved or pushed'

# search
$views = @((& $rowOf 'NotOnDrive' $chat), (& $rowOf 'NotOnDrive' $gone $true), (& $rowOf 'NotOnDrive' $none))
Assert (@(Select-ChatListRows -Rows $views -Text '').Count -eq 3) 'empty search keeps all'
Assert (@(Select-ChatListRows -Rows $views -Text 'NOTES').Count -eq 1) 'search by title, any case'
Assert (@(Select-ChatListRows -Rows $views -Text 'not found').Count -eq 1) 'search by folder column'
Assert (@(Select-ChatListRows -Rows $views -Text 'zzz').Count -eq 0) 'search with no hit'

# the chat tree: project > parent > children
$node = { param($id, $cwd, $spawn, $fork) [pscustomobject]@{ Chat = [pscustomobject]@{ ChatId = $id; SpawnedFrom = $spawn; Parent = $fork }; Tooltip = $cwd } }
$treeRows = @(
    (& $node 'w1' 'D:\B' 'o' $null), (& $node 'o' 'D:\A' $null $null), (& $node 'x' 'D:\B\' $null $null),
    (& $node 'w2' 'D:\A' 'o' $null), (& $node 'f' 'D:\A' $null 'w1'), (& $node 'g' 'D:\A' 'gone' $null),
    (& $node 's' 'C:\d\scratch-workspaces\a\b\1' $null $null), (& $node 'c1' 'D:\C' 'c2' $null), (& $node 'c2' 'D:\C' 'c1' $null))
$shape = { param($t) (@($t | ForEach-Object { '{0}{1}' -f ('.' * $_.Depth), $_.Row.Chat.ChatId }) -join ',') }
$t = @(Get-ChatTreeRows -Rows $treeRows)
Assert ((& $shape $t) -eq 'o,.w1,..f,.w2,g,x,s,c1,.c2') "tree order: children under their parent in list order, the fork under the spawn: $(& $shape $t)"
Assert ($t[0].Group -eq 'D:\A' -and $t[1].Group -eq 'D:\A' -and $t[5].Group -eq 'D:\B' -and $t[6].Group -eq '') 'a child joins its top chat''s project; a scratch folder is no project'
Assert ($t[0].HasChildren -and -not $t[2].HasChildren -and -not $t[0].Collapsed) 'parents are marked'
Assert ((& $shape (Get-ChatTreeRows -Rows $treeRows -Collapsed @{ o = $true })) -eq 'o,g,x,s,c1,.c2') 'a closed parent hides every chat under it'
Assert ((@(Get-ChatTreeRows -Rows $treeRows -Collapsed @{ o = $true })[0]).Collapsed) 'the closed parent is marked closed'
Assert ((@(Get-ChatBranchIds -Rows $treeRows -ChatId 'o') | Sort-Object) -join ',' -eq 'f,o,w1,w2') 'a branch is the chat and everything under it'
Assert ((@(Get-ChatBranchIds -Rows $treeRows -ChatId 'x')) -join ',' -eq 'x') 'a chat without children is a branch of one'
Assert ((@(Get-ChatGroupIds -Rows $treeRows -ChatId 'f') | Sort-Object) -join ',' -eq 'f,g,o,w1,w2') 'a project is every chat of its folder: the trees of D:\A, children included, whichever chat you start from'
Assert ((@(Get-ChatGroupIds -Rows $treeRows -ChatId 'x')) -join ',' -eq 'x' -and (@(Get-ChatGroupIds -Rows $treeRows -ChatId 'nope')).Count -eq 0) 'another project is left out; an unknown chat has no project'
$noFolder = @((& $node 's' 'C:\d\scratch-workspaces\a\1' $null $null), (& $node 's2' 'C:\d\scratch-workspaces\b\2' $null $null), (& $node 's3' 'C:\d\scratch-workspaces\a\1' 's' $null), (& $node 'n' '' $null $null))
Assert ((@(Get-ChatGroupIds -Rows $noFolder -ChatId 's') | Sort-Object) -join ',' -eq 's,s3' -and (@(Get-ChatGroupIds -Rows $noFolder -ChatId 's2')) -join ',' -eq 's2' -and (@(Get-ChatGroupIds -Rows $noFolder -ChatId 'n')) -join ',' -eq 'n') 'chats without a project (no folder, scratch folder) are not one project: only the chat and its children'
Assert (@(Get-ChatTreeRows -Rows @()).Count -eq 0) 'no rows, no tree'
Assert ((& $shape (Get-ChatTreeRows -Rows @((& $node 'me' 'D:\A' 'me' $null), (& $node 'k' 'D:\A' 'me' $null)))) -eq 'me,.k') 'a chat that names itself as parent is a top chat'
Assert ((& $shape (Get-ChatTreeRows -Rows @((& $node 'a' 'D:\A' 'b' $null), (& $node 'b' 'D:\A' 'a' $null)) -Collapsed @{ a = $true })) -eq 'a') 'a closed chat in a cycle hides the rest of the cycle once'
Assert ((Get-ChatGroupHeader -Cwd 'D:\Work\proj' -Count 3) -eq 'proj (3)' -and (Get-ChatGroupHeader -Cwd '' -Count 1) -eq 'No folder (1)') 'group headers'
Assert ((Get-ChatParentId ([pscustomobject]@{ ChatId = 'a'; Parent = 'p' })) -eq 'p' -and (Get-ChatParentId ([pscustomobject]@{ ChatId = 'a' })) -eq '') 'parent id falls back to the fork, then none'

# profile lists as tall as their profiles
Assert ((Get-ProfileListFitHeight -Count 3 -RowHeight 20 -HeaderHeight 24) -eq (24 + 5 * 20 + 4)) 'profiles plus two empty rows'
Assert ((Get-ProfileListFitHeight -Count 1 -RowHeight 20 -HeaderHeight 24 -MinRows 5) -eq (24 + 5 * 20 + 4)) 'never fewer than MinRows'

# choose folder
$fix = Get-ChatFolderFix -Cwd 'D:\Work\proj\sub' -Roots @{ Work = 'D:\Work' }
Assert ($fix.Kind -eq 'root' -and $fix.Name -eq 'Work' -and $fix.OldPath -eq 'D:\Work') 'a folder under a known root fixes the root'
$fix = Get-ChatFolderFix -Cwd (Join-Path $root 'no-such-sub\deeper') -Roots @{ Work = 'D:\Work' }
Assert ($fix.Kind -eq 'open' -and $fix.Path -eq $root) "otherwise open the nearest existing parent: $($fix.Path)"
Assert ((Get-ChatFolderFix -Cwd 'Q:\a\b' -Roots @{}).Kind -eq 'none') 'nothing exists up the path: no fix'

# drive tab rows
$rows = @(
    [pscustomobject]@{ chatKey = 'claude:a'; bundleId = 'b1'; harness = 'claude'; Title = 'Same'; MachineName = 'LAPTOP'; lastActivityAt = 1000 },
    [pscustomobject]@{ chatKey = 'claude:b'; bundleId = 'b2'; harness = 'claude'; Title = 'Newer'; MachineName = 'LAPTOP'; lastActivityAt = 2000 },
    [pscustomobject]@{ chatKey = 'codex:c'; bundleId = 'b3'; harness = 'codex'; Title = 'Absent'; MachineName = 'LAPTOP'; lastActivityAt = 3000 },
    [pscustomobject]@{ chatKey = 'claude:d'; bundleId = 'b4'; harness = 'claude'; Title = 'Both'; MachineName = 'LAPTOP'; lastActivityAt = 4000 },
    [pscustomobject]@{ chatKey = 'claude:e'; bundleId = 'b5'; harness = 'claude'; Title = 'Edited here'; MachineName = 'LAPTOP'; lastActivityAt = 5000 })
$state = @{
    'claude:e' = @{ lastBundleId = 'b5'; localActivityAtSync = 100; profileId = 'Default' }
    'claude:a' = @{ lastBundleId = 'b1'; localActivityAtSync = 1000; profileId = 'Default' }
    'claude:b' = @{ lastBundleId = 'old'; localActivityAtSync = 500; profileId = 'Default' }
    'claude:d' = @{ lastBundleId = 'old'; localActivityAtSync = 100; profileId = 'Default' } }
$local = @{
    'a' = [pscustomobject]@{ ChatId = 'a'; Activity = 1000; Profile = [pscustomobject]@{ Id = 'Default' } }
    'b' = [pscustomobject]@{ ChatId = 'b'; Activity = 500; Profile = [pscustomobject]@{ Id = 'Default' } }
    'd' = [pscustomobject]@{ ChatId = 'd'; Activity = 900; Profile = [pscustomobject]@{ Id = 'Default' } }
    'e' = [pscustomobject]@{ ChatId = 'e'; Activity = 900; Profile = [pscustomobject]@{ Id = 'Default' } } }
$lookup = New-MainChatLookup -LocalChats @($local.Values | ForEach-Object { [pscustomobject]@{ Harness = 'claude'; Chat = $_ } }) -State $state
$view = @(Get-DriveCatalogRows -Rows $rows -State $state -LocalChatLookup $lookup)
Assert ($view.Count -eq 5) 'drive tab: one view per row'
$by = @{}; foreach ($v in $view) { $by[$v.Row.Title] = $v }
Assert ($by['Same'].Status -eq 'UpToDate' -and $by['Same'].StatusText -eq 'Up to date') 'drive row UpToDate'
Assert ($by['Newer'].Status -eq 'DriveNewer' -and $by['Newer'].StatusText -eq 'Newer on Drive') 'drive row DriveNewer'
Assert ($by['Absent'].Status -eq 'NotHere' -and $by['Absent'].StatusText -eq 'Not here') 'drive row NotHere'
Assert ($by['Both'].Status -eq 'Diverged' -and $by['Both'].StatusText -eq 'Changed on both') 'drive row Diverged'
Assert ($by['Edited here'].Status -eq 'LocalNewer' -and $by['Edited here'].StatusText -eq 'Changed here, not pushed') 'drive row LocalNewer, as the chat list says'
Assert ($by['Newer'].HarnessText -eq 'Claude') 'drive row harness name'
# the two tabs never disagree about a chat
foreach ($k in 'a', 'b', 'd', 'e') {
    $row = $rows | Where-Object { $_.chatKey -eq "claude:$k" }
    $s1 = Get-HarnessChatSyncStatus -Chat $local[$k] -Harness 'claude' -Catalog @($row) -State $state
    $want = @{ Synced = 'UpToDate'; LocalNewer = 'LocalNewer'; DriveNewer = 'DriveNewer'; Diverged = 'Diverged' }[$s1.Sync]
    Assert ($by[$row.Title].Status -eq $want) "chat '$($row.Title)': list says $($s1.Sync), Drive tab says $($by[$row.Title].Status)"
}
$need = @(Get-DriveCatalogRows -Rows $rows -State $state -LocalChatLookup $lookup -NeedsActionOnly)
Assert ($need.Count -eq 2 -and (@($need | ForEach-Object { $_.Status } | Sort-Object) -join ',') -eq 'Diverged,DriveNewer') 'needs-action filter keeps DriveNewer and Diverged'

$targets = @(
    [pscustomobject]@{ Harness = 'claude'; Id = 'Default'; Name = 'Default'; IsDefault = $true },
    [pscustomobject]@{ Harness = 'claude'; Id = 'Work2'; Name = 'Work2'; IsDefault = $false },
    [pscustomobject]@{ Harness = 'codex'; Id = 'Default'; Name = 'Default'; IsDefault = $true })
$t = Get-DefaultPullTarget -Row $rows[1] -State @{ 'claude:b' = @{ profileId = 'Work2' } } -Targets $targets
Assert ($t.Id -eq 'Work2' -and $t.Harness -eq 'claude') 'pull target: the profile that received it before'
$t = Get-DefaultPullTarget -Row $rows[1] -State @{} -Targets $targets
Assert ($t.Id -eq 'Default' -and $t.Harness -eq 'claude') 'pull target: Default of the same harness'
$t = Get-DefaultPullTarget -Row $rows[2] -State @{} -Targets $targets
Assert ($t.Harness -eq 'codex') 'pull target: the harness of the row'

# the move dialog never offers the profile the chat is already in
$mt = @(
    [pscustomobject]@{ Harness = 'claude'; Id = 'Default'; Name = 'Default' }, [pscustomobject]@{ Harness = 'claude'; Id = 'Work2'; Name = 'Work2' },
    [pscustomobject]@{ Harness = 'codex'; Id = 'Default'; Name = 'Default' })
. (Import-TestFunctions -Files @((Join-Path $root 'src\Ui.Harness.ps1'), (Join-Path $root 'src\Harness.Core.ps1')) -Names @('Get-HarnessMoveTargets', 'Get-HarnessMoveBlock', 'Get-HarnessMoveHint', 'Resolve-TransferMode'))
Assert ($null -eq (Get-HarnessMoveBlock -Mode 'handoff' -Count 1)) 'move block: one chat may hand off'
Assert ((Get-HarnessMoveBlock -Mode 'handoff' -Count 3) -like '*one chat at a time*') 'move block: several chats cannot hand off'
Assert ($null -eq (Get-HarnessMoveBlock -Mode 'native' -Count 3) -and $null -eq (Get-HarnessMoveBlock -Mode 'codex-import' -Count 3)) 'move block: native copy and Codex import take several'
$mc = [pscustomobject]@{ ChatId = 'a'; Profile = [pscustomobject]@{ Id = 'Default' } }
$left = @(Get-HarnessMoveTargets -Chat $mc -SourceHarness 'claude' -Targets $mt)
Assert ($left.Count -eq 2 -and -not ($left | Where-Object { $_.Harness -eq 'claude' -and $_.Id -eq 'Default' })) 'the source profile is not a target (same id in another harness stays)'
Assert (@(Get-HarnessMoveTargets -Chat ([pscustomobject]@{ ChatId = 'a' }) -SourceHarness 'claude' -Targets $mt).Count -eq 3) 'a chat without profile keeps every target'

# the "To" box next to Move: its texts, its first choice and the "In target" status of a chat
. (Import-TestFunctions -Files @((Join-Path $root 'ClaudeSwitcher.ps1')) -Names @('Test-TitleNeedsSync', 'Get-SessionActivity', 'Read-ChatJson', 'Read-ChatHead'))
$script:Harnesses = @((New-FakeHarness 'claude' $true @()), (New-FakeHarness 'codex' $true @()))
Assert ((Get-ChatTargetLabel -Target $mt[1]) -eq 'Claude / Work2' -and (Get-ChatTargetLabel -Target $mt[2]) -eq 'Codex / Default') 'target text: <Harness> / <Profile>'
Assert ((Get-ChatTargetKey -Target $mt[1]) -eq 'claude|Work2') 'target key: harness|id'
Assert ((Select-ChatTargetDefault -Targets $mt -Remembered 'codex|Default') -eq 2) 'the remembered target is chosen when it is still listed'
Assert ((Select-ChatTargetDefault -Targets $mt -Remembered 'claude|Gone') -eq 0 -and (Select-ChatTargetDefault -Targets $mt -Remembered '') -eq 0) 'an unknown or missing remembered target falls back to the first'
Assert ((Select-ChatTargetDefault -Targets @() -Remembered 'x|y') -eq -1) 'no target: nothing chosen'
$srcChat = [pscustomobject]@{ ChatId = 'local_a'; Title = 'Plan'; Activity = 2000 }
$idx = @{
    'local_older' = [pscustomobject]@{ At = 1000; Title = 'Plan'; Previous = $null }
    'local_newer' = [pscustomobject]@{ At = 3000; Title = 'Plan'; Previous = $null }
    'local_same'  = [pscustomobject]@{ At = 2000; Title = 'Plan'; Previous = $null }
    'local_ren'   = [pscustomobject]@{ At = 2000; Title = 'Plan B'; Previous = @('Old') }
    'local_back'  = [pscustomobject]@{ At = 2000; Title = 'Plan B'; Previous = @('Plan') }
    'local_newren' = [pscustomobject]@{ At = 3000; Title = 'Plan B'; Previous = @('Old') }
    'local_newback' = [pscustomobject]@{ At = 3000; Title = 'Plan B'; Previous = @('Plan') } }
$st = { param($id) Get-ChatTargetStatus -Chat ([pscustomobject]@{ ChatId = $id; Title = 'Plan'; Activity = 2000 }) -Index $idx }
Assert ((& $st 'local_none') -eq '') 'In target: not there is empty'
Assert ((& $st 'local_older') -eq 'older' -and (& $st 'local_newer') -eq 'newer') 'In target: older and newer copies'
Assert ((& $st 'local_same') -eq 'up to date' -and (& $st 'local_ren') -eq 'renamed') 'In target: same time is up to date, or renamed when only the title differs'
Assert ((& $st 'local_back') -eq 'up to date') 'In target: a title the target renamed itself afterwards is kept (up to date)'
Assert ((& $st 'local_newren') -eq 'renamed' -and (& $st 'local_newback') -eq 'newer') 'In target: a newer copy with another title is still renamed by Move (as Copy-CodeSession does), unless the target renamed it last'
Assert ((Get-ChatTargetStatus -Chat $srcChat -Index $null) -eq '') 'In target: no index (handoff target) is empty'
$tdir = Join-Path ([IO.Path]::GetTempPath()) ('target-index-' + [guid]::NewGuid().ToString('N')); New-Item -ItemType Directory -Path $tdir | Out-Null
[IO.File]::WriteAllText((Join-Path $tdir 'local_x.json'), '{"title":"Hello","lastActivityAt":5000,"previousTitles":["Hi"]}')
[IO.File]::WriteAllText((Join-Path $tdir 'other.json'), '{"title":"Not a chat"}')
function Get-CodeSessionStore { param($Target) return (Get-Item -LiteralPath $tdir) }
$ti = Read-ChatTargetIndex -Target $mt[1]
Assert ($ti.Count -eq 1 -and $ti['local_x'].At -eq 5000 -and $ti['local_x'].Title -eq 'Hello' -and $ti['local_x'].Previous -contains 'Hi') 'the target store is read once into ChatId -> activity, title, old titles'
Assert ((Read-ChatTargetIndex -Target $mt[2]).Count -eq 0) 'a Codex target has no index (not read)'
function Get-CodeSessionStore { param($Target) return $null }
Assert ((Read-ChatTargetIndex -Target $mt[1]).Count -eq 0) 'a profile without a chat store has an empty index'
Remove-Item Function:\Get-CodeSessionStore; Remove-Item -LiteralPath $tdir -Recurse -Force

# several selected chats: a button is on when it fits at least one of them; Choose folder only for one
$sv = { param($sync, [bool]$missing = $false, $rollout = $null) $c = [pscustomobject]@{ ChatId = [guid]::NewGuid(); Title = 't' }; if ($null -ne $rollout) { $c | Add-Member HasRollout $rollout }; [pscustomobject]@{ Chat = $c; Status = [pscustomobject]@{ Sync = $sync }; CwdMissing = $missing } }
$sa = Get-ChatSelectionActions -Views @((& $sv 'DriveNewer'), (& $sv 'NotOnDrive'))
Assert ($sa.Pull -and $sa.Push -and $sa.Move -and -not $sa.Choose -and $null -eq $sa.Highlight) "mixed selection: Pull fits one, Push both, no highlight: $($sa | ConvertTo-Json -Compress)"
$sa = Get-ChatSelectionActions -Views @((& $sv 'DriveNewer'), (& $sv 'Diverged'))
Assert ($sa.Highlight -eq 'Pull') 'every chat asks for Pull: Pull is highlighted'
$sa = Get-ChatSelectionActions -Views @((& $sv 'Synced' $true), (& $sv 'Synced' $true))
Assert (-not $sa.Choose -and -not $sa.Pull) 'two chats with a missing folder: Choose folder is for one chat at a time'
Assert ((Get-ChatSelectionActions -Views @((& $sv 'Synced' $true))).Choose) 'one chat with a missing folder: Choose folder on'
$sa = Get-ChatSelectionActions -Views @((& $sv 'NotOnDrive' $false $false), (& $sv 'NotOnDrive' $false $false))
Assert (-not $sa.Push -and -not $sa.Move -and $sa.Continue) 'chats whose file is gone: no Push, no Move'
$sa = Get-ChatSelectionActions -Views @()
Assert (-not $sa.Push -and -not $sa.Pull -and $sa.Continue) 'nothing selected: only Continue'

# the answer of an action on several chats
$ok = { param($t) @{ Title = $t; Result = @{ Kind = 'message'; Text = "done $t"; Prompt = $null } } }
$one = Get-ChatBatchResult -Verb 'Pushed' -Results @((& $ok 'A'))
Assert ($one.Text -eq 'done A') 'one chat keeps its own message'
$b = Get-ChatBatchResult -Verb 'Pushed' -Results @((& $ok 'A'), (& $ok 'B')) -Skipped 1 -SkipReason 'their chat file is missing'
Assert ($b.Kind -eq 'warning' -and $b.Text -eq 'Pushed 2 of 3 chat(s). 1 skipped (their chat file is missing).') "batch with a skip: $($b.Text)"
$b = Get-ChatBatchResult -Verb 'Pulled' -Results @((& $ok 'A'), @{ Title = 'B'; Result = @{ Kind = 'error'; Text = 'boom' } })
Assert ($b.Kind -eq 'warning' -and $b.Text -eq 'Pulled 1 of 2 chat(s). "B": boom') "batch with a failure names it: $($b.Text)"
$b = Get-ChatBatchResult -Verb 'Pulled' -Results @(@{ Title = 'A'; Result = @{ Kind = 'error'; Text = 'x' } }, @{ Title = 'B'; Result = @{ Kind = 'error'; Text = 'y' } })
Assert ($b.Kind -eq 'error') 'every chat failed: error'
$b = Get-ChatBatchResult -Verb 'Moved' -Results @(@{ Title = 'A'; Result = @{ Kind = 'message'; Text = 'a'; Prompt = 'p1' } }, @{ Title = 'B'; Result = @{ Kind = 'message'; Text = 'b'; Prompt = 'p2'; Restart = $true } })
Assert ($b.Kind -eq 'message' -and $b.Prompt -eq 'p2' -and $b.Restart -and $b.Text -like '*Only the last opening prompt*') "prompts and restart are carried: $($b | ConvertTo-Json -Compress)"

# a batch pull asks each folder root once: a root left unanswered is not asked again for the next chat
$script:PullCalls = @()
$realPull = ${function:Invoke-ChatPull}
function Invoke-ChatPull { param($Profile, $Status, $AskRoot, $OnDiverged) $p = & $AskRoot 'Proj'; $script:PullCalls += "$($Status.Row.chatKey)|$p"; @{ Kind = $(if ($p) { 'message' } else { 'warning' }); Text = $(if ($p) { 'copied' } else { 'needs root' }); Prompt = $null; Restart = [bool]$p } }
$script:Asked = 0
$pb = Invoke-ChatPullBatch -Profile ([pscustomobject]@{ Harness = 'claude' }) -Items @(@{ Title = 'A'; Status = @{ Row = @{ chatKey = 'a' } } }, @{ Title = 'B'; Status = @{ Row = @{ chatKey = 'b' } } }) -Ask { param($n) $script:Asked++; $null }
Assert ($script:Asked -eq 1 -and ($script:PullCalls -join ',') -eq 'a|,b|') "a declined root is asked once per batch: asked $($script:Asked), calls $($script:PullCalls -join ',')"
Assert ($pb.Kind -eq 'warning' -and -not $pb.Restart) "nothing pulled: $($pb.Text)"
$script:Asked = 0; $script:PullCalls = @()
$pb = Invoke-ChatPullBatch -Profile ([pscustomobject]@{ Harness = 'claude' }) -Items @(@{ Title = 'A'; Status = @{ Row = @{ chatKey = 'a' } } }, @{ Title = 'B'; Status = @{ Row = @{ chatKey = 'b' } } }) -Skipped 1 -SkipReason 'nothing newer on Drive' -Ask { param($n) $script:Asked++; 'D:\Proj' }
Assert ($pb.Text -eq 'Pulled 2 of 3 chat(s). 1 skipped (nothing newer on Drive).' -and $pb.Restart) "pulled two, skipped one: $($pb.Text)"
Set-Item -Path Function:\Invoke-ChatPull -Value $realPull

# the setup wizard: step 2 has two password boxes that are on the page and wide enough (the wizard is built, never shown)
. (Import-TestFunctions -Files @((Join-Path $root 'src\Ui.Sync.ps1')) -Names @('Test-SyncSetupInput'))
. (Join-Path $root 'src\Ui.SyncWizard.ps1')
$bg = [System.Drawing.Color]::FromArgb(250, 249, 245); $ink = [System.Drawing.Color]::FromArgb(38, 38, 36); $fontUI = New-Object System.Drawing.Font('Segoe UI', 9.5)
function Get-SyncSetupChoices { return @([pscustomobject]@{ Kind = 'drive'; Token = 't'; Text = 'Drive A'; Existing = $false }) }
function Get-SyncWizardCwds { return @() }
$wast = [Management.Automation.Language.Parser]::ParseFile((Join-Path $root 'src\Ui.SyncWizard.ps1'), [ref]$null, [ref]$null)
$wdef = $wast.FindAll({ param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Show-SyncSetupWizard' }, $true) | Select-Object -First 1
$wtext = $wdef.Extent.Text -replace '(?m)\[void\]\$dlg\.ShowDialog\(\)', '$pg1.List.SelectedIndex = 0; $nav.Page = 2; & $refresh; $script:Wiz = @{ Dlg = $dlg; Pg2 = $pg2; Panel = $panels[1] }; return'
Assert ($wtext -ne $wdef.Extent.Text) 'wizard: ShowDialog call found'
. ([scriptblock]::Create(($wtext -replace '^function Show-SyncSetupWizard', 'function Build-WizardForTest')))
Build-WizardForTest
$flag = { param($c) [bool][System.Windows.Forms.Control].GetMethod('GetState', [Reflection.BindingFlags]'NonPublic,Instance', $null, [Type[]]@([int]), $null).Invoke($c, @(2)) }
Assert (& $flag $script:Wiz.Panel) 'wizard: the step 2 panel is the visible one'
foreach ($tb in $script:Wiz.Pg2.Pass1, $script:Wiz.Pg2.Pass2) {
    Assert ($tb.UseSystemPasswordChar -and (& $flag $tb) -and $tb.Width -ge 200 -and $tb.Height -gt 10) 'wizard: passphrase box is a visible password box, wide enough'
    Assert ($script:Wiz.Panel.ClientRectangle.Contains($tb.Bounds) -and [object]::ReferenceEquals($tb.Parent, $script:Wiz.Panel)) 'wizard: passphrase box sits inside the step 2 panel'
}
$script:Wiz.Dlg.Dispose()

# profile panel title: "<name> accounts" when accounts can be added, the plain name otherwise
$titleOf = { param($h) @((New-HarnessProfilePanel -Harness $h).Panel.Controls | Where-Object { $_ -is [System.Windows.Forms.Label] })[0].Text }
Assert ((& $titleOf (New-FakeHarness 'codex' $true @())) -eq 'Codex accounts') 'Codex tab title'
Assert ((& $titleOf (New-FakeHarness 'antigravity' $true @() -NoNew)) -eq 'Antigravity') 'Antigravity tab title'

# profile panel buttons
Assert ((Get-ProfilePanelButtons -Adapter @{ NewProfile = {}; NewShortcut = {} }) -join ',' -eq 'Launch,Add account,Shortcuts') 'profile buttons with everything'
Assert ((Get-ProfilePanelButtons -Adapter @{ NewShortcut = {} }) -join ',' -eq 'Launch,Shortcuts') 'no Add account without NewProfile'
Assert ((Get-ProfilePanelButtons -Adapter @{}) -join ',' -eq 'Launch') 'Launch is always there'

# ---- the chat panel on a real (never shown) control tree --------------------------------------------------------------------
$c1 = [pscustomobject]@{ ChatId = 'a'; Title = 'Same'; Cwd = $root; Activity = 1000 }
$c2 = [pscustomobject]@{ ChatId = 'b'; Title = 'Newer'; Cwd = $root; Activity = 500 }
$c3 = [pscustomobject]@{ ChatId = 'z'; Title = 'Alone'; Cwd = 'Q:\gone\dir'; Activity = 50 }
$script:Harnesses = @((New-FakeHarness 'claude' $true @($c1, $c2, $c3)))
$script:FakeCatalog = @($rows[0], $rows[1])
$script:FakeState = $state
$script:SyncOn = $true
$prof = $script:Harnesses[0].Adapter.GetProfiles.Invoke()[0]
$ctx = New-HarnessChatPanel -Harness $script:Harnesses[0] -GetProfile { $prof }.GetNewClosure()
Assert ($ctx.Panel -is [System.Windows.Forms.Control]) 'chat panel is a control'
[void]$ctx.List.Handle   # a ListView only keeps its selection once it has a window handle; it is never shown
Update-ChatPanel -Ctx $ctx -Load
$items = @($ctx.List.Items)
Assert ($items.Count -eq 3) "three chats listed, got $($items.Count)"
Assert ($ctx.List.Groups.Count -eq 2 -and @($ctx.List.Groups | Where-Object { -not $_.Header }).Count -eq 0 -and $items[0].Group -and $items[2].Group) 'the project groups are made with their headers, and the rows sit in them'
# the rows are built once per load: a redraw (search, sort, branch, tab) reuses them, a Load or a new Drive read builds them again
$rowsBefore = $ctx.Views
Update-ChatPanel -Ctx $ctx
Assert ([object]::ReferenceEquals($rowsBefore, $ctx.Views) -and $ctx.List.Items.Count -eq 3) 'a redraw reuses the rows'
Update-ChatPanel -Ctx $ctx -Load
Assert (-not [object]::ReferenceEquals($rowsBefore, $ctx.Views) -and $ctx.Views.Count -eq 3) 'Load builds the rows again'
$items = @($ctx.List.Items)
$byTitle = @{}; foreach ($i in $items) { $byTitle[$i.Text] = $i }
Assert (@($ctx.List.Columns | ForEach-Object { $_.Text }) -join '|' -eq ('Title|Folder|Last active ' + [char]0x25BC + '|Drive|In target|Mirror')) 'columns, newest first by default'
Assert ($byTitle['Same'].SubItems[3].Text -like 'On Drive*' -and $byTitle['Same'].ImageKey -eq 'blank') "Same: $($byTitle['Same'].SubItems[3].Text)"
Assert ($byTitle['Newer'].SubItems[3].Text -eq 'Newer on Drive (from LAPTOP)' -and $byTitle['Newer'].ImageKey -eq 'blank') 'Newer'
Assert ($byTitle['Alone'].SubItems[3].Text -eq 'Not on Drive' -and $byTitle['Alone'].SubItems[1].Text -like '*(not found)') 'Alone: not on Drive, folder missing'
Assert ($ctx.List.SmallImageList.Images.ContainsKey('blank') -and -not $ctx.List.SmallImageList.Images.ContainsKey('warn') -and $ctx.List.SmallImageList.ImageSize.Width -eq 16) 'the chat list has one blank image, no Drive icons (the tree indent needs the width)'
Assert (-not $ctx.Buttons.Push.Enabled -and -not $ctx.Buttons.Move.Enabled -and $ctx.Buttons.Continue.Enabled) 'no selection: buttons off, Continue on'
$byTitle['Newer'].Selected = $true
Update-ChatButtons -Ctx $ctx
Assert ($ctx.Buttons.Pull.Enabled -and $ctx.Buttons.Push.Enabled -and $ctx.Buttons.Move.Enabled -and -not $ctx.Buttons.Choose.Enabled) 'DriveNewer chat: pull, push and move on'
$ctx.List.SelectedItems[0].Selected = $false
$ctx.List.Items | Where-Object { $_.Text -eq 'Alone' } | ForEach-Object { $_.Selected = $true }
Update-ChatButtons -Ctx $ctx
Assert ($ctx.Buttons.Choose.Enabled -and -not $ctx.Buttons.Pull.Enabled) 'missing folder: Choose folder on'
Assert ($ctx.List.MultiSelect) 'the chat list takes several chats'
$byTitle['Newer'].Selected = $true
Update-ChatButtons -Ctx $ctx
Assert ($ctx.List.SelectedItems.Count -eq 2 -and $ctx.Buttons.Pull.Enabled -and $ctx.Buttons.Push.Enabled -and -not $ctx.Buttons.Choose.Enabled) 'two chats: Pull fits Newer, Choose folder is off'
$byTitle['Newer'].Selected = $false
$ctx.List.SelectedItems.Clear()

# ticks that survive filters (a set of ticked chat ids), Ctrl+A and Esc; tree behaviour is in ChatTicks.Tests.ps1
$press = { param($keys) $ctx.List.GetType().GetMethod('OnKeyDown', [Reflection.BindingFlags]'NonPublic,Instance').Invoke($ctx.List, [object[]]@([System.Windows.Forms.KeyEventArgs]::new($keys))) }
$row = { param($t) @($ctx.List.Items | Where-Object { $_.Text -eq $t })[0] }
$ctx.MouseButtonsProbe = { [System.Windows.Forms.MouseButtons]::None }   # the real mouse must not decide the outcome
$ctx.Search.Text = ''; Update-ChatPanel -Ctx $ctx; $ctx.List.SelectedItems.Clear()
Assert ($ctx.List.CheckBoxes) 'the chat rows have checkboxes'
(& $row 'Same').Checked = $true; (& $row 'Newer').Checked = $true
Assert ($ctx.Picked.Count -eq 2 -and $ctx.List.SelectedItems.Count -eq 0) 'two chats ticked, nothing selected'
(& $row 'Alone').Selected = $true
Assert ($ctx.Picked.Count -eq 2 -and @(Get-ChatPanelSelections -Ctx $ctx).Count -eq 2) 'selecting a row does not tick it; the actions use the ticks'
$ctx.Search.Text = 'Alone'
Assert ($ctx.List.Items.Count -eq 1 -and $ctx.Picked.Count -eq 2 -and $ctx.List.SelectedItems.Count -eq 1) 'a search that hides the ticks keeps them, and the selection stays'
Assert (@(Get-ChatPanelSelections -Ctx $ctx).Count -eq 2 -and $ctx.Buttons.Move.Enabled -and $ctx.Buttons.Push.Enabled) 'the actions and the buttons see the hidden ticks'
Assert ($ctx.Status.Text -eq '2 ticked (2 hidden by the filter)') "the status line counts the hidden ticks: $($ctx.Status.Text)"
$ctx.Search.Text = ''
Assert ((& $row 'Same').Checked -and (& $row 'Newer').Checked -and -not (& $row 'Alone').Checked -and $ctx.Status.Text -like 'Loaded*') "clearing the search shows the boxes again: $($ctx.Status.Text)"
(& $row 'Same').Checked = $false; (& $row 'Newer').Checked = $false
Assert ($ctx.Picked.Count -eq 0 -and @(Get-ChatPanelSelections -Ctx $ctx).Count -eq 1) 'nothing ticked: the actions use the selected rows'
(& $row 'Same').Checked = $true; $ctx.Search.Text = 'Newer'
& $press ([System.Windows.Forms.Keys]::Control -bor [System.Windows.Forms.Keys]::A)
Assert ($ctx.Picked.Count -eq 2 -and $ctx.Picked.ContainsKey('a') -and $ctx.Picked.ContainsKey('b')) 'Ctrl+A ticks every listed row and keeps the hidden ticks'
& $press ([System.Windows.Forms.Keys]::Escape)
Assert ($ctx.Picked.Count -eq 0 -and $ctx.List.SelectedItems.Count -eq 0 -and -not (@(Get-ChatPanelSelections -Ctx $ctx).Count)) 'Esc clears every tick and the selection'
$ctx.Search.Text = ''
& $press ([System.Windows.Forms.Keys]::Control -bor [System.Windows.Forms.Keys]::A)
Assert (@($ctx.List.Items | Where-Object { $_.Checked }).Count -eq 3 -and $ctx.Picked.Count -eq 3) 'Ctrl+A with no filter ticks all three'
$ck = Get-MainCacheKey -Harness 'claude' -Profile $prof
$entry = (Get-MainState).Cache[$ck]; $allChats = $entry.Chats
$entry.Chats = @($allChats | Where-Object { $_.ChatId -ne 'z' })
Update-ChatPanel -Ctx $ctx
Assert ($ctx.Picked.Count -eq 2 -and -not $ctx.Picked.ContainsKey('z')) 'a chat that no longer exists is dropped from the set'
$entry.Chats = $allChats
$ctx.PickedFor = 'claude|another'; Update-ChatPanel -Ctx $ctx
Assert ($ctx.Picked.Count -eq 0) 'the set belongs to one profile: another profile starts empty'
$ctx.List.SelectedItems.Clear(); $ctx.Search.Text = ''

# the To box next to Move: the other profiles, remembered; Move goes straight to the chosen one
$savedHarnesses = $script:Harnesses
$script:Harnesses = @($savedHarnesses[0], (New-FakeHarness 'codex' $true @()), (New-FakeHarness 'antigravity' $true @() -NoNew))
$script:Harnesses[0].Adapter['ImportNative'] = { }; $script:Harnesses[1].Adapter['ImportExternalClaude'] = { }
Update-ChatButtons -Ctx $ctx   # the tooltip is worked out from the adapters as they are now
Assert (@($ctx.TargetBox.Items) -join '|' -eq 'Claude / Work2|Codex / Default') "the To box lists the other profiles, not the panel's own: $(@($ctx.TargetBox.Items) -join '|')"
Assert ((Get-ChatTargetSelected -Ctx $ctx).Id -eq 'Work2') 'the first profile is chosen'
Assert ($ctx.Buttons.Move.Text -eq 'Move' -and $ctx.TargetBox.Left -ge $ctx.Buttons.Move.Right -and $ctx.Buttons.Push.Left -ge $ctx.TargetBox.Right) 'the box sits between Move and Push'
Assert ($ctx.TargetTip.GetToolTip($ctx.Buttons.Move) -like '*Claude / Work2*Native copy*') "Move's tooltip names the target: $($ctx.TargetTip.GetToolTip($ctx.Buttons.Move))"
$tdir2 = Join-Path ([IO.Path]::GetTempPath()) ('target-store-' + [guid]::NewGuid().ToString('N')); New-Item -ItemType Directory -Path $tdir2 | Out-Null
[IO.File]::WriteAllText((Join-Path $tdir2 'local_a.json'), '{"title":"Same","lastActivityAt":500}')
$script:StoreReads = 0
function Get-CodeSessionStore { param($Target) $script:StoreReads++; return (Get-Item -LiteralPath $tdir2) }
$lc = [pscustomobject]@{ ChatId = 'local_a'; Title = 'Same'; Activity = 1000 }
$ctx.TargetIndexFor = ''   # the list was drawn before, with no store to read: forget that read
Assert ((Get-ChatTargetCellText -Ctx $ctx -Chat $lc) -eq 'older' -and (Get-ChatTargetCellText -Ctx $ctx -Chat $lc) -eq 'older' -and $script:StoreReads -eq 1) "In target reads the target once, not per row: $script:StoreReads"
$ctx.TargetBox.SelectedIndex = 1
Assert ((Get-Setting 'Ui.ChatTarget.claude') -eq 'codex|Default' -and (Get-ChatTargetCellText -Ctx $ctx -Chat $lc) -eq '' -and $script:StoreReads -eq 1) 'a Codex target: the choice is remembered, In target stays empty, nothing is read'
Assert ($ctx.TargetTip.GetToolTip($ctx.Buttons.Move) -like '*Codex / Default*Codex''s own importer*') 'the tooltip follows the target'
$ctx.TargetBox.SelectedIndex = 0
Assert (@($ctx.List.Items | ForEach-Object { $_.SubItems[4].Text } | Select-Object -Unique) -join '' -eq '' -and $script:StoreReads -eq 2) 'back to Claude: the store is read again once, the column is empty for chats the target lacks'
$ctx.TargetIndex = @{ b = [pscustomobject]@{ At = 900; Title = 'Newer'; Previous = $null }; a = [pscustomobject]@{ At = 100; Title = 'Same'; Previous = $null } }
$ctx.TargetCheckedAt = [Environment]::TickCount
Update-ChatPanel -Ctx $ctx
Assert (@($ctx.List.Items | Where-Object { $_.Text -eq 'Newer' })[0].SubItems[4].Text -eq 'newer' -and @($ctx.List.Items | Where-Object { $_.Text -eq 'Same' })[0].SubItems[4].Text -eq 'older' -and $script:StoreReads -eq 2) 'the In target column shows newer / older per chat, and filtering redraws without reading'
Assert ($ctx.List.Items[0].SubItems.Count -eq 6 -and (@($ctx.List.Items | ForEach-Object { $_.SubItems[5].Text }) -join '') -eq '') 'Mirror is still the last column'
$ctx2 = New-HarnessChatPanel -Harness $script:Harnesses[0] -GetProfile { $prof }.GetNewClosure()
Set-Setting 'Ui.ChatTarget.claude' 'codex|Default'
Update-ChatPanel -Ctx $ctx2
Assert ((Get-ChatTargetSelected -Ctx $ctx2).Harness -eq 'codex') 'a new panel starts on the remembered target'
$ctx2.Panel.Dispose()
Set-Setting 'Ui.ChatTarget.claude' 'claude|Work2'
$script:Moved = @(); $script:Asked = @(); $script:Answer = 'Yes'
function Show-Message { param($Text, $Title, $Buttons, $Icon) $script:Asked += $Text; return $script:Answer }
function Invoke-HarnessTransfer { param($Chat, $SourceHarness, $Target, $BundleDir) if ($Chat.ChatId -eq 'z') { throw 'disk full' }; $script:Moved += ('{0}>{1}/{2}' -f $Chat.ChatId, $Target.Harness, $Target.Id); [pscustomobject]@{ Status = 'copied'; Prompt = $null } }
function Get-HarnessTransferMessage { param($Result, $Target) "Copied into $($Target.Name)." }
function Get-SyncErrorMessage { param($Message) $Message }
# Move starts a background job; here the job is replaced by the same work done in turn on this thread (the real job has its own test below)
function Start-ChatMoveJob {
    param($Ctx, $Chats, $Target, $Skipped)
    $script:JobTarget = $Target; $script:JobSkipped = $Skipped
    $script:MoveItems = @($Chats | ForEach-Object { @{ Title = [string]$_.Title; Result = (Invoke-ChatMoveOne -HarnessName $Ctx.Harness.Name -Target $Target -Chat $_) } })
    Show-ChatPanelResult -Ctx $Ctx -Result (Get-ChatBatchResult -Verb 'Moved' -Results $script:MoveItems -Skipped $Skipped -SkipReason 'their chat file is missing')
}
$ctx.TargetBox.SelectedIndex = 0
$mv = Invoke-ChatMoveToTarget -Ctx $ctx -Chats @($c1, $c2)
Assert (($script:Moved -join ',') -eq 'a>claude/Work2,b>claude/Work2' -and $mv -eq $true -and $script:JobTarget.Id -eq 'Work2' -and $script:MoveItems.Count -eq 2) "Move sends every chat to the box's target: $($script:Moved -join ',')"
Assert ($script:Asked.Count -eq 1 -and $script:Asked[0] -eq 'Move 2 chats to Claude / Work2?') "several chats ask once: $($script:Asked -join '|')"
$script:Moved = @(); $script:Asked = @()
$mv = Invoke-ChatMoveToTarget -Ctx $ctx -Chats @($c1)
Assert ($script:Asked.Count -eq 0 -and $script:Moved.Count -eq 1) 'one chat moves without a question'
$script:Moved = @(); $script:Answer = 'No'
Assert ((Invoke-ChatMoveToTarget -Ctx $ctx -Chats @($c1, $c2)) -eq $false -and $script:Moved.Count -eq 0) 'No leaves everything as it is'
$script:Answer = 'Yes'
$mv = Invoke-ChatMoveToTarget -Ctx $ctx -Chats @($c1, $c3)
Assert ($script:MoveItems[0].Result.Kind -eq 'message' -and $script:MoveItems[1].Result.Kind -eq 'error' -and $script:MoveItems[1].Result.Text -like '*disk full*') 'a failed chat is kept in its item, the others still move'
$script:FakeTargets = @($script:FakeTargets + [pscustomobject]@{ Harness = 'antigravity'; Id = 'Default'; Name = 'Default' })
Update-ChatTargetChoices -Ctx $ctx -Force
$ctx.TargetBox.SelectedIndex = 2
$script:Moved = @(); $script:Asked = @()
Assert ((Invoke-ChatMoveToTarget -Ctx $ctx -Chats @($c1, $c2)) -eq $false -and $script:Moved.Count -eq 0 -and $ctx.Status.Text -like '*one chat at a time*') 'a handoff of several chats is refused with the reason'
$ctx.TargetBox.SelectedIndex = 0
$ctx.List.Items | Where-Object { $_.Text -eq 'Same' } | ForEach-Object { $_.Selected = $true }
Invoke-ChatPanelAction -Ctx $ctx -Name 'Move'
Assert (($script:Moved -join ',') -eq 'a>claude/Work2' -and $ctx.Status.Text -eq 'Copied into Work2.') "the Move button moves the selected chat to the box's target and shows the answer: $($ctx.Status.Text)"
$ctx.List.SelectedItems.Clear(); $script:Moved = @()
$ctx.Search.Text = 'Same'
Assert ($ctx.List.Items.Count -eq 1) 'the search shows only Same, its project mate Newer is hidden'
$ctx.List.Items[0].Selected = $true
Invoke-ChatMoveWholeProject -Ctx $ctx
Assert (($script:Moved -join ',') -eq 'a>claude/Work2,b>claude/Work2') "Move whole project takes the chats the filter hides too: $($script:Moved -join ',')"
$ctx.Search.Text = ''; $ctx.List.SelectedItems.Clear()
# No to the question leaves the selection and the closed branches as they were
$script:Moved = @(); $script:Answer = 'No'; $ctx.Collapsed['b'] = $true
Update-ChatPanel -Ctx $ctx
@($ctx.List.Items | Where-Object { $_.Text -eq 'Same' })[0].Selected = $true
Invoke-ChatMoveWholeProject -Ctx $ctx
Assert ($script:Moved.Count -eq 0 -and @($ctx.List.SelectedItems).Count -eq 1 -and $ctx.List.SelectedItems[0].Text -eq 'Same' -and $ctx.Collapsed.Count -eq 1 -and $ctx.Collapsed['b']) 'Move whole project answered No: nothing moved, selection and closed branches unchanged'
$ctx.Collapsed.Remove('b'); $script:Answer = 'Yes'; $ctx.List.SelectedItems.Clear()
$script:FakeTargets = @($script:FakeTargets | Where-Object { $_.Harness -eq 'claude' -and $_.Id -eq 'Default' })
Update-ChatTargetChoices -Ctx $ctx -Force
$ctx.List.Items | Where-Object { $_.Text -eq 'Same' } | ForEach-Object { $_.Selected = $true }
Update-ChatButtons -Ctx $ctx
Assert (-not $ctx.Buttons.Move.Enabled -and $null -eq (Get-ChatTargetSelected -Ctx $ctx) -and $ctx.TargetTip.GetToolTip($ctx.Buttons.Move) -like 'No other profile*') 'no other profile: Move is off and says why'
Assert ((Invoke-ChatMoveToTarget -Ctx $ctx -Chats @($c1)) -eq $false -and $ctx.Status.Text -like '*To box*') 'Move with no target asks for one'
$ctx.List.SelectedItems.Clear()
$script:FakeTargets = @([pscustomobject]@{ Harness = 'claude'; Id = 'Default'; Name = 'Default' }, [pscustomobject]@{ Harness = 'claude'; Id = 'Work2'; Name = 'Work2' }, [pscustomobject]@{ Harness = 'codex'; Id = 'Default'; Name = 'Default' })
Update-ChatTargetChoices -Ctx $ctx -Force
# In target follows the target store between Loads: unchanged files are not read again, a rewritten file is
$ctx.TargetIndexFor = ''
Assert ((Get-ChatTargetCellText -Ctx $ctx -Chat $lc) -eq 'older') 'stale check: first read'
$firstIndex = $ctx.TargetIndex
$ctx.TargetCheckedAt = 0
Assert ((Get-ChatTargetCellText -Ctx $ctx -Chat $lc) -eq 'older' -and [object]::ReferenceEquals($firstIndex, $ctx.TargetIndex)) 'stale check: nothing changed, the index is kept'
[IO.File]::WriteAllText((Join-Path $tdir2 'local_a.json'), '{"title":"Same","lastActivityAt":5000}')
(Get-Item -LiteralPath (Join-Path $tdir2 'local_a.json')).LastWriteTimeUtc = [DateTime]::UtcNow.AddMinutes(5)
$ctx.TargetCheckedAt = [Environment]::TickCount
Assert ((Get-ChatTargetCellText -Ctx $ctx -Chat $lc) -eq 'older') 'stale check: within a second nothing is looked at'
$ctx.TargetCheckedAt = 0
Assert ((Get-ChatTargetCellText -Ctx $ctx -Chat $lc) -eq 'newer') 'stale check: the target file changed, so the column is read again'
Remove-Item Function:\Start-ChatMoveJob, Function:\Get-CodeSessionStore, Function:\Invoke-HarnessTransfer, Function:\Get-HarnessTransferMessage, Function:\Get-SyncErrorMessage, Function:\Show-Message; Remove-Item -LiteralPath $tdir2 -Recurse -Force
$script:Harnesses[0].Adapter.Remove('ImportNative'); $script:Harnesses = $savedHarnesses

# Push runs on a runspace of its own, so the window keeps drawing; the job registers its own harnesses first
$realPush = ${function:Invoke-ChatPush}
function Register-Harnesses { $script:Harnesses = @([pscustomobject]@{ Name = 'claude'; Runspace = [runspace]::DefaultRunspace.InstanceId }) }
function Invoke-ChatPush { param($Harness, $Profile, $Chat) if ($Chat.Title -eq 'Bad') { return @{ Kind = 'error'; Text = 'no key' } }; @{ Kind = 'message'; Text = ('{0}|{1}|{2}' -f $Chat.Title, $Harness.Runspace, [runspace]::DefaultRunspace.InstanceId) } }
$uiRunspace = [runspace]::DefaultRunspace.InstanceId
$pushChats = @([pscustomobject]@{ Title = 'One' }, [pscustomobject]@{ Title = 'Two' }, [pscustomobject]@{ Title = 'Bad' })
$job = Start-StorageJob -Script (Get-ChatPushJobScript) -Arguments @{ HarnessName = 'claude'; Profile = $prof; Chats = $pushChats } -Total 3
$sw = [Diagnostics.Stopwatch]::StartNew(); while (-not $job.Progress['Finished'] -and $sw.Elapsed.TotalSeconds -lt 30) { Start-Sleep -Milliseconds 50 }
Assert ($job.Progress['Finished'] -and -not $job.Progress['Error']) "push job finished without error: $($job.Progress['Error'])"
$pr = @($job.Progress['Result'])
Assert ($pr.Count -eq 3 -and $job.Progress['Done'] -eq 3) "one result per chat, Done counted: $($pr.Count) / $($job.Progress['Done'])"
$parts = ([string]$pr[0].Result.Text).Split('|')
Assert ($parts[0] -eq 'One' -and $parts[2] -ne [string]$uiRunspace) 'the push ran on another runspace than the window'
Assert ($parts[1] -eq $parts[2]) 'the harness the job used was registered inside the job, not copied from the window'
Assert ((Get-ChatPushProgressText -Progress @{ Done = 1; Total = 3; Current = 'Two' }) -eq 'Pushing 2 of 3: Two...') 'progress line'
Assert ((Get-ChatPushProgressText -Progress @{ Done = 3; Total = 3; Current = 'Bad' }) -eq 'Pushing 3 of 3: Bad...') 'progress line never counts past the total'
$ctx.Busy = $true
$done = Complete-ChatPushJob -Ctx $ctx -Job $job -Skipped 1
Assert ($done.Kind -eq 'warning' -and $done.Text -like 'Pushed 2 of 4 chat(s). 1 skipped*"Bad": no key*') "the end of the job sums it up: $($done.Text)"
Assert (-not $ctx.Busy -and $ctx.Status.Text -eq $done.Text -and $ctx.List.Items.Count -eq 3) 'the buttons are unlocked, the result is shown, the chats were read again'
Assert ($job.Runspace.RunspaceStateInfo.State -in 'Closed', 'Closing', 'Broken' -or $job.Runspace.RunspaceAvailability -eq 'None') "the job runspace is freed: $($job.Runspace.RunspaceStateInfo.State)"
Remove-Item Function:\Register-Harnesses
Set-Item -Path Function:\Invoke-ChatPush -Value $realPush

# Move runs the same way: its own runspace, its own harnesses, one result per chat, the target cache cleared at the end
$realMoveOne = ${function:Invoke-ChatMoveOne}
function Register-Harnesses { $script:Harnesses = @([pscustomobject]@{ Name = 'claude'; Runspace = [runspace]::DefaultRunspace.InstanceId }) }
function Invoke-ChatMoveOne { param($HarnessName, $Target, $Chat) if ($Chat.Title -eq 'Bad') { return @{ Kind = 'error'; Text = 'disk full' } }; @{ Kind = 'message'; Text = ('{0}|{1}|{2}|{3}' -f $Chat.Title, $Target.Id, $HarnessName, [runspace]::DefaultRunspace.InstanceId) } }
$moveTarget = [pscustomobject]@{ Harness = 'claude'; Id = 'Work2'; Name = 'Work2' }
$job = Start-StorageJob -Script (Get-ChatMoveJobScript) -Arguments @{ HarnessName = 'claude'; Target = $moveTarget; Chats = $pushChats } -Total 3
$sw = [Diagnostics.Stopwatch]::StartNew(); while (-not $job.Progress['Finished'] -and $sw.Elapsed.TotalSeconds -lt 30) { Start-Sleep -Milliseconds 50 }
Assert ($job.Progress['Finished'] -and -not $job.Progress['Error'] -and $job.Progress['Done'] -eq 3) "move job finished without error: $($job.Progress['Error'])"
$mr = @($job.Progress['Result'])
$parts = ([string]$mr[0].Result.Text).Split('|')
Assert ($mr.Count -eq 3 -and $parts[0] -eq 'One' -and $parts[1] -eq 'Work2' -and $parts[2] -eq 'claude' -and $parts[3] -ne [string]$uiRunspace) 'the move ran every chat on another runspace than the window'
Assert ((Get-ChatMoveProgressText -Progress @{ Done = 1; Total = 3; Current = 'Two' }) -eq 'Moving 2 of 3: Two...' -and (Get-ChatMoveProgressText -Progress @{ Done = 3; Total = 3; Current = 'Bad' }) -eq 'Moving 3 of 3: Bad...') 'progress line'
Assert ($ctx.Progress -and -not $ctx.Progress.Visible) 'the progress bar is hidden while no job runs'
Set-ChatJobProgress -Ctx $ctx -Progress @{ Done = 1; Total = 3 }
Assert ($ctx.Progress.Visible -and $ctx.Progress.Maximum -eq 3 -and $ctx.Progress.Value -eq 1) 'the bar shows chats done of the total while a job runs'
Set-ChatJobProgress -Ctx $ctx -Progress @{ Done = 9; Total = 3 }
Assert ($ctx.Progress.Value -eq 3) 'the bar never goes past the total'
$ctx.Busy = $true
$done = Complete-ChatMoveJob -Ctx $ctx -Job $job -Target $moveTarget -Skipped 1
Assert (-not $ctx.Progress.Visible) 'the bar is hidden when the move ends'
Assert ($done.Kind -eq 'warning' -and $done.Text -like 'Moved 2 of 4 chat(s). 1 skipped*"Bad": disk full*') "the end of the move sums it up: $($done.Text)"
Assert (-not $ctx.Busy -and $ctx.Status.Text -eq $done.Text -and $ctx.List.Items.Count -eq 3) 'the move unlocked the buttons, showed the result and read the chats again'
Remove-Item Function:\Register-Harnesses
Set-Item -Path Function:\Invoke-ChatMoveOne -Value $realMoveOne
# the end of a job runs in a timer tick: whatever fails in it, the buttons are free again and no exception reaches WinForms
$realClose = ${function:Close-StorageScan}
function Close-StorageScan { param($Scan) throw 'close failed' }
$fakeJob = [pscustomobject]@{ Progress = [hashtable]::Synchronized(@{ Result = @(); Error = $null }) }
$ctx.Busy = $true; $ctx.Progress.Visible = $true
$threw = $false; try { [void](Complete-ChatMoveJob -Ctx $ctx -Job $fakeJob -Target $moveTarget) } catch { $threw = $true }
Assert (-not $threw -and -not $ctx.Busy -and -not $ctx.Progress.Visible -and $ctx.Status.Text -like '*finishing it failed*close failed*') "a failure finishing a move is caught, shown in the status line, and the buttons are free: $($ctx.Status.Text)"
$ctx.Busy = $true; $ctx.Progress.Visible = $true
$threw = $false; try { [void](Complete-ChatPushJob -Ctx $ctx -Job $fakeJob) } catch { $threw = $true }
Assert (-not $threw -and -not $ctx.Busy -and -not $ctx.Progress.Visible -and $ctx.Status.Text -like '*finishing it failed*close failed*') 'the same for a push'
Set-Item -Path Function:\Close-StorageScan -Value $realClose
$gm = @($ctx.List.ContextMenuStrip.Items | Where-Object { $_.Text -eq 'Move whole project' })
Assert ($gm.Count -eq 1) 'the right-click menu has Move whole project'
$ctx.List.SelectedItems.Clear()
$ctx.Search.Text = 'alo'
Update-ChatPanel -Ctx $ctx
Assert ($ctx.List.Items.Count -eq 1 -and $ctx.List.Items[0].Text -eq 'Alone') 'the search box filters the loaded list'
$ctx.Search.Text = ''
$script:SyncOn = $false
Update-ChatPanel -Ctx $ctx -Load
Assert (@($ctx.List.Items | ForEach-Object { $_.SubItems[3].Text } | Select-Object -Unique) -join '' -eq 'Set up Drive sync') 'without sync every row says how to start'

# the handlers live on after New-HarnessChatPanel returned: a click reaches the right action with the right context
$script:Clicked = @()
function Invoke-ChatPanelAction { param($Ctx, $Name) $script:Clicked += $Name; $script:ClickCtx = $Ctx }
$click = { param($control) $control.GetType().GetMethod('OnClick', [Reflection.BindingFlags]'NonPublic,Instance').Invoke($control, @([EventArgs]::Empty)) }
foreach ($n in 'Continue', 'Move', 'Push', 'Pull', 'Choose') { & $click $ctx.Buttons[$n] }
& $click $ctx.Refresh
Assert (($script:Clicked -join ',') -eq 'Continue,Move,Push,Pull,Choose,Load') "button clicks: $($script:Clicked -join ',')"
Assert ([object]::ReferenceEquals($script:ClickCtx, $ctx)) 'the click handler holds the panel context'

# a harness that is not installed shows a note, not a list
$off = New-FakeHarness 'codex' $false @()
$note = New-HarnessMissingNote -Harness $off
Assert ($note -is [System.Windows.Forms.Control] -and $note.Text -like '*not installed*') 'missing harness note'

# ---- Convert-SwitcherToTabs -------------------------------------------------------------------------------------------------
function New-FakeSwitcherForm {
    $f = New-Object System.Windows.Forms.Form
    $f.Text = 'Claude Profile Switcher'
    $f.ClientSize = New-Object System.Drawing.Size(744, 481)
    $f.MinimumSize = New-Object System.Drawing.Size(700, 440)
    $lv = New-Object System.Windows.Forms.ListView; $lv.View = 'Details'; $lv.Location = '20,72'; $lv.Size = '704,318'; $lv.Anchor = 'Top,Left,Right,Bottom'
    $lv.Columns.Add('Profile', 200) | Out-Null
    $it = New-Object System.Windows.Forms.ListViewItem('Default'); $it.Tag = [pscustomobject]@{ Harness = 'claude'; Id = 'Default'; Name = 'Default' }; $lv.Items.Add($it) | Out-Null
    $b1 = New-Object System.Windows.Forms.Button; $b1.Text = 'Launch'; $b1.Location = '20,426'; $b1.Size = '116,34'; $b1.Anchor = 'Left,Bottom'
    $b2 = New-Object System.Windows.Forms.Button; $b2.Text = 'Delete'; $b2.Location = '616,426'; $b2.Size = '108,34'; $b2.Anchor = 'Right,Bottom'
    $l1 = New-Object System.Windows.Forms.Label; $l1.Text = 'Claude accounts'; $l1.Location = '20,16'; $l1.Size = '400,28'
    $l2 = New-Object System.Windows.Forms.Label; $l2.Text = 'status'; $l2.Location = '21,398'; $l2.Size = '500,18'; $l2.Anchor = 'Left,Right,Bottom'
    $l1.AutoSize = $false; $l2.AutoSize = $false   # a Label sizes itself to its text by default, which would hide anchor effects
    foreach ($c in $l1, $lv, $l2, $b1, $b2) { $f.Controls.Add($c) }
    return $f
}
function Get-FormSnapshot($f) { @($f.Controls | ForEach-Object { '{0}|{1}|{2}|{3}|{4}' -f $_.GetType().Name, $_.Text, $_.Location, $_.Size, $_.Anchor }) -join ';' }
# The distances of each control to the edges it is anchored to: what an anchored layout keeps when its container is resized.
function Get-MarginSnapshot($c, $w, $h) {
    @($c.Controls | ForEach-Object {
        $a = [string]$_.Anchor
        '{0}|{1}|{2}|{3}|{4}|{5}' -f $_.Text, $a, $(if ($a -match 'Left') { $_.Left } else { '-' }), $(if ($a -match 'Top') { $_.Top } else { '-' }),
            $(if ($a -match 'Right') { $w - $_.Right } else { '-' }), $(if ($a -match 'Bottom') { $h - $_.Bottom } else { '-' })
    }) -join ';'
}

$script:Harnesses = @((New-FakeHarness 'claude' $true @($c1)), (New-FakeHarness 'codex' $true @($c2)), (New-FakeHarness 'antigravity' $false @() -NoNew))
$form = New-FakeSwitcherForm
$before = Get-FormSnapshot $form
$beforeMargins = Get-MarginSnapshot $form $form.ClientSize.Width $form.ClientSize.Height
$beforeOrder = @($form.Controls | ForEach-Object { $_.GetType().Name + $_.Text }) -join ','
$origSize = $form.Size
[void]$form.Handle   # makes the tab pages take their real size; the form is never shown
$refreshed = $false
Convert-SwitcherToTabs -Form $form -RefreshClaude { $script:refreshedClaude = $true }
$tabs = @($form.Controls | Where-Object { $_ -is [System.Windows.Forms.TabControl] })
Assert ($tabs.Count -eq 1 -and $form.Controls.Count -eq 1) "the form holds only the TabControl, got $($form.Controls.Count) controls"
Assert ($tabs[0].TabPages.Count -eq 5 -and (@($tabs[0].TabPages | ForEach-Object { $_.Name }) -join ',') -eq 'claude,codex,antigravity,drive,storage') 'five tabs, Storage last'
Assert ($tabs[0].TabPages['storage'].Text -eq 'Storage' -and $tabs[0].TabPages['storage'].Controls.Count -eq 1) 'U1-2: the Storage tab holds its panel'
$stg = (Get-MainState).Storage
Assert ($stg -and $stg.ScanLabel.Text -like 'Not scanned yet*' -and -not $stg.Busy -and $null -eq $stg.Job) 'U1-2: Storage starts as Not scanned yet, nothing running'
$claudePage = $tabs[0].TabPages['claude']
$old = @($claudePage.Controls | Where-Object { $_ -is [System.Windows.Forms.Panel] -and $_.Name -eq 'switcherLegacy' })
Assert ($old.Count -eq 1) 'the old controls sit in one panel on the Claude tab'
Assert ($old[0].Controls.Count -eq 5) "all 5 old controls moved, got $($old[0].Controls.Count)"
Assert ((@($old[0].Controls | ForEach-Object { $_.GetType().Name + $_.Text }) -join ',') -eq $beforeOrder) "old controls keep their order: $(@($old[0].Controls | ForEach-Object { $_.GetType().Name + $_.Text }) -join ',') vs $beforeOrder"
# A tab page that was never shown keeps its default size; give it the size it has in a real window, as WinForms does on show.
$claudePage.Size = New-Object System.Drawing.Size(884, 680); $claudePage.PerformLayout()
Assert ($old[0].Width -eq 884 -and $old[0].Dock -eq 'Top') 'the legacy panel follows the width of the tab'
Assert ((Get-MarginSnapshot $old[0] $old[0].Width $old[0].Height) -eq $beforeMargins) "anchors and the distances to the anchored edges are unchanged`n$beforeMargins`n$(Get-MarginSnapshot $old[0] $old[0].Width $old[0].Height)"
Assert ($form.Size.Width -ge 900 -and $form.Size.Height -ge 720 -and $form.MinimumSize.Width -ge 820 -and $form.MinimumSize.Height -ge 620) "form grew: $($form.Size) / min $($form.MinimumSize)"
$oldList = @($old[0].Controls | Where-Object { $_ -is [System.Windows.Forms.ListView] })[0]
Assert ($old[0].Height -lt 481 -and $oldList.Height -eq (Get-ProfileListFit -List $oldList -MinRows 5) -and $old[0].Height -eq 481 - 318 + $oldList.Height) "the legacy panel shrinks to its profiles plus empty rows: panel $($old[0].Height), list $($oldList.Height)"
Assert ($form.Text -eq 'Profile Switcher') "window title is the shorter one, got '$($form.Text)'"
Assert ($null -ne (Get-MainState) -and (Get-MainState).Panels.ContainsKey('claude')) 'window state knows the Claude chat panel'

# a failure after the move puts everything back
function New-HarnessChatPanel { param($Harness, $GetProfile) throw 'boom' }
$form2 = New-FakeSwitcherForm
$before2 = Get-FormSnapshot $form2; $size2 = $form2.Size; $min2 = $form2.MinimumSize
$script:Logged = @()
$threw = $false
try { Convert-SwitcherToTabs -Form $form2 -RefreshClaude { } } catch { $threw = $true }
Assert (-not $threw) 'a failing conversion is logged, not thrown'
Assert ($form2.Controls.Count -eq 5 -and -not @($form2.Controls | Where-Object { $_ -is [System.Windows.Forms.TabControl] }).Count) "old controls back on the form, got $($form2.Controls.Count)"
Assert ((Get-FormSnapshot $form2) -eq $before2) 'restored controls keep position, size, anchor and order'
Assert ($form2.Size -eq $size2 -and $form2.MinimumSize -eq $min2) 'form size restored'
Assert ($form2.Text -eq 'Claude Profile Switcher') 'old title restored'
Assert ($script:Logged.Count -ge 1 -and ($script:Logged -join ' ') -like '*boom*') 'the failure is logged'

# ---- V4: nothing is read until a button is pressed ---------------------------------------------------------------------------
foreach ($f in 'Ui.MainChats', 'Ui.ChatTarget', 'Ui.ChatSelection', 'Ui.MainChatActions') { . (Join-Path $root "src\$f.ps1") }   # the earlier tests replaced some of their functions with fakes
$flag = { param($c) [bool][System.Windows.Forms.Control].GetMethod('GetState', [Reflection.BindingFlags]'NonPublic,Instance', $null, [Type[]]@([int]), $null).Invoke($c, @(2)) }
$counter = @{ Calls = (New-Object Collections.ArrayList) }
function New-CountingHarness($name, $profiles, $chatsById) {
    $ad = @{ Installed = $true; Detect = { [pscustomobject]@{ Installed = $true } }; GetProfiles = { $profiles }.GetNewClosure(); Launch = { param($p) }
             ListChats = { param($p) [void]$counter.Calls.Add("$name|$($p.Id)"); $chatsById[[string]$p.Id] }.GetNewClosure() }
    [pscustomobject]@{ Name = $name; Adapter = $ad }
}
$pr = { param($h, $id) [pscustomobject]@{ Harness = $h; Id = $id; Name = $id; Pid = $null; IsDefault = ($id -eq 'Default') } }
$v1 = [pscustomobject]@{ ChatId = 'a'; Title = 'Same'; Cwd = $root; Activity = 1000 }
$v2 = [pscustomobject]@{ ChatId = 'b'; Title = 'Newer'; Cwd = $root; Activity = 500 }
$v3 = [pscustomobject]@{ ChatId = 'w'; Title = 'Work chat'; Cwd = $root; Activity = 700 }
$script:Harnesses = @(
    (New-CountingHarness 'claude' @((& $pr 'claude' 'Default'), (& $pr 'claude' 'Work2')) @{ Default = @($v1, $v2); Work2 = @($v3) }),
    (New-CountingHarness 'codex' @((& $pr 'codex' 'Default')) @{ Default = @($v1) }),
    (New-FakeHarness 'antigravity' $false @() -NoNew))
$script:CatalogCalls = 0
function Get-SyncCatalog { param($Root, $Key) $script:CatalogCalls++; return $script:FakeCatalog }
$script:SyncOn = $true
$formV4 = New-FakeSwitcherForm
$lvV4 = @($formV4.Controls | Where-Object { $_ -is [System.Windows.Forms.ListView] })[0]
$it2 = New-Object System.Windows.Forms.ListViewItem('Work2'); $it2.Tag = (& $pr 'claude' 'Work2'); [void]$lvV4.Items.Add($it2)
$lvV4.Items[0].Tag = (& $pr 'claude' 'Default')
[void]$lvV4.Handle; $lvV4.Items[0].Selected = $true
Convert-SwitcherToTabs -Form $formV4 -RefreshClaude { }
$st = Get-MainState; $cp = $st.Panels['claude']
Assert ($counter.Calls.Count -eq 0 -and $script:CatalogCalls -eq 0) 'opening the window reads nothing'
function Start-StorageScan { $script:StorageScanCalls++; throw 'a scan must only start when Scan is pressed' }
foreach ($k in 'claude', 'codex', 'drive', 'storage', 'claude') { Update-MainTab -Key $k }
Assert ($counter.Calls.Count -eq 0 -and $script:CatalogCalls -eq 0 -and [int]$script:StorageScanCalls -eq 0) 'changing tabs reads nothing, and no storage scan starts'
Assert ($cp.List.Items.Count -eq 0 -and $cp.Status.Text -like '*not loaded*' -and (& $flag $cp.LoadButton)) 'before the first load: empty list, a note and the Load chats button'
Assert ($cp.LoadButton.Text -eq 'Load chats') 'the button says Load chats'
Update-ChatPanel -Ctx $cp -Load
Assert (($counter.Calls -join ',') -eq 'claude|Default' -and $script:CatalogCalls -eq 1) "Load reads the selected profile and the catalog once: $($counter.Calls -join ',') / $script:CatalogCalls"
Assert ($cp.List.Items.Count -eq 2 -and $cp.Status.Text -like 'Loaded *' -and -not (& $flag $cp.LoadButton)) 'after the load: the chats, a Loaded line, no button'
$lvV4.Items[0].Selected = $false; $lvV4.Items[1].Selected = $true
Update-ChatPanel -Ctx $cp
Assert ($counter.Calls.Count -eq 1 -and $cp.List.Items.Count -eq 0 -and (& $flag $cp.LoadButton)) 'another profile that was never loaded: nothing is read, the button is back'
Update-ChatPanel -Ctx $cp -Load
Assert (($counter.Calls -join ',') -eq 'claude|Default,claude|Work2' -and $cp.List.Items.Count -eq 1) 'Load of the second profile reads only that profile'
$lvV4.Items[1].Selected = $false; $lvV4.Items[0].Selected = $true
Update-ChatPanel -Ctx $cp
Assert ($counter.Calls.Count -eq 2 -and $cp.List.Items.Count -eq 2 -and $cp.Status.Text -like 'Loaded *') 'back to a loaded profile: shown from the cache, nothing is read'
Invoke-MainRefresh -Tab 'claude'
Assert ($counter.Calls.Count -eq 3 -and $counter.Calls[2] -eq 'claude|Default') 'Refresh on a harness tab reads only the selected profile'
Assert ($null -eq $st.LocalChats) 'the Drive tab has not read the local chats yet'
$before = $counter.Calls.Count
Update-MainTab -Key 'drive'
Assert ($counter.Calls.Count -eq $before -and $st.Drive.List.Items.Count -eq 0 -and $st.Drive.Status.Text -like '*Refresh*') 'the Drive tab asks for Refresh and reads nothing'
Invoke-MainRefresh -Tab 'drive'
Assert (($counter.Calls | Select-Object -Skip $before) -join ',' -eq 'claude|Default,claude|Work2,codex|Default') "Refresh on the Drive tab reads every installed profile: $(($counter.Calls | Select-Object -Skip $before) -join ',')"
Assert ($null -ne $st.LocalChats -and $st.Drive.List.Items.Count -gt 0) 'the Drive tab now lists the catalog'
$busyRan = $false
try { Use-ChatPanelBusy -Ctx $st.Drive -Block { $script:busyRan = $true }; $busyOk = $true } catch { $busyOk = $false }
Assert ($busyOk -and $script:busyRan -and -not $st.Drive.Busy) 'the Drive tab Refresh button can mark the tab busy: it has no chat buttons'
$after = $counter.Calls.Count
Update-MainTab -Key 'drive'; Update-MainTab -Key 'claude'
Assert ($counter.Calls.Count -eq $after) 'redrawing tabs after the Drive refresh reads nothing'
$formV4.Dispose()

# ---- V4: filter and sort (pure) ---------------------------------------------------------------------------------------------
$mk = {
    param($title, $sync, $folder, $act, [bool]$miss = $false)
    $c = [pscustomobject]@{ ChatId = $title; Title = $title; Cwd = $folder; Activity = $act }
    Get-ChatListRow -Chat $c -Status ([pscustomobject]@{ Sync = $sync; Row = [pscustomobject]@{ MachineName = 'M'; lastActivityAt = 1 }; FromMachine = 'M'; CwdMissing = $miss })
}
$now = [DateTimeOffset]::Now.ToUnixTimeMilliseconds()
$set = @(
    (& $mk 'Beta' 'Synced' 'D:\zeta' ($now - 1000)), (& $mk 'alpha' 'LocalNewer' 'D:\Mid' ($now - 5000)), (& $mk 'Gamma' 'DriveNewer' 'D:\alef' ($now - 90000000)),
    (& $mk 'Delta' 'Diverged' 'D:\Mid' ($now - 2000)), (& $mk 'Eps' 'NotOnDrive' 'D:\x' ($now - 3000)), (& $mk 'Zed' 'NotOnDrive' 'Q:\gone' ($now - 4000) $true))
$titles = { param($rows) (@($rows | ForEach-Object { $_.Title }) -join ',') }
Assert (@(Select-ChatListRows -Rows $set -Text '' -Show 'All').Count -eq 6) 'show All'
Assert ((& $titles (Select-ChatListRows -Rows $set -Text '' -Show 'NeedsAction')) -eq 'alpha,Gamma,Delta,Zed') 'show Needs action: local newer, drive newer, diverged, folder missing'
Assert ((& $titles (Select-ChatListRows -Rows $set -Text '' -Show 'NotOnDrive')) -eq 'Eps,Zed') 'show Not on Drive'
Assert ((& $titles (Select-ChatListRows -Rows $set -Text '' -Show 'OnDrive')) -eq 'Beta,alpha,Gamma,Delta') 'show On Drive'
Assert ((& $titles (Select-ChatListRows -Rows $set -Text '' -Show 'FolderMissing')) -eq 'Zed') 'show Folder missing'
Assert ((& $titles (Select-ChatListRows -Rows $set -Text 'mid' -Show 'NeedsAction')) -eq 'alpha,Delta') 'search and show combine'
Assert ((& $titles (Select-ChatListRows -Rows $set -Text '')) -eq 'Beta,alpha,Gamma,Delta,Eps,Zed') 'no Show argument means All'
Assert ((& $titles (Sort-ChatListRows -Rows $set -Column 'Title' -Descending $false)) -eq 'alpha,Beta,Delta,Eps,Gamma,Zed') 'sort by title, any case, ascending'
Assert ((& $titles (Sort-ChatListRows -Rows $set -Column 'Title' -Descending $true)) -eq 'Zed,Gamma,Eps,Delta,Beta,alpha') 'sort by title descending'
Assert ((& $titles (Sort-ChatListRows -Rows $set -Column 'Folder' -Descending $false)) -eq 'Gamma,Zed,alpha,Delta,Eps,Beta') 'sort by folder text, any case, ties keep their order'
Assert ((& $titles (Sort-ChatListRows -Rows $set -Column 'Last active' -Descending $true)) -eq 'Beta,Delta,Eps,Zed,alpha,Gamma') 'sort by last active as a number, newest first'
Assert ((& $titles (Sort-ChatListRows -Rows $set -Column 'Last active' -Descending $false)) -eq 'Gamma,alpha,Zed,Eps,Delta,Beta') 'sort by last active, oldest first'
Assert ((& $titles (Sort-ChatListRows -Rows $set -Column 'Drive' -Descending $false)) -eq 'Delta,Gamma,alpha,Eps,Zed,Beta') 'sort by Drive: needs the most attention first, ties keep their order'
Assert ((& $titles (Sort-ChatListRows -Rows $set -Column 'Drive' -Descending $true)) -eq 'Beta,Eps,Zed,alpha,Gamma,Delta') 'sort by Drive, reversed'
Assert ((Get-ChatColumnHeader -Name 'Title' -SortColumn 'Title' -Descending $false) -eq ('Title ' + [char]0x25B2)) 'header arrow up'
Assert ((Get-ChatColumnHeader -Name 'Title' -SortColumn 'Title' -Descending $true) -eq ('Title ' + [char]0x25BC)) 'header arrow down'
Assert ((Get-ChatColumnHeader -Name 'Folder' -SortColumn 'Title' -Descending $true) -eq 'Folder') 'other headers stay plain'

# Drive tab: search, harness and sort
$dv = @(
    [pscustomobject]@{ Title = 'Fix'; HarnessText = 'Claude'; From = 'Laptop'; Activity = 3000; Status = 'UpToDate' }, [pscustomobject]@{ Title = 'Notes'; HarnessText = 'Codex'; From = 'Desk'; Activity = 9000; Status = 'DriveNewer' },
    [pscustomobject]@{ Title = 'Plan'; HarnessText = 'Claude'; From = 'Desk'; Activity = 1000; Status = 'Diverged' }, [pscustomobject]@{ Title = 'Idea'; HarnessText = 'Antigravity'; From = 'Laptop'; Activity = 5000; Status = 'NotHere' })
Assert ((& $titles (Select-DriveViews -Views $dv -Text '' -Harness 'Claude')) -eq 'Fix,Plan') 'drive filter by harness'
Assert ((& $titles (Select-DriveViews -Views $dv -Text 'no' -Harness 'All')) -eq 'Notes') 'drive search by title'
Assert ((& $titles (Select-DriveViews -Views (Select-DriveViews -Views $dv -Text '' -Harness 'Claude') -Text 'p' -Harness 'All')) -eq 'Plan') 'drive search and harness combine'
Assert ((& $titles (Sort-DriveViews -Views $dv -Column 'From' -Descending $false)) -eq 'Notes,Plan,Fix,Idea') 'drive sort by From, ties keep their order'
Assert ((& $titles (Sort-DriveViews -Views $dv -Column 'Last active' -Descending $true)) -eq 'Notes,Idea,Fix,Plan') 'drive sort by last active, number'
Assert ((& $titles (Sort-DriveViews -Views $dv -Column 'On this machine' -Descending $false)) -eq 'Plan,Notes,Idea,Fix') 'drive sort by status: needs action first'
Assert ((& $titles (Sort-DriveViews -Views $dv -Column 'Harness' -Descending $false)) -eq 'Idea,Fix,Plan,Notes') 'drive sort by harness'
$combined = Select-DriveViews -Views (@($dv | Where-Object { $_.Status -in 'DriveNewer', 'Diverged' })) -Text '' -Harness 'Claude'
Assert ((& $titles $combined) -eq 'Plan') 'harness filter after Needs action'

# remembered choices
$script:Store.Remove('Ui.ChatView.claude'); $script:Store.Remove('Ui.DriveView')
$d = Get-MainViewSetting -Name 'Ui.ChatView.claude' -Kind 'chat'
Assert ($d.show -eq 'All' -and $d.sortColumn -eq 'Last active' -and $d.descending -eq $true) 'chat view default: all, last active, newest first'
$dd = Get-MainViewSetting -Name 'Ui.DriveView' -Kind 'drive'
Assert ($dd.show -eq 'All' -and $dd.harness -eq 'All' -and $dd.sortColumn -eq 'Last active' -and $dd.descending -eq $true) 'drive view default'
Set-MainViewSetting -Name 'Ui.ChatView.claude' -View @{ show = 'NeedsAction'; sortColumn = 'Drive'; descending = $false }
$script:Store['Ui.ChatView.claude'] = (ConvertTo-Json $script:Store['Ui.ChatView.claude'] | ConvertFrom-Json)   # settings.json hands back an object, not a hashtable
$r = Get-MainViewSetting -Name 'Ui.ChatView.claude' -Kind 'chat'
Assert ($r.show -eq 'NeedsAction' -and $r.sortColumn -eq 'Drive' -and $r.descending -eq $false) 'chat view read back'
$script:Store['Ui.ChatView.claude'] = [pscustomobject]@{ show = 'bogus'; sortColumn = 'nope'; descending = 'x' }
$r = Get-MainViewSetting -Name 'Ui.ChatView.claude' -Kind 'chat'
Assert ($r.show -eq 'All' -and $r.sortColumn -eq 'Last active' -and $r.descending -eq $true) 'a damaged stored view falls back to the default'
Set-MainViewSetting -Name 'Ui.ChatView.claude' -View @{ show = 'FolderMissing'; sortColumn = 'Title'; descending = $true }
$script:Harnesses = @((New-FakeHarness 'claude' $true @($c1, $c2, $c3)))
$cp2 = New-HarnessChatPanel -Harness $script:Harnesses[0] -GetProfile { $null }
Assert ($cp2.View.show -eq 'FolderMissing' -and $cp2.ShowBox.SelectedItem -eq 'Folder missing' -and $cp2.View.sortColumn -eq 'Title' -and $cp2.View.descending -eq $true) 'a new panel starts from the remembered choice'
Assert ($cp2.List.Columns[0].Text -eq ('Title ' + [char]0x25BC)) 'the remembered sort shows in the header'
Set-MainViewSetting -Name 'Ui.DriveView' -View @{ show = 'NeedsAction'; harness = 'Codex'; sortColumn = 'From'; descending = $false }
$dd = Get-MainViewSetting -Name 'Ui.DriveView' -Kind 'drive'
Assert ($dd.show -eq 'NeedsAction' -and $dd.harness -eq 'Codex' -and $dd.sortColumn -eq 'From') 'drive view stored and read back'

# ---- layout: every button, box and list lies inside its parent at any window size -----------------------------------------------
# Controls were put at absolute positions with a Right anchor inside panels that were still 200 px wide, so WinForms kept a
# negative distance to the right edge and pushed them out of the window once the panel grew.
function Invoke-DeepLayout($c) { $c.PerformLayout(); foreach ($k in $c.Controls) { Invoke-DeepLayout $k } }
function Get-OutOfBounds($c) {
    foreach ($k in $c.Controls) {
        if ($k -is [System.Windows.Forms.Button] -or $k -is [System.Windows.Forms.TextBox] -or $k -is [System.Windows.Forms.ComboBox] -or $k -is [System.Windows.Forms.ListView]) {
            $r = $c.ClientRectangle
            if ($k.Left -lt 0 -or $k.Top -lt 0 -or $k.Right -gt $r.Width -or $k.Bottom -gt $r.Height) { '{0} "{1}" {2} not inside {3} {4}' -f $k.GetType().Name, $k.Text, $k.Bounds, $c.GetType().Name, $r }
        }
        Get-OutOfBounds $k
    }
}
foreach ($size in @(@(820, 620), @(900, 820), @(1200, 900))) {
    $fl = New-FakeSwitcherForm
    [void]$fl.Handle
    Convert-SwitcherToTabs -Form $fl -RefreshClaude { }
    $stl = Get-MainState
    $fl.ClientSize = New-Object System.Drawing.Size($size[0], $size[1])
    $stl.Tabs.Size = $fl.ClientSize
    foreach ($pg in $stl.Tabs.TabPages) { $pg.Size = $stl.Tabs.DisplayRectangle.Size }
    Invoke-DeepLayout $fl
    $bad = @(Get-OutOfBounds $fl)
    Assert ($bad.Count -eq 0) "controls outside their parent at $($size -join 'x'):`n$($bad -join "`n")"
    # the buttons, the To box and the MCP bridge button of a chat panel never lie on top of each other
    $overlaps = @(foreach ($pn in $stl.Panels.Values) {
        if (-not $pn.ButtonBar) { continue }
        $kids = @($pn.ButtonBar.Controls | Where-Object { $_.Visible })
        for ($i = 0; $i -lt $kids.Count; $i++) { for ($j = $i + 1; $j -lt $kids.Count; $j++) { if ($kids[$i].Bounds.IntersectsWith($kids[$j].Bounds)) { '"{0}" over "{1}"' -f $kids[$i].Text, $kids[$j].Text } } }
    })
    Assert ($overlaps.Count -eq 0) "bar controls overlap at $($size -join 'x'): $($overlaps -join '; ')"
    $fl.Dispose()
}

# ---- hook budget and the old dialog is gone ---------------------------------------------------------------------------------
$main = [IO.File]::ReadAllText((Join-Path $root 'ClaudeSwitcher.ps1'))
$errs = $null; [void][Management.Automation.Language.Parser]::ParseInput($main, [ref]$null, [ref]$errs)
Assert (-not $errs.Count) 'ClaudeSwitcher.ps1 parses'
$code = 0; $inBlock = $false
foreach ($line in ($main -split "`r?`n")) {
    if ($line -match '^\s*# >>> harness-') { $inBlock = $true; continue }
    if ($line -match '^\s*# <<< harness-') { $inBlock = $false; continue }
    if ($inBlock -and $line.Trim() -and $line.Trim() -notmatch '^#') { $code++ }
}
Assert ($code -le 30) "hook code lines are $code, the budget is 30"
Assert ($main -match '# >>> harness-ui-main' -and $main -match '# <<< harness-ui-main') 'harness-ui-main block exists'
Assert ($main -notmatch 'Show-HarnessExportDialog') 'menu and tray no longer open the old dialog'
foreach ($f in Get-ChildItem (Join-Path $root 'src') -Filter '*.ps1') {
    Assert ([IO.File]::ReadAllText($f.FullName) -notmatch 'Show-HarnessExportDialog') "$($f.Name) still mentions the old dialog"
    Assert ((Get-Content $f.FullName | Measure-Object -Line).Lines -le 500) "$($f.Name) is over 500 lines"
}

Write-Output 'PASS: main window - tabs, chat rows and buttons, drive rows, profile panel, restore on failure, hook budget.'
