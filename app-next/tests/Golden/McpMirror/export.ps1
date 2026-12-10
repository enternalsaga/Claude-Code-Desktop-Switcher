# The pure decisions of the MCP register and the live mirror, and a pins.json as PowerShell writes it. Only a temp folder
# is written; no config of this computer is read.
foreach ($m in 'Harness.McpRegister', 'Harness.Mirror', 'Ui.Mirror') { . (Join-Path $RepoRoot "src\$m.ps1") }

$server = 'C:\apps\switcher\mcp\harness-transcripts\server.mjs'
$outputs = @(foreach ($t in "  Args: $server", ('args = ["' + $server.Replace('\', '\\') + '"]'), "Args: $($server.Replace('\', '/'))", "Args: $server.old",
        'Args: C:\other\server.mjs', '', "COMMAND=node $($server.ToUpper()) ;") {
    [ordered]@{ text = $t; named = (Test-McpOutputMatchesPath -Text $t -ServerPath $server) }
})
$safe = @(foreach ($p in $server, 'C:\a&b\server.mjs', 'C:\100%\s.mjs', 'C:\a^b', 'C:\a!b', 'C:\a b (x)\s.mjs', '') { [ordered]@{ path = $p; safe = (Test-McpCodexPathSafe -Path $p) } })
$node = @(foreach ($v in 'v22.15.0', 'v22.14.9', '24.1.0', 'v23.0', 'v18.0.0', "v22.15.1`r`n", 'nonsense') {
    $r = Test-McpNode -NodeVersion { $v }
    [ordered]@{ input = $v; ok = $r.Ok; version = $r.Version; reason = $r.Reason }
})
$claudeJson = ConvertTo-McpClaudeJson -Spec @{ command = 'node'; args = @($server) }

$ids = @(foreach ($c in @(
            @('claude', 'C:\p\abc-123.jsonl', 'local_1'), @('codex', 'C:\none\rollout-2026-01-02T03-04-05-11111111-2222-3333-4444-555555555555.jsonl', 'x'),
            @('codex', 'C:\none\odd.jsonl.zst', 'x'), @('antigravity', 'C:\a\brain\b-1\.system_generated\logs\transcript.jsonl', 'x'),
            @('antigravity', 'C:\a\transcript.jsonl', 'x'), @('claude', '', 'local_2'), @('other', 'C:\a.txt', 'f'))) {
    [ordered]@{ harness = $c[0]; source = $c[1]; fallback = $c[2]; id = (Resolve-MirrorMcpId -Harness $c[0] -SourcePath $c[1] -FallbackId $c[2]) }
})
$status = @(foreach ($s in @(
            @{ state = 'missing' }, @{ state = 'error' }, @{ state = 'error'; error = 'boom' }, @{ state = 'ok' },
            @{ state = 'ok'; codexSync = $true; codexSyncStatus = 'imported' }, @{ state = 'ok'; codexSync = $true; codexSyncStatus = 'exists'; codexSyncPending = $true },
            @{ state = 'ok'; codexSync = $true; codexSyncStatus = 'skipped' }, @{ state = 'ok'; codexSync = $true; codexSyncStatus = 'not-detected' },
            @{ state = 'ok'; codexSync = $true; codexSyncStatus = 'error' }, @{ state = 'ok'; codexSync = $true; codexSyncStatus = 'odd' },
            @{ state = 'ok'; codexSync = $false; codexSyncStatus = 'imported' })) {
    [ordered]@{ state = $s.state; error = [string]$s.error; sync = [bool]$s.codexSync; status = [string]$s.codexSyncStatus
        pending = [bool]$s.codexSyncPending; text = (Get-MirrorStatusText -Pin $s) }
})
$prompt = New-MirrorHandoffPrompt -Pin ([pscustomobject]@{ harness = 'claude'; id = 'local_1'; mcpId = 'abc'; title = 'Fix the build'; mirrorPath = 'C:\m\claude-local_1.md'; sourcePath = '' })

$dir = Join-Path ([IO.Path]::GetTempPath()) ('golden-mirror-' + [guid]::NewGuid().ToString('N'))
try {
    Write-MirrorPins -Dir $dir -Pins @(
        @{ harness = 'claude'; id = 'local_1'; mcpId = 'abc'; profileId = 'Work'; title = 'A "b" <c>'; cwd = 'D:\p'; sourcePath = 'C:\s\abc.jsonl'
            mirrorPath = 'C:\m\claude-local_1.md'; codexSync = $true; codexProfileId = 'p1'; codexSyncStatus = 'imported'; codexSyncAt = '2026-12-10T04:22:24.0000000Z'
            lastSize = 5000000000; lastTicks = 638000000000000000; state = 'ok' })
    $pins = [IO.File]::ReadAllText((Join-Path $dir 'pins.json'))
} finally { Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue }

return [ordered]@{
    outputs = $outputs
    safe = $safe
    node = $node
    claude = [ordered]@{ json = $claudeJson }
    ids = $ids
    status = $status
    prompt = [ordered]@{ text = $prompt }
    pins = [ordered]@{ text = $pins }
}
