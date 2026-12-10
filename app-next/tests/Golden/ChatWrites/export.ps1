# Chat writes: copy a record into another store, set a parent, join transcripts and make the merged record, as the PowerShell
# app does them. Everything is in a temp folder; no profile is touched. ASCII only.
. (Join-Path $RepoRoot 'tests\_TestHelper.ps1')
$files = @((Join-Path $RepoRoot 'ClaudeSwitcher.ps1'), (Join-Path $RepoRoot 'src\Harness.ChatOps.ps1'), (Join-Path $RepoRoot 'src\Harness.ChatMerge.ps1'))
. (Import-TestFunctions -Files $files -Names @('Read-ChatHead', 'Get-SessionActivity', 'Get-SessionActivityAt', 'Test-TitleNeedsSync', 'Set-JsonTopLevelString',
    'Remove-JsonTopLevelKeys', 'Copy-CodeSession', 'Get-JsonTopLevelValueSpan', 'Set-ChatParentText', 'New-ChatMergedRecord', 'Get-ChatJsonParser',
    'Get-ChatLineTools', 'Read-ChatMessages', 'Join-ChatTranscripts', 'Test-ChatTranscript'))
$utf8 = New-Object Text.UTF8Encoding($false)
function Write-FileSafe { param([string]$Path, [string]$Text, [string]$Op, $Txn) [IO.File]::WriteAllText($Path, $Text, $utf8) }

$tmp = New-TestTempDir
try {
    $src = 'aaaaaaaa-0000-0000-0000-000000000001'; $srcOrg = 'bbbbbbbb-0000-0000-0000-000000000001'
    $dst = 'aaaaaaaa-0000-0000-0000-000000000002'; $dstOrg = 'bbbbbbbb-0000-0000-0000-000000000002'
    $from = Join-Path $tmp "from\$src\$srcOrg"; $to = Join-Path $tmp "to\$dst\$dstOrg"
    New-Item -ItemType Directory -Path $from, $to -Force | Out-Null
    $d = [string][char]0x110 + [char]0x1EC1
    $record = '{"sessionId":"local_one","cliSessionId":"11111111-1111-1111-1111-111111111111","title":"' + $d + ' an <1>","cwd":"D:\\p\\' + $src + '","accountId":"' + $src +
        '","orgId":"' + $srcOrg + '","turnOpenAt":5,"mcp":{"title":"nested","list":[1,"a"]},"lastActivityAt":1000,"previousTitles":["old"], "crashCutAgents":["x"]}'
    $copies = @(foreach ($case in 'new', 'older', 'renamed', 'kept') {
        $target = Join-Path $to 'local_one.json'
        if (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target }
        $before = $null
        if ($case -eq 'older') { $before = '{"title":"x","lastActivityAt":1}' }
        if ($case -eq 'renamed') { $before = '{"title":"theirs","lastActivityAt":2000}' }
        if ($case -eq 'kept') { $before = '{"title":"mine","lastActivityAt":2000,"previousTitles":["' + $d + ' an <1>"]}' }
        if ($before) { [IO.File]::WriteAllText($target, $before, $utf8) }
        [IO.File]::WriteAllText((Join-Path $from 'local_one.json'), $record, $utf8)
        $session = [pscustomobject]@{ File = (Get-Item -LiteralPath (Join-Path $from 'local_one.json')); Account = $src; Org = $srcOrg; Activity = [double]1000 }
        $result = Copy-CodeSession -Session $session -Store (Get-Item -LiteralPath $to)
        [ordered]@{ case = $case; before = $before; result = $result; after = [IO.File]::ReadAllText($target) }
    })

    $link = '"spawnedFrom":{"sessionId":"local_old","sideSession":true,"userFork":true,"title":"Old"},'
    $parents = @(foreach ($json in @('{}', '{"a":1}', ('{' + $link + '"a":1}'), '{"forkedFromSessionId":"local_f","a":1}', '{"spawnedFrom":null,"a":1}')) {
        foreach ($p in '', 'local_p') {
            [ordered]@{ json = $json; parent = $p; title = "$d <p>"; text = (Set-ChatParentText -Json $json -ParentId $p -ParentTitle "$d <p>") }
        }
    })

    $s1 = '22222222-2222-2222-2222-222222222222'; $s2 = '33333333-3333-3333-3333-333333333333'; $new = '44444444-4444-4444-4444-444444444444'
    function Line($parent, $uuid, $session, $content) { '{"parentUuid":' + $parent + ',"uuid":"' + $uuid + '","type":"user","sessionId":"' + $session + '","message":{"role":"user","content":' + $content + '}}' }
    $first = @(
        (Line 'null' 'a' $s1 '"gone"'), '{"parentUuid":"a","uuid":"cut","type":"system","subtype":"compact_boundary","sessionId":"x"}',
        (Line '"cut"' 'b' $s1 ('"' + $d + '"')), (Line '"b"' 'c' $s1 '[{"type":"tool_use","id":"t1"}]'), (Line '"c"' 'd' $s1 '[{"type":"tool_result","tool_use_id":"t1"}]'),
        (Line '"d"' 'e' $s1 '[{"type":"tool_use","id":"unanswered"}]'), '{"type":"summary"}', 'not json')
    $second = @((Line 'null' 'b' $s2 '"shared"'), (Line '"missing"' 'f' $s2 '"x"'), (Line '"f"' 'g' $s2 '"y"'))
    $inputs = @(, $first) + @(, $second)
    $i = 0; $chats = @(foreach ($c in $inputs) { $i++; $path = Join-Path $tmp "$i.jsonl"; [IO.File]::WriteAllLines($path, [string[]]$c, $utf8); , @(Read-ChatMessages -Path $path) })
    $joined = @(Join-ChatTranscripts -Chats $chats -SessionId $new)
    $problems = @(Test-ChatTranscript -Lines $joined -SessionId $new)

    $merged = New-ChatMergedRecord -Json $record -ChatId 'local_new' -SessionId $new -Title "$d (merged)" -LastActivityAt 1234
    # a rebuilt record (Repair-ClaudeMissingChats): its own folder and creation time, the template's folder keys dropped
    $template = '{"sessionId":"local_one","cliSessionId":"x","title":"t","cwd":"C:\\old","createdAt":5,"gitAnchors":{"a":1},"folderPlace":"p","model":"m"}'
    $drop = 'gitAnchors', 'folderPlace', 'shellFolders', 'writtenBranches', 'workedBranches', 'sessionPermissionUpdates', 'alwaysAllowedReasons'
    $rebuilt = [ordered]@{ template = $template; dropped = (New-ChatMergedRecord -Json $template -ChatId 'local_new' -SessionId $new -Title "$d <t>" -Cwd "D:\$d 'x'" -CreatedAt 77 -LastActivityAt 1234 -DropKeys $drop)
        same = (New-ChatMergedRecord -Json $template -ChatId 'local_new' -SessionId $new -Title 't' -Cwd 'C:\old' -LastActivityAt 1234) }

    # ---- the archive step (Invoke-ChatArchive) and "merge into the newer" (Get-ChatMergePlan) ----
    Add-Type -AssemblyName System.Windows.Forms, System.Drawing
    foreach ($f in 'Harness.SafeWrite', 'Harness.Core', 'Harness.Sqlite', 'Harness.Claude', 'Harness.Codex.Chats', 'Harness.Sync.Crypto', 'Harness.Sync.Config', 'Harness.Sync.Store', 'Storage.Scan', 'Storage.Inventory', 'Storage.Inventory.Antigravity',
        'Storage.DriveArchive', 'Storage.Guard', 'Storage.Archive', 'Storage.Harness', 'Harness.ChatOps', 'Ui.ChatTree') { . (Join-Path $RepoRoot "src\$f.ps1") }
    . (Import-TestFunctions -Files $files[0] -Names @('Get-FirstValue', 'Read-ChatJson'))
    $script:SwitcherHome = Join-Path $tmp 'switcher'
    $proj = Join-Path $tmp 'claude\projects'
    $s1 = Join-Path $tmp 'p1\claude-code-sessions'; $s2 = Join-Path $tmp 'p2\claude-code-sessions'
    $chats = @(
        [ordered]@{ profile = 'p1'; name = 'old'; activity = 1000; parent = $null }, [ordered]@{ profile = 'p1'; name = 'new'; activity = 2000; parent = $null },
        [ordered]@{ profile = 'p1'; name = 'kid'; activity = 1500; parent = 'old' }, [ordered]@{ profile = 'p1'; name = 'shared'; activity = 1200; parent = $null },
        [ordered]@{ profile = 'p2'; name = 'shared'; activity = 1200; parent = $null })
    $clis = @{ old = 'aaaaaaaa-0000-4000-8000-000000000001'; new = 'aaaaaaaa-0000-4000-8000-000000000002'; kid = 'aaaaaaaa-0000-4000-8000-000000000003'; shared = 'aaaaaaaa-0000-4000-8000-000000000004' }
    foreach ($c in $chats) {
        $root = $(if ($c.profile -eq 'p1') { $s1 } else { $s2 }); $cli = $clis[$c.name]
        $link = $(if ($c.parent) { ',"spawnedFrom":{"sessionId":"local_' + $c.parent + '"}' } else { '' })
        foreach ($pair in @(@((Join-Path $root "acct\org\local_$($c.name).json"), ('{"sessionId":"local_' + $c.name + '","cliSessionId":"' + $cli + '","title":"' + $c.name + '","cwd":"C:\\w","lastActivityAt":' + $c.activity + $link + '}')),
                @((Join-Path $proj "w\$cli.jsonl"), ('{"type":"user","sessionId":"' + $cli + '"}' + "`n")))) {
            New-Item -ItemType Directory -Path (Split-Path $pair[0]) -Force | Out-Null
            [IO.File]::WriteAllText($pair[0], $pair[1], $utf8)
        }
    }
    $roots = @{ ClaudeProjects = $proj; CodexHomes = @(); AgyDirs = @(); ClaudeProfiles = @(
        @{ Id = 'p1'; Name = 'p1'; SessionRoot = $s1; DataDir = (Join-Path $tmp 'p1'); IsDefault = $true },
        @{ Id = 'p2'; Name = 'p2'; SessionRoot = $s2; DataDir = (Join-Path $tmp 'p2'); IsDefault = $false }) }
    $ids = @('local_old', 'local_shared', 'local_missing')
    $request = @{ Roots = $roots; Profile = @{ Id = 'p1'; Name = 'p1'; SessionRoot = $s1 }; ChatIds = $ids; Target = @{ Kind = 'local'; Path = (Join-Path $tmp 'archive'); PathMap = @{} }; MachineId = 'm'; Running = @{} }
    $archived = @(Invoke-ChatArchive -Request $request -LockProbe { param($p) $false })
    $archive = [ordered]@{ chats = $chats; clis = [ordered]@{ old = $clis.old; new = $clis.new; kid = $clis.kid; shared = $clis.shared }; ids = $ids
        rows = @(foreach ($r in $archived) { [ordered]@{ id = $r.ChatId; ok = [bool]$r.Ok } })
        records = @(Get-ChildItem -LiteralPath $s1 -Recurse -Filter '*.json' | ForEach-Object { $_.BaseName } | Sort-Object)
        transcripts = @(Get-ChildItem -LiteralPath $proj -Recurse -Filter '*.jsonl' | ForEach-Object { $_.BaseName } | Sort-Object) }

    $cases = @(
        @{ chosen = @('old', 'new'); chats = @(@('old', '', 1000), @('new', '', 2000), @('kid', 'old', 1500), @('other', 'new', 1)) },
        @{ chosen = @('a', 'k'); chats = @(@('top', '', 5), @('a', 'top', 10), @('b', 'a', 11), @('k', 'b', 20)) },
        @{ chosen = @('a', 'b', 'k'); chats = @(@('a', '', 10), @('b', 'a', 11), @('k', 'b', 20), @('c', 'b', 1)) },
        @{ chosen = @('x', 'y'); chats = @(@('x', 'y', 30), @('y', '', 20), @('z', 'y', 1)) })
    $newer = @(foreach ($case in $cases) {
        $rows = @(foreach ($c in $case.chats) { [pscustomobject]@{ Title = $c[0]; Chat = [pscustomobject]@{ ChatId = $c[0]; Title = $c[0]; SpawnedFrom = $c[1]; Parent = $null; Activity = $c[2]; Updated = [datetime]'2026-01-01' } } })
        $plan = Get-ChatMergePlan -Rows $rows -ChatIds $case.chosen
        [ordered]@{ chats = @(foreach ($c in $case.chats) { [ordered]@{ name = $c[0]; parent = $c[1]; activity = $c[2] } }); chosen = $case.chosen
            keep = [string]$plan.Keep.Chat.ChatId; older = @($plan.Older | ForEach-Object { [string]$_.Chat.ChatId })
            moves = @($plan.Moves | Sort-Object { $_.ChatId } | ForEach-Object { [ordered]@{ id = [string]$_.ChatId; parent = [string]$_.ParentId } }) }
    })
} finally { Remove-TestTempDir $tmp }

return [ordered]@{ record = $record; copies = $copies; parents = $parents; join = [ordered]@{ session = $new; inputs = $inputs; lines = $joined; problems = $problems }; merged = $merged; rebuilt = $rebuilt; archive = $archive; newer = $newer }
