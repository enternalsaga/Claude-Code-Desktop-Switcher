# A small tree of all three harnesses, built in a temp folder, and what the PowerShell inventory says about it. The tree
# (files, SQL) is part of the golden, so the C# test builds the same one. No file of this computer is read.
. (Join-Path $RepoRoot 'tests\_TestHelper.ps1')
foreach ($m in 'Harness.Sqlite', 'Harness.Codex.Chats', 'Storage.Scan', 'Storage.Inventory', 'Storage.Inventory.Antigravity') { . (Join-Path $RepoRoot "src\$m.ps1") }

$c1 = 'aaaaaaaa-0000-4000-8000-000000000001'; $c2 = 'aaaaaaaa-0000-4000-8000-000000000002'; $c3 = 'aaaaaaaa-0000-4000-8000-000000000003'
$tA = '019a0000-0000-7000-8000-00000000000a'; $tB = '019a0000-0000-7000-8000-00000000000b'
$conv = '0b7e0000-0000-4000-8000-00000000c0de'

function Line($cli, $ts) { '{"type":"user","sessionId":"' + $cli + '","cwd":"C:\\work\\alpha","timestamp":"' + $ts + '","message":{"role":"user","content":"First   words\nof ' + $cli.Substring(30) + '"}}' }
function Local($cli, $title, $act) { '{"cliSessionId":"' + $cli + '","title":"' + $title + '","cwd":"C:\\work\\beta","createdAt":1762761600000,"lastActivityAt":' + $act + '}' }
$filler = '{"type":"assistant","message":{"content":"' + ('f' * 100000) + '"}}'

$files = [ordered]@{
    "claude\projects\C--a\$c1.jsonl" = (Line $c1 '2026-11-10T08:00:00.000Z') + "`n" + (Line $c1 '2026-11-10T09:30:00.000Z') + "`n"
    "claude\projects\C--a\$c1\subagents\agent-1.jsonl" = 'x' * 1000
    "claude\projects\C--a\$c2.jsonl" = (Line $c2 '2026-11-11T08:00:00.000Z') + "`n" + '{"type":"ai-title","aiTitle":"AI name"}' + "`n"
    "claude\projects\C--b\$c3.jsonl" = (Line $c3 '2026-11-12T08:00:00.000Z') + "`n" + '{"type":"custom-title","customTitle":"First"}' + "`n" + $filler + "`n" + $filler + "`n" + '{"type":"custom-title","customTitle":"Renamed"}' + "`n" + (Line $c3 '2026-11-12T11:45:00.000Z') + "`n"
    'p1\claude-code-sessions\acct1\org1\local_x1.json' = Local $c1 'Shared chat' 1762800000000
    'p2\claude-code-sessions\acct2\org2\local_y1.json' = Local $c1 'Shared chat, newer' 1762810000000
    'p1\claude-code-sessions\acct1\org1\local_x9.json' = '{"title":"No transcript","lastActivityAt":1762700000000}'
    'p1\Cache\blob.bin' = 'b' * 4000
    "codex\sessions\2026\11\14\rollout-2026-11-14T10-00-00-$tA.jsonl" = 'a' * 100
    "codex\archived_sessions\rollout-2026-11-01T10-00-00-$tB.jsonl.zst" = 'z' * 3000
    "agy\conversations\$conv.db" = 'd' * 4000
    "agy\conversations\$conv.db-wal" = 'w' * 800
    "agy\brain\$conv\notes\plan.md" = 'p' * 1200
}
$codexSql = "create table threads (id text primary key, cwd text, title text, name text, archived integer, created_at integer, updated_at integer, updated_at_ms integer, source text);" +
    "insert into threads values('$tA','\\?\C:\work\alpha','Codex active',null,0,1762700000,1762800000,1762800000123,'vscode');" +
    "insert into threads values('$tB','C:\work\beta','Old','Named',1,1762000000,1762100000,null,'{""subagent"":1}')"
$agySql = "create table conversation_summaries (conversation_id text, title text, preview text, last_modified_time text, workspace_uris text);" +
    "insert into conversation_summaries values('$conv','','Preview text',' 2026-11-13 07:08:46.2135894+00:00','[""file:///C:/work/My%20App""]')"

$tmp = Join-Path ([IO.Path]::GetTempPath()) ('golden-storage-' + [guid]::NewGuid().ToString('N'))
function Invoke-Sql($path, $sql) {
    Initialize-WinSqlite
    $h = [IntPtr]::Zero
    if ([HarnessWinSqlite]::sqlite3_open_v2((ConvertTo-SqliteUtf8 $path), [ref]$h, 6, [IntPtr]::Zero) -ne 0) { throw 'open' }
    $rc = [HarnessWinSqlite]::sqlite3_exec($h, (ConvertTo-SqliteUtf8 $sql), [IntPtr]::Zero, [IntPtr]::Zero, [IntPtr]::Zero)
    [void][HarnessWinSqlite]::sqlite3_close($h)
    if ($rc -ne 0) { throw "sql $rc" }
}
try {
    foreach ($rel in $files.Keys) {
        $p = Join-Path $tmp $rel
        [void][IO.Directory]::CreateDirectory((Split-Path $p))
        [IO.File]::WriteAllText($p, $files[$rel], (New-Object Text.UTF8Encoding($false)))
    }
    Invoke-Sql (Join-Path $tmp 'codex\state_5.sqlite') $codexSql
    Invoke-Sql (Join-Path $tmp 'agy\conversation_summaries.db') $agySql
    $stamp = [DateTime]::new(2026, 1, 1, 0, 0, 0, [DateTimeKind]::Utc)
    foreach ($f in Get-ChildItem -LiteralPath $tmp -Recurse -File) { $f.LastWriteTimeUtc = $stamp }

    $profiles = @(
        @{ Id = 'Default'; Name = 'Default'; SessionRoot = (Join-Path $tmp 'p1\claude-code-sessions'); DataDir = (Join-Path $tmp 'p1'); IsDefault = $true },
        @{ Id = 'Work'; Name = 'Work'; SessionRoot = (Join-Path $tmp 'p2\claude-code-sessions'); DataDir = (Join-Path $tmp 'p2'); IsDefault = $false })
    $inv = Get-StorageInventory -Roots @{ ClaudeProjects = (Join-Path $tmp 'claude\projects'); ClaudeProfiles = $profiles
        CodexHomes = @(@{ Id = 'Default'; Name = 'Default'; Home = (Join-Path $tmp 'codex') }); AgyDirs = @(@{ Id = 'app'; Name = 'Antigravity'; DataDir = (Join-Path $tmp 'agy') }) }
    $stats = Get-StorageStats -Inventory $inv

    $sessions = @(foreach ($s in @($inv.Sessions | Sort-Object Key)) {
        [ordered]@{
            key = $s.Key; title = $s.Title; cwd = $s.Cwd; lastActivity = $s.LastActivity; created = $s.Created; bytes = $s.Bytes
            profiles = (@($s.Profiles | ForEach-Object { $_.Id } | Sort-Object) -join ',')
            parts = (@($s.Parts | ForEach-Object { "$($_.Role):$($_.Kind):$($_.Bytes):$($_.Files)" } | Sort-Object) -join ' ')
            flags = (@('DbUnreadable', 'NoRow', 'CodexArchived', 'Trimmable', 'HasZst', 'Subagent' | Where-Object { $s.Flags[$_] }) -join ',')
        }
    })
    $perProfile = @(foreach ($p in $stats.ByProfile) { "$($p.Harness)/$($p.Id) $($p.Sessions) $($p.SessionBytes) $($p.SharedBytes)" })
} finally {
    if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Recurse -Force }
}
return [ordered]@{
    tree = [ordered]@{ files = $files; codexSql = $codexSql; agySql = $agySql }
    inventory = [ordered]@{ sessions = $sessions; profiles = $perProfile; cliOnly = [ordered]@{ sessions = $stats.CliOnly.Sessions; bytes = $stats.CliOnly.Bytes } }
}
