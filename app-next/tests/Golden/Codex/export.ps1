# What src\Harness.Codex.*.ps1 gives, for tests\Core\Codex*Tests.cs. Fixtures are made in a temp folder; no real Codex home
# is read and no process is looked for.
. (Join-Path $RepoRoot 'src\Harness.Sqlite.ps1')
. (Join-Path $RepoRoot 'src\Harness.Codex.Profiles.ps1')
. (Join-Path $RepoRoot 'src\Harness.Codex.Chats.ps1')
function Get-CodexRunningMap { param($Processes) return @{} }
function Get-Setting { param($Name) return $null }

$tmp = Join-Path ([IO.Path]::GetTempPath()) ('golden-codex-' + [guid]::NewGuid().ToString('N'))
$savedProfile = $env:USERPROFILE
try {
    $env:USERPROFILE = $tmp
    New-Item -ItemType Directory -Path (Join-Path $tmp '.codex-profiles\Work') -Force | Out-Null

    # ---- chat list: {root} stands for the temp folder, so the committed file does not change between runs
    $codexHome = Join-Path $tmp 'home'
    New-Item -ItemType Directory -Path (Join-Path $codexHome 'sessions') -Force | Out-Null
    $files = @('sessions\rollout-a.jsonl', 'sessions\rollout-b.jsonl.zst')
    foreach ($f in $files) { [IO.File]::WriteAllText((Join-Path $codexHome $f), '{}') }
    $sql = @(
        'create table threads (id text primary key, rollout_path text not null, created_at integer not null default 0, updated_at integer not null default 0, source text not null default '''', model_provider text not null default ''openai'', cwd text not null default '''', title text not null default '''', archived integer not null default 0, cli_version text not null default '''', thread_source text, preview text not null default '''', name text, updated_at_ms integer, first_user_message text not null default '''')',
        'create table thread_spawn_edges (parent_thread_id text not null, child_thread_id text not null primary key, status text not null)',
        'insert into threads(id,rollout_path,source,model_provider,cwd,title,thread_source,updated_at,updated_at_ms,name,cli_version) values(''aaaaaaaa-0000-0000-0000-000000000001'',''\\?\{root}\sessions\rollout-a.jsonl'',''vscode'',''openai'',''\\?\C:\work\demo'',''First message'',''user'',1700000000,1700000000123,''Named chat'',''0.167.1'')',
        'insert into threads(id,rollout_path,source,model_provider,cwd,title,thread_source,updated_at) values(''aaaaaaaa-0000-0000-0000-000000000002'',''{root}\sessions\rollout-b.jsonl'',''exec'',''codex_local_access'',''C:\work\other'',''Exec chat'',''user'',1700000100)',
        'insert into threads(id,rollout_path,source,thread_source,updated_at,updated_at_ms) values(''aaaaaaaa-0000-0000-0000-000000000003'',''C:\none.jsonl'',''{"subagent":{}}'',''subagent'',1700000200,1700000200000)',
        'insert into threads(id,rollout_path,source,thread_source,updated_at,updated_at_ms,archived) values(''aaaaaaaa-0000-0000-0000-000000000004'',''C:\gone.jsonl'',''vscode'',''user'',1700000300,1700000300000,1)',
        'insert into threads(id,rollout_path,source,thread_source,updated_at,updated_at_ms) values(''aaaaaaaa-0000-0000-0000-000000000005'',''C:\child.jsonl'',''vscode'',''agent_created_thread'',1700000400,1700000400000)',
        'insert into thread_spawn_edges values(''aaaaaaaa-0000-0000-0000-000000000001'',''aaaaaaaa-0000-0000-0000-000000000005'',''open'')'
    )
    Initialize-WinSqlite
    $h = [IntPtr]::Zero
    [void][HarnessWinSqlite]::sqlite3_open_v2((ConvertTo-SqliteUtf8 (Join-Path $codexHome 'state_5.sqlite')), [ref]$h, 6, [IntPtr]::Zero)
    $ddl = ($sql -join ';').Replace('{root}', $codexHome)
    $rc = [HarnessWinSqlite]::sqlite3_exec($h, (ConvertTo-SqliteUtf8 $ddl), [IntPtr]::Zero, [IntPtr]::Zero, [IntPtr]::Zero)
    [void][HarnessWinSqlite]::sqlite3_close($h)
    if ($rc -ne 0) { throw "fixture sql failed ($rc)" }
    $profile = [pscustomobject]@{ Harness = 'codex'; Id = 'fx'; Name = 'Fixture'; IsDefault = $false; CodexHome = $codexHome; UserDataDir = $null; Pid = $null }
    $list = @(Get-CodexChats -Profile $profile | ForEach-Object {
        [ordered]@{ chatId = $_.ChatId; title = $_.Title; cwd = $_.Cwd; activity = $_.Activity; parent = $_.Parent; source = $_.Source
            modelProvider = $_.ModelProvider; rolloutPath = $_.RolloutPath.Replace($codexHome, '{root}'); hasRollout = $_.HasRollout }
    })
    $chats = [ordered]@{ sql = $sql; files = $files; list = $list }

    # ---- profile names
    $names = @('', '   ', 'a\b', 'a:b', '.hidden', 'trail.', 'trail ', 'CON', 'com1.txt', ('x' * 41), ('x' * 40), 'spike1', 'Default', 'work', 'New one') |
        ForEach-Object { [ordered]@{ name = $_; problem = (Test-CodexProfileName -Name $_) } }

    # ---- config.toml
    $configs = @(
        '', 'model_provider = "codex_local_access"', "  model_provider=`"x`"`n[model_providers.y]", "[profiles.a]`nmodel_provider = `"inner`"",
        "[model_providers.codex_local_access]`nname = `"c`"", '[ model_providers . "codex_local_access" ]') | ForEach-Object {
        $dir = Join-Path $tmp ('cfg-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
        [IO.File]::WriteAllText((Join-Path $dir 'config.toml'), $_)
        [ordered]@{ text = $_; provider = (Get-CodexConfigProvider -CodexHome $dir)
            openai = (Test-CodexProviderSupported -CodexHome $dir -Provider 'OpenAI')
            local = (Test-CodexProviderSupported -CodexHome $dir -Provider 'codex_local_access') }
    }
    # ---- a rollout as transcript entries
    . (Join-Path $RepoRoot 'tests\_TestHelper.ps1')
    . (Import-TestFunctions -Files @((Join-Path $RepoRoot 'src\Harness.Core.ps1')) -Names @(
        'Get-SecretPatterns', 'Invoke-SecretScan', 'Protect-TranscriptText', 'Protect-TranscriptEntries', 'Get-FirstSentence',
        'Format-TranscriptTurn', 'ConvertTo-HandoffMarkdown'))
    $lines = @(
        '{"type":"session_meta","payload":{"id":"x"}}',
        '{"type":"response_item","timestamp":"t1","payload":{"type":"message","role":"developer","content":[{"text":"rules"}]}}',
        '{"type":"response_item","payload":{"type":"message","role":"user","content":[{"text":"  <environment_context>x"}]}}',
        '{"type":"response_item","payload":{"type":"message","role":"user","content":[{"text":"# AGENTS.md instructions for x"}]}}',
        '{"type":"response_item","timestamp":"t4","payload":{"type":"message","role":"user","content":[{"type":"input_text","text":"Fix the login bug. Now."},{"type":"input_text","text":"second part"}]}}',
        '{"type":"response_item","payload":{"type":"reasoning","summary":[]}}',
        '{"type":"response_item","payload":{"type":"function_call","name":"shell","call_id":"c1","arguments":"{\"command\":[\"git\",\"status\"]}"}}',
        '{"type":"response_item","payload":{"type":"function_call_output","call_id":"c1","output":"On branch main"}}',
        '{"type":"response_item","payload":{"type":"custom_tool_call","name":"exec","call_id":"c2","input":"text(await x)"}}',
        '{"type":"response_item","payload":{"type":"custom_tool_call_output","call_id":"c2","output":[{"text":"Script completed"},{"text":"a.txt"}]}}',
        '{"type":"response_item","payload":{"type":"function_call","name":"raw","call_id":"c3","arguments":"not json"}}',
        '{"type":"response_item","payload":{"type":"function_call","name":"other","call_id":"c4","arguments":"{\"n\":1}"}}',
        'broken {', '',
        '{"type":"response_item","payload":{"type":"message","role":"assistant","content":[{"type":"output_text","text":"Fixed it."}]}}')
    $jsonl = Join-Path $tmp 'rollout.jsonl'
    [IO.File]::WriteAllLines($jsonl, [string[]]$lines)
    $entries = @(Protect-TranscriptEntries -Entries (ConvertFrom-CodexRollout -Path $jsonl))
    $rollout = [ordered]@{ lines = $lines; markdown = (ConvertTo-HandoffMarkdown -Entries $entries -Harness 'codex' -Title 'T' -Cwd 'C:\p')
        link = (New-CodexDeepLink -Prompt 'do "this" & that #1' -Path 'C:\a b') }
} finally {
    $env:USERPROFILE = $savedProfile
    Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
}

return [ordered]@{ rollout = $rollout; chats = $chats; names = @($names); configs = @($configs) }
