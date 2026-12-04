$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '_TestHelper.ps1')
$root = Split-Path $PSScriptRoot -Parent
. (Import-TestFunctions -Files @((Join-Path $root 'ClaudeSwitcher.ps1')) -Names @('Get-FirstValue', 'Get-SessionActivity', 'Get-SessionActivityAt', 'Read-ChatJson', 'Read-ChatHead', 'Get-CodeSessionRoot', 'Get-CodeSessions', 'Get-CodeSessionStore'))

# Read-ChatHead: the fast reader of a chat record's top level (a record is ~400 KB, ConvertFrom-Json on it took 25-110 ms, so a
# store of 500 chats froze the window for 12-19 s). It must answer what ConvertFrom-Json answers for the fields the list uses.
$tmp = New-TestTempDir
try {
    $uni = [string][char]0x00e9
    $json = '{"sessionId":"local_a1","title":"Caf\u00e9 \"quoted\" \\ slash\/","cwd":"C:\\work\\p","lastActivityAt":1700000000123,"turnOpenAt":1700000000200.5,' +
        '"previousTitles":["old one","old \"two\""],"spawnedFrom":{"sessionId":"local_parent","title":"inner title"},' +
        '"remoteMcpServersConfig":{"title":"NOT THE TITLE","servers":[{"title":"also not","text":"a } ] { [ \" , :"},[1,2,[3]],"x"]},' +
        '"flag":true,"off":false,"nothing":null,"emptyObj":{},"emptyArr":[],"title2":"after the big part"}'
    $f = Join-Path $tmp 'local_a1.json'
    [IO.File]::WriteAllText($f, $json, (New-Object Text.UTF8Encoding($false)))
    $ref = $json | ConvertFrom-Json
    $head = Read-ChatHead (Get-Item -LiteralPath $f)
    Assert ($head.title -ceq $ref.title -and $head.title -ceq "Caf$uni `"quoted`" \ slash/") "title decodes escapes like ConvertFrom-Json: $($head.title)"
    Assert ($head.cwd -ceq $ref.cwd -and $head.sessionId -ceq 'local_a1' -and $head.title2 -ceq 'after the big part') 'plain strings, also the ones after a big nested value'
    Assert ([double]$head.lastActivityAt -eq 1700000000123 -and $head.lastActivityAt -is [ValueType]) 'a number stays a number (Get-SessionActivity needs it)'
    Assert ([double]$head.turnOpenAt -eq 1700000000200.5) 'a fraction is kept'
    Assert ($head.flag -eq $true -and $head.off -eq $false -and $head.PSObject.Properties['nothing'] -and $null -eq $head.nothing) 'true, false, null'
    Assert ((@($head.previousTitles) -join '|') -ceq 'old one|old "two"' -and @($ref.previousTitles).Count -eq 2) 'previousTitles are the strings of the array'
    Assert ($head.spawnedFrom.sessionId -ceq 'local_parent') 'spawnedFrom keeps its own scalars'
    Assert (-not $head.PSObject.Properties['remoteMcpServersConfig'] -and -not $head.PSObject.Properties['emptyObj'] -and -not $head.PSObject.Properties['emptyArr']) 'nested values other than the two named are left out'
    Assert ((Get-FirstValue $head 'title', 'name') -ceq (Get-FirstValue $ref 'title', 'name') -and (Get-SessionActivity $head (Get-Item -LiteralPath $f)) -eq 1700000000123) 'the callers read it like the full object'

    # cached per file: the same object again; a changed file is read again
    $again = Read-ChatHead (Get-Item -LiteralPath $f)
    Assert ([object]::ReferenceEquals($head, $again)) 'the same file, unchanged, is not read again'
    [IO.File]::WriteAllText($f, '{"title":"New title","lastActivityAt":5}', (New-Object Text.UTF8Encoding($false)))
    (Get-Item -LiteralPath $f).LastWriteTimeUtc = [datetime]::UtcNow.AddMinutes(-3)
    $changed = Read-ChatHead (Get-Item -LiteralPath $f)
    Assert ($changed.title -ceq 'New title') 'a changed file is read again'

    # a BOM, whitespace, and text that is not a JSON object
    [IO.File]::WriteAllBytes((Join-Path $tmp 'bom.json'), [byte[]](0xEF, 0xBB, 0xBF) + [Text.Encoding]::UTF8.GetBytes(" {`r`n `"title`" : `"With BOM`" }`r`n"))
    Assert ((Read-ChatHead (Get-Item -LiteralPath (Join-Path $tmp 'bom.json'))).title -ceq 'With BOM') 'a BOM and whitespace are fine'
    foreach ($bad in '', 'not json', '[1,2]', '{"title":"cut off', '{"title":"x",}', '{"a":1 "b":2}') {
        [IO.File]::WriteAllText((Join-Path $tmp 'bad.json'), $bad)
        Assert ($null -eq (Read-ChatHead (Get-Item -LiteralPath (Join-Path $tmp 'bad.json')))) "not a JSON object gives `$null: '$bad'"
        (Get-Item -LiteralPath (Join-Path $tmp 'bad.json')).LastWriteTimeUtc = [datetime]::UtcNow.AddSeconds(-(Get-Random -Maximum 1000))
    }
    Assert ($null -eq (Read-ChatHead ([IO.FileInfo](Join-Path $tmp 'missing.json')))) 'a missing file gives $null'

    # a record Claude Desktop holds open for writing is still read
    $fo = Join-Path $tmp 'open.json'
    [IO.File]::WriteAllText($fo, '{"title":"Held open","lastActivityAt":42}')
    $writer = New-Object IO.FileStream($fo, [IO.FileMode]::Open, [IO.FileAccess]::Write, [IO.FileShare]::ReadWrite)
    try {
        $held = Read-ChatHead (Get-Item -LiteralPath $fo)
        Assert ($held -and $held.title -ceq 'Held open' -and $held.lastActivityAt -eq 42) 'a record open for write by another process is read'
    } finally { $writer.Dispose() }

    # a long top-level string is kept as its first 4 KB only
    $fl = Join-Path $tmp 'long.json'
    [IO.File]::WriteAllText($fl, '{"title":"Short","log":"' + ('x' * 100000) + '","cwd":"C:\\after"}')
    $long = Read-ChatHead (Get-Item -LiteralPath $fl)
    Assert ($long.log.Length -eq 4096 -and $long.title -ceq 'Short' -and $long.cwd -ceq 'C:\after') 'a long string is cut, the fields after it are intact'

    # a ~400 KB record with the same key names nested, escapes and surrogate pairs: the fields the app reads equal ConvertFrom-Json's
    $nested = (1..1500 | ForEach-Object { '{"title":"nested ' + $_ + '","cwd":"N:\\x","account":"nested-acct","org":"nested-org","sessionId":"nested","cliSessionId":"nested","lastActivityAt":1,"turnOpenAt":2,"lastTurnEdgeAt":3,"spawnedFrom":{"sessionId":"nested"},"previousTitles":["nested"],"text":"q\"\\\u00e9\ud83d\ude00 ] } ["}' }) -join ','
    $big = '{"remote":{"items":[' + $nested + ']},"title":"Top \ud83d\ude00 \u00e9 \"t\"","cwd":"C:\\top","account":"acct-top","org":"org-top","sessionId":"local_big","cliSessionId":"cli-top","lastActivityAt":1700000000999,"turnOpenAt":1700000001000,"lastTurnEdgeAt":1700000000500,' +
        '"spawnedFrom":{"sessionId":"local_parent","extra":{"title":"deep"}},"previousTitles":["a","b \u00e9 \ud83d\ude00"],"tail":[' + $nested + ']}'
    Assert ($big.Length -gt 380000) "the synthetic record is ~400 KB: $($big.Length)"
    $fb = Join-Path $tmp 'big.json'
    [IO.File]::WriteAllText($fb, $big, (New-Object Text.UTF8Encoding($false)))
    $a = Read-ChatHead (Get-Item -LiteralPath $fb); $z = Get-Content -LiteralPath $fb -Raw -Encoding UTF8 | ConvertFrom-Json
    foreach ($k in 'title', 'cwd', 'account', 'org', 'sessionId', 'cliSessionId') { Assert ($a.$k -ceq $z.$k) "big record: $k equal ($($a.$k))" }
    foreach ($k in 'lastActivityAt', 'turnOpenAt', 'lastTurnEdgeAt') { Assert ([double]$a.$k -eq [double]$z.$k) "big record: $k equal" }
    Assert ($a.spawnedFrom.sessionId -ceq $z.spawnedFrom.sessionId -and (@($a.previousTitles) -join '|') -ceq (@($z.previousTitles) -join '|')) 'big record: spawnedFrom and previousTitles equal'

    # Get-CodeSessions lists what it always listed
    $store = Join-Path $tmp 'p\claude-code-sessions\acct\org'
    New-Item -ItemType Directory -Path $store -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $store 'local_one.json'), $json)
    [IO.File]::WriteAllText((Join-Path $store 'local_two.json'), '{"name":"Second","workingDirectory":"D:\\a\\scratch-workspaces\\x","forkedFromSessionId":"local_one","lastActivityAt":9}')
    [IO.File]::WriteAllText((Join-Path $store 'local_three.json'), 'broken')
    $script:ClaudeApp = [pscustomobject]@{ Kind = 'Zip'; DefaultProfilePath = 'C:\none' }
    $p = [pscustomobject]@{ Id = 'X'; Name = 'X'; Path = (Join-Path $tmp 'p'); IsDefault = $false; Harness = 'claude' }
    $list = @(Get-CodeSessions -Source $p)
    $one = $list | Where-Object { $_.Id -eq 'local_one' }; $two = $list | Where-Object { $_.Id -eq 'local_two' }; $three = $list | Where-Object { $_.Id -eq 'local_three' }
    Assert ($list.Count -eq 3) "three chats are listed: $($list.Count)"
    Assert ($one.Title -ceq "Caf$uni `"quoted`" \ slash/" -and $one.Folder -eq 'p' -and $one.SpawnedFrom -eq 'local_parent' -and $one.Activity -eq 1700000000123) 'chat one: title, folder, spawnedFrom, activity'
    Assert ($two.Title -ceq 'Second' -and $two.Folder -eq '(no folder)' -and $two.Parent -eq 'local_one' -and $two.Activity -eq 9) 'chat two: name, scratch folder, parent, activity'
    Assert ($three.Title -ceq 'Chat three' -and $three.Activity -gt 1e12) 'a broken record is listed with its file time and a made-up title'
    Assert ((Get-SessionActivityAt (Join-Path $store 'local_two.json')) -eq 9) 'Get-SessionActivityAt answers from the head too'
    Write-Host 'ChatHead: ok'
} finally { Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue }
