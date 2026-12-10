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
} finally { Remove-TestTempDir $tmp }

return [ordered]@{ record = $record; copies = $copies; parents = $parents; join = [ordered]@{ session = $new; inputs = $inputs; lines = $joined; problems = $problems }; merged = $merged; rebuilt = $rebuilt }
