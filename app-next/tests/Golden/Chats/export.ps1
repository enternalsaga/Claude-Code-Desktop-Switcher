# Chats read side: tree, statuses, path roots, time, working sessions, transcript facts and the missing-chat finder, as the
# PowerShell app answers them. Temp folders and made-up data only. ASCII only.
. (Join-Path $RepoRoot 'tests\_TestHelper.ps1')
. (Import-TestFunctions -Files @((Join-Path $RepoRoot 'ClaudeSwitcher.ps1')) -Names @('Get-FirstValue', 'Read-ChatHead', 'Get-CodeSessionRoot'))
foreach ($f in 'Harness.ChatMerge', 'Harness.ChatRebuild', 'Harness.ChatRebuild.Find', 'Ui.ChatStatus', 'Ui.ChatTree', 'Ui.ChatRestart') { . (Join-Path $RepoRoot "src\$f.ps1") }
$utf8 = New-Object Text.UTF8Encoding($false)

# ---- tree ----------------------------------------------------------------------------------------------------------------------
function New-Node($id, $spawned, $parent, $cwd) { [ordered]@{ chatId = $id; spawnedFrom = $spawned; parent = $parent; cwd = $cwd } }
$nodes = @(
    (New-Node 'p' $null $null 'D:\Proj'), (New-Node 'k1' 'p' $null 'D:\Proj'), (New-Node 'o' $null $null 'E:\Other\'), (New-Node 'g1' $null 'k1' 'D:\Proj'),
    (New-Node 'k2' 'p' 'o' 'D:\Else'), (New-Node 's' $null $null 'C:\x\scratch-workspaces\a'), (New-Node 's1' 's' $null 'C:\x\scratch-workspaces\a'),
    (New-Node 'late' $null $null 'd:\proj'), (New-Node 'c1' 'c2' $null $null), (New-Node 'c2' 'c1' $null $null), (New-Node 'self' 'self' $null $null), (New-Node 'orphan' 'gone' $null 'E:\Other'))
$rows = @($nodes | ForEach-Object { [pscustomobject]@{ Chat = [pscustomobject]@{ ChatId = $_.chatId; SpawnedFrom = $_.spawnedFrom; Parent = $_.parent }; Tooltip = $_.cwd } })
$trees = @(foreach ($closed in @(@(), @('p'), @('k1', 's'))) {
    $map = @{}; foreach ($c in $closed) { $map[$c] = $true }
    [ordered]@{ collapsed = @($closed); rows = @(Get-ChatTreeRows -Rows $rows -Collapsed $map | ForEach-Object { [ordered]@{ id = $_.Row.Chat.ChatId; depth = $_.Depth; hasChildren = $_.HasChildren; collapsed = $_.Collapsed; group = $_.Group } }) }
})
$sets = @(foreach ($id in 'p', 'k1', 'o', 's', 'late', 'c1', 'nobody') {
    [ordered]@{ id = $id; subtree = @(Get-ChatSubtreeIds -Rows $rows -ChatIds @($id) | Sort-Object); group = @(Get-ChatGroupIds -Rows $rows -ChatId $id | Sort-Object) }
})
$headers = @(foreach ($cwd in '', 'D:\Proj', 'E:\a b') { [ordered]@{ cwd = $cwd; text = (Get-ChatGroupHeader -Cwd $cwd -Count 3) } })
$tree = [ordered]@{ nodes = $nodes; trees = $trees; sets = $sets; headers = $headers }

# ---- project keys: the adapter's folder (cwd, originCwd, workingDirectory) as Get-ChatProjectFolder groups it ----------------
$records = @('{"cwd":"D:\\a\\proj"}', '{"cwd":"E:\\b\\proj"}', '{"cwd":" D:\\A\\Proj\\ "}', '{"originCwd":"F:\\only\\origin"}', '{"cwd":"","workingDirectory":"G:\\wd"}',
    '{"cwd":"C:\\x\\scratch-workspaces\\one"}', '{"cwd":"C:\\y\\Scratch-Workspaces\\two\\"}', '{"projectPath":"H:\\not\\used"}', '{}')
$projects = @(foreach ($r in $records) {
    $cwd = Get-FirstValue ($r | ConvertFrom-Json) 'cwd', 'originCwd', 'workingDirectory'
    [ordered]@{ record = $r; key = (Get-ChatProjectFolder ([pscustomobject]@{ Tooltip = $cwd })) }
})

# ---- statuses ------------------------------------------------------------------------------------------------------------------
$catalog = @([pscustomobject]@{ chatKey = 'claude:c1'; bundleId = 'b1'; MachineName = 'OTHER-PC' }, [pscustomobject]@{ chatKey = 'claude:c2'; bundleId = 'b2'; MachineName = 'PC-C' },
    [pscustomobject]@{ chatKey = 'claude:c1'; bundleId = 'second'; MachineName = 'PC-B' })
$statuses = @(foreach ($chatId in 'c1', 'c2', 'c9', 'C1') {
    foreach ($act in $null, 4000, 5000, 6000) {
        foreach ($entry in 'none', 'same', 'other-bundle', 'other-profile') {
            $state = @{}
            if ($entry -ne 'none') { $state['claude:c1'] = [pscustomobject]@{ lastBundleId = $(if ($entry -eq 'other-bundle') { 'old' } else { 'B1' }); profileId = $(if ($entry -eq 'other-profile') { 'Work' } else { 'default' }); localActivityAtSync = 5000 } }
            $chat = [pscustomobject]@{ ChatId = $chatId; Cwd = $null; Activity = $act; Profile = [pscustomobject]@{ Id = 'Default' } }
            $s = Get-HarnessChatSyncStatus -Chat $chat -Harness 'claude' -Catalog $catalog -State $state
            $local = $null
            if ($s.Row) { $local = Get-SyncCatalogRowStatus -Row $s.Row -State $state -LocalChatLookup { param($r) $chat } }
            $bundle = $null; $from = $null
            if ($s.Row) { $bundle = [string]$s.Row.bundleId; $from = [string]$s.FromMachine }
            [ordered]@{ chatId = $chatId; activity = $act; entry = $entry; sync = $s.Sync; bundleId = $bundle; from = $from; row = $local }
        }
    }
})

# ---- path roots ----------------------------------------------------------------------------------------------------------------
$rootCases = @(
    @{ cwds = @('H:\AI_Software\x\y', 'H:\AI_Software\z', 'D:\Work\a', 'D:\Work\b\c', 'H:\AI_Software'); existing = [ordered]@{} },
    @{ cwds = @('H:\AI_Software\sub\deep\x', 'H:\AI_Software\other'); existing = [ordered]@{ Deep = 'h:\ai_software\sub\deep' } },
    @{ cwds = @('D:\Work\a', 'E:\Work\b', 'F:\Work\c'); existing = [ordered]@{ Work_F = 'Z:\Other' } },
    @{ cwds = @('D:\My Proj (v2)!\a', 'E:\$$$\b', 'D:\abcdefghij_abcdefghij_abcdefghij_abcdefghij_tail\x', '\\srv\share\team\a', '\\srv\share\team\b\c'); existing = [ordered]@{} },
    @{ cwds = @('C:\Windows\System32', 'C:\Program Files\App', 'C:\Users\bob', 'C:\', 'relative\path', '', 'D:\ok\x', 'C:\Users\a\source\x', 'C:\Users\a\appdata\x', 'C:\Users\a\.config\k', 'D:\x\..\y', 'D:\Users\b\repos\app'); existing = [ordered]@{} })
$roots = @(foreach ($c in $rootCases) {
    $got = @(Get-SuggestedPathRoots -Cwds $c.cwds -ExistingRoots $c.existing | ForEach-Object { [ordered]@{ name = $_.Name; path = $_.Path } })
    [ordered]@{ cwds = @($c.cwds); existing = $c.existing; suggested = $got }
})

# ---- time (local wall clock on both sides) -------------------------------------------------------------------------------------
$now = [datetime]'2026-11-12T15:30:00'
$when = @(foreach ($t in '2026-11-12T10:42:00', '2026-11-12T00:05:00', '2026-11-11T23:59:00', '2026-11-10T08:00:00', '2026-11-06T08:00:00', '2026-11-05T08:00:00', '2026-12-25T08:00:00') {
    [ordered]@{ local = $t; now = '2026-11-12T15:30:00'; text = (Format-SyncWhen -UnixMs ([DateTimeOffset]::new([datetime]$t).ToUnixTimeMilliseconds()) -Now $now) }
})

# ---- transcripts -----------------------------------------------------------------------------------------------------------------
$transcripts = @(Get-ChildItem -LiteralPath (Join-Path $RepoRoot 'tests\fixtures\rebuild') -Filter '*.jsonl' | Sort-Object Name | ForEach-Object {
    $f = Get-ClaudeTranscriptFacts -Path $_.FullName
    [ordered]@{ file = $_.Name; cwd = $f.Cwd; createdAt = $f.CreatedAt; title = $f.Title; titleFound = $f.TitleFound }
})
$sentences = @(foreach ($text in '', "  `n`n Fix the   login. Then more", 'No stop here', 'Version 1.2 is out! Next', ('x' * 100), (('word ' * 30)), "`r`nsecond line?") {
    [ordered]@{ text = $text; sentence = (Get-RebuildSentence $text) }
})

# ---- working sessions and missing chats, on a temp layout --------------------------------------------------------------------------
$tmp = New-TestTempDir
try {
    $script:ClaudeApp = [pscustomobject]@{ Kind = 'Classic' }
    $now = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
    # name, folder, minutes old, edge and open as "ms before now" (null = no open turn)
    $records = @(
        @('work1', 'a\o', 1, 60000, 59995), @('work2', 'a\o', 2, 5000, 4997), @('idle', 'a\o', 3, 90000, $null), @('done', 'a\o', 4, 69996, 70000),
        @('crash', 'a\o', 1200, 72000000, 71999995), @('work1', 'b\o2', 30, 60000, 59995), @('both', 'a\o', 30, 60000, 59995), @('both', 'b\o2', 1, 1000, $null))
    $profileDir = Join-Path $tmp 'p'
    foreach ($r in $records) {
        $file = Join-Path $profileDir ('claude-code-sessions\' + $r[1] + '\local_' + $r[0] + '.json')
        New-Item -ItemType Directory -Path (Split-Path $file) -Force | Out-Null
        $open = 'null'; if ($null -ne $r[4]) { $open = [string][long]($now - $r[4]) }
        [IO.File]::WriteAllText($file, ('{"title":"T ' + $r[0] + '","originCwd":"C:\\work\\p","cliSessionId":"cli-' + $r[0] + '","lastTurnEdgeAt":' + [long]($now - $r[3]) + ',"turnOpenAt":' + $open + '}'), $utf8)
        [IO.File]::SetLastWriteTimeUtc($file, [datetime]::UtcNow.AddMinutes(-$r[2]))
    }
    $prof = [pscustomobject]@{ Path = $profileDir; IsDefault = $false }
    $working = @(foreach ($exclude in @(@(), @('local_work1'))) {
        [ordered]@{ exclude = @($exclude); found = @(Get-ClaudeWorkingSessions -Profile $prof -ExcludeIds $exclude | Sort-Object Id | ForEach-Object { [ordered]@{ id = $_.Id; title = $_.Title; cwd = $_.Cwd; cliSessionId = $_.CliSessionId } }) }
    })
    $sessions = [ordered]@{ records = @($records | ForEach-Object { [ordered]@{ name = $_[0]; folder = $_[1]; minutes = $_[2]; edge = $_[3]; open = $_[4] } }); cases = $working }

    # transcripts: id = guid ending in n; records list some of them
    $claudeHome = Join-Path $tmp 'claude'
    $ids = @(1..6 | ForEach-Object { '00000000-0000-4000-8000-00000000000' + $_ })
    $sources = @('claude-orphan.jsonl', 'claude-orphan-ai.jsonl', 'claude-orphan-user.jsonl', 'claude-orphan-empty.jsonl', 'claude-orphan-nocwd.jsonl', 'claude-orphan.jsonl')
    New-Item -ItemType Directory -Path (Join-Path $claudeHome 'projects\C--work') -Force | Out-Null
    for ($i = 0; $i -lt 6; $i++) {
        $file = Join-Path $claudeHome ('projects\C--work\' + $ids[$i] + '.jsonl')
        Copy-Item -LiteralPath (Join-Path $RepoRoot ('tests\fixtures\rebuild\' + $sources[$i])) -Destination $file
        [IO.File]::SetLastWriteTimeUtc($file, [datetime]::SpecifyKind([datetime]'2026-12-05T10:00:00', 'Utc').AddMinutes($i))
    }
    [IO.File]::WriteAllText((Join-Path $claudeHome 'projects\C--work\notes.jsonl'), '{}')
    $lists = @(
        @('own\a\o\local_1.json', ('{"cliSessionId":"' + $ids[0] + '"}')),
        @('own\a\o\local_2.json', ('{"cliSessionId":"' + $ids[1].ToUpperInvariant() + '","isArchived":true}')),
        @('other\a\o\local_3.json', ('{"cliSessionId":"' + $ids[2] + '"}')),
        @('other\a\o\local_4.json', ('{"cliSessionId":"x","priorCliSessionIds":["' + $ids[3] + '"]}')))
    foreach ($l in $lists) {
        $file = Join-Path $tmp $l[0]
        New-Item -ItemType Directory -Path (Split-Path $file) -Force | Out-Null
        [IO.File]::WriteAllText($file, $l[1], $utf8)
    }
    $mine = [pscustomobject]@{ Id = 'Default'; SessionRoot = (Join-Path $tmp 'own') }
    $both = @((Join-Path $tmp 'own'), (Join-Path $tmp 'other'))
    $missing = @(foreach ($elsewhere in $false, $true) {
        $items = @(Find-ClaudeMissingChats -Profile $mine -Roots $both -ClaudeHome $claudeHome -IncludeListedElsewhere:$elsewhere)
        [ordered]@{ includeListedElsewhere = $elsewhere; items = @($items | ForEach-Object { [ordered]@{ id = $_.Id; reason = $_.Reason; fixable = $_.Fixable; title = $_.Title; lastActivity = $_.LastActivity; path = $_.Path.Replace($tmp, '~') } }) }
    })
    $finder = [ordered]@{ sources = $sources; records = @($lists | ForEach-Object { [ordered]@{ file = $_[0]; text = $_[1] } }); cases = $missing }
} finally { Remove-TestTempDir $tmp }

return [ordered]@{ projects = $projects; tree = $tree; statuses = $statuses; roots = $roots; when = $when; transcripts = $transcripts; sentences = $sentences; working = $sessions; missing = $finder }
