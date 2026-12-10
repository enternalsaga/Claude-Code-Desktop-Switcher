# What src\Harness.Antigravity.*.ps1 gives, for tests\Core\Antigravity*Tests.cs. Fixtures are made in a temp folder; no real
# Antigravity data is read and no process is looked for.
. (Join-Path $RepoRoot 'src\Harness.Sqlite.ps1')
. (Join-Path $RepoRoot 'src\Harness.Antigravity.Chats.ps1')
. (Join-Path $RepoRoot 'src\Harness.Antigravity.Proto.ps1')

function New-PbVarint([uint64]$Value) {
    $out = New-Object Collections.Generic.List[byte]
    while ($Value -ge 0x80) { $out.Add([byte](($Value -band 0x7F) -bor 0x80)); $Value = $Value -shr 7 }
    $out.Add([byte]$Value); return , $out.ToArray()
}
function New-PbBytes([int]$Field, [byte[]]$Data) {
    $out = New-Object Collections.Generic.List[byte]
    $out.AddRange([byte[]](New-PbVarint ([uint64](($Field -shl 3) -bor 2)))); $out.AddRange([byte[]](New-PbVarint ([uint64]$Data.Length))); $out.AddRange($Data)
    return , $out.ToArray()
}
function New-PbText([int]$Field, [string]$Text) { return , (New-PbBytes $Field ([Text.Encoding]::UTF8.GetBytes($Text))) }
function New-PbNumber([int]$Field, [uint64]$Value) {
    $out = New-Object Collections.Generic.List[byte]
    $out.AddRange([byte[]](New-PbVarint ([uint64]($Field -shl 3)))); $out.AddRange([byte[]](New-PbVarint $Value)); return , $out.ToArray()
}
function Join-Pb([object[]]$Parts) { $o = New-Object Collections.Generic.List[byte]; foreach ($p in $Parts) { $o.AddRange([byte[]]$p) }; return , $o.ToArray() }
function ConvertTo-Hex([byte[]]$Bytes) { return (($Bytes | ForEach-Object { $_.ToString('x2') }) -join '') }
function New-FixtureDb([string]$Path, [string]$Sql) {
    Initialize-WinSqlite
    $h = [IntPtr]::Zero
    [void][HarnessWinSqlite]::sqlite3_open_v2((ConvertTo-SqliteUtf8 $Path), [ref]$h, 6, [IntPtr]::Zero)
    $rc = [HarnessWinSqlite]::sqlite3_exec($h, (ConvertTo-SqliteUtf8 $Sql), [IntPtr]::Zero, [IntPtr]::Zero, [IntPtr]::Zero)
    [void][HarnessWinSqlite]::sqlite3_close($h)
    if ($rc -ne 0) { throw "fixture sql failed ($rc)" }
}

$tmp = Join-Path ([IO.Path]::GetTempPath()) ('golden-agy-' + [guid]::NewGuid().ToString('N'))
try {
    New-Item -ItemType Directory -Path $tmp -Force | Out-Null

    # ---- protobuf: the text leaves, or null for bytes that are not a message
    $hello = 'hello ' + [char]0x65E5 + [char]0x672C
    $inner = Join-Pb @((New-PbText 1 'nested text'), (New-PbNumber 2 300))
    $messages = @(
        (Join-Pb @((New-PbNumber 1 150), (New-PbText 2 $hello), (New-PbBytes 3 $inner), (New-PbBytes 4 ([byte[]](1, 2, 3))))),
        ([byte[]](0x12, 0x40, 0x41)), ([byte[]](0x00)), ([byte[]](0x0B)),
        (Join-Pb @((New-PbText 1 "a`tb`r`nc"), (New-PbText 2 ('x' + [char]1)))),
        (Join-Pb @(([byte[]](0x09, 1, 2, 3, 4, 5, 6, 7, 8)), ([byte[]](0x15, 1, 2, 3, 4)), (New-PbText 3 'after fixed fields'))))
    $proto = @($messages | ForEach-Object {
        $leaves = ConvertFrom-AgyProtobuf -Bytes ([byte[]]$_)
        $out = $null
        if ($null -ne $leaves) { $out = @(@($leaves) | ForEach-Object { [ordered]@{ path = $_.Path; text = $_.Text } }) }
        [ordered]@{ hex = (ConvertTo-Hex $_); leaves = $out }
    })

    # ---- a conversation database as transcript entries
    $steps = @(
        @(14, (New-PbBytes 19 (New-PbText 2 '  Please add a footer '))),
        @(15, (New-PbBytes 20 (Join-Pb @((New-PbText 1 'Adding it now.'), (New-PbText 3 'private thinking'))))),
        @(9, (New-PbBytes 5 (New-PbBytes 4 (New-PbText 3 '{"toolSummary":"List the folder","toolAction":"ls"}')))),
        @(23, (New-PbBytes 30 (New-PbText 4 'checkpoint title'))),
        @(127, (New-PbBytes 143 (New-PbBytes 9 (New-PbText 3 '{"Path":"C:\\sub"}')))),
        @(21, (New-PbBytes 5 (New-PbBytes 4 (New-PbText 3 "not  json`n at all")))),
        @(555, (New-PbBytes 5 (New-PbBytes 4 (New-PbText 3 '{"Url":"https://example.com"}')))),
        @(8, (New-PbNumber 1 1)))
    $inserts = for ($i = 0; $i -lt $steps.Count; $i++) { "insert into steps values($i,$($steps[$i][0]),3,x'$(ConvertTo-Hex $steps[$i][1])')" }
    $dbSql = @('create table steps(idx integer, step_type integer, status integer, step_payload blob)') + @($inserts)
    $dbPath = Join-Path $tmp 'conv.db'
    New-FixtureDb $dbPath ($dbSql -join ';')
    $database = [ordered]@{ sql = @($dbSql); entries = @(ConvertFrom-AgyDb -Path $dbPath) }

    # ---- the shared transcript fixture, as XharnessParity reads it
    $skipped = 0
    $entries = @(ConvertFrom-AgyTranscriptJsonl -Path (Join-Path $RepoRoot 'tests\fixtures\xharness\agy-transcript.jsonl') -Skipped ([ref]$skipped))
    $transcript = [ordered]@{ entries = $entries; skipped = $skipped }

    $toolArgs = @('{"command":"ls","x":1}', '{"Other":"first string"}', '{"url":"u","commandLine":"c"}', '{"toolSummary":"","Path":"p"}', '{"n":1}', "not  json`n here") |
        ForEach-Object { [ordered]@{ json = $_; arg = (Get-AgyToolArg -Json $_) } }
    $userTexts = @('plain text', "<USER_REQUEST>`nFix it`n</USER_REQUEST>`n<ADDITIONAL_METADATA>line 3</ADDITIONAL_METADATA>",
        "before<ADDITIONAL_METADATA>`nx`n</ADDITIONAL_METADATA>after") | ForEach-Object { [ordered]@{ content = $_; text = (Get-AgyUserText -Content $_) } }
    $workspaces = @('["file:///h:/My%20Work/proj"]', '["file:///c:/a","file:///c:/b"]', '[]', 'not json', '["https://example.com"]', '"file:///d:/one"') |
        ForEach-Object { [ordered]@{ uris = $_; path = (Get-AgyFirstWorkspace $_) } }

    # ---- the chat list
    $data = Join-Path $tmp 'antigravity'
    New-Item -ItemType Directory -Path (Join-Path $data 'conversations'), (Join-Path $data 'brain\ccc'), (Join-Path $data 'brain\bbb'), (Join-Path $data 'brain\eee') -Force | Out-Null
    $files = @('aaa.db', 'ccc.db', 'bbb.pb', 'ddd.db', 'ddd.pb', 'eee.pb', 'notes.txt')
    $written = New-Object DateTime 2026, 11, 1, 0, 0, 0, ([DateTimeKind]::Utc)
    foreach ($f in $files) { $p = Join-Path $data "conversations\$f"; [IO.File]::WriteAllText($p, 'x'); (Get-Item $p).LastWriteTimeUtc = $written }
    $brain = [ordered]@{ 'ccc/task.md' = "`n# Plan the gallery`nbody"; 'bbb/implementation_plan.md' = "Old encrypted chat`nbody"; 'eee/z.md' = '# second'; 'eee/a.md' = "`n`n" }
    foreach ($name in $brain.Keys) { [IO.File]::WriteAllText((Join-Path $data ('brain\' + $name.Replace('/', '\'))), $brain[$name]) }
    $summarySql = @(
        'create table conversation_summaries(conversation_id text primary key, title text, preview text, step_count integer, last_modified_time text, workspace_uris text, status text, parent_conversation_id text, app_data_dir text)',
        'insert into conversation_summaries values(''aaa'',''First chat'',''pv'',5,''2026-11-11 07:08:46.2135894+00:00'',''["file:///h:/My%20Work/proj"]'',''IDLE'','''',''antigravity'')',
        'insert into conversation_summaries values(''ccc'','''',''Preview text only'',3,''2026-11-10 01:00:00'',''[]'',''IDLE'',''aaa'',''antigravity'')',
        'insert into conversation_summaries values(''zzz'',''Cloud only'','''',1,''2026-11-09 01:00:00+00:00'',''[]'',''IDLE'','''',''antigravity'')')
    New-FixtureDb (Join-Path $data 'conversation_summaries.db') ($summarySql -join ';')
    $profile = [pscustomobject]@{ Harness = 'antigravity'; Id = 'app'; Kind = 'app'; DataDir = $data }
    $list = @(Get-AntigravityChats -Profile $profile | ForEach-Object {
        [ordered]@{ chatId = $_.ChatId; title = $_.Title; cwd = $_.Cwd; activity = $_.Activity; parent = $_.Parent; format = $_.Format }
    })
    $chats = [ordered]@{ sql = $summarySql; files = $files; brain = $brain; written = '2026-11-01T00:00:00Z'; list = $list }
} finally {
    Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
}

return [ordered]@{ proto = $proto; database = $database; transcript = $transcript; toolArgs = @($toolArgs); userTexts = @($userTexts); workspaces = @($workspaces); chats = $chats }
