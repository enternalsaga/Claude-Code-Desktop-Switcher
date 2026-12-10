# The pure decisions of the Storage writes: which path may be touched, when a CLI blocks, how a restore path must look and
# how a big tool output is cut. No file of this computer is read.
foreach ($m in 'Storage.Guard', 'Storage.Archive', 'Storage.Compact') { . (Join-Path $RepoRoot "src\$m.ps1") }

$roots = @('C:\data\projects', 'C:\data\profiles\')
$allowed = @(foreach ($p in 'C:\data\projects\a\b.jsonl', 'C:\data\projects', 'C:\data\projects\', 'C:\data\PROJECTS\x', 'C:\data\projects-other\x',
        'C:\data\projects\..\x', 'C:\data\projects\a\..\b', 'projects\a', '\\server\share\x', 'C:\data\profiles\p\y', '', 'C:/data/projects/x') {
    [ordered]@{ path = $p; ok = (Test-StoragePathAllowed -Path $p -Roots $roots) }
})
$cli = @(foreach ($c in @(@{ cwd = 'D:\p'; cli = @() }, @{ cwd = 'D:\p'; cli = @('D:\p\') }, @{ cwd = 'D:\p'; cli = @('d:\P\sub') },
            @{ cwd = 'D:\p\sub'; cli = @('D:\p') }, @{ cwd = 'D:\p'; cli = @('D:\pq') }, @{ cwd = ''; cli = @('D:\p') }, @{ cwd = 'D:\p'; cli = @('*') })) {
    [ordered]@{ cwd = $c.cwd; cli = @($c.cli); reason = (Get-StorageCliBlockReason -Cwd $c.cwd -CliCwds $c.cli) }
})
$id = '11111111-2222-3333-4444-555555555555'
$shapes = @(foreach ($s in @(
            @('transcript', "D--p\$id.jsonl"), @('transcript', 'D--p\other.jsonl'), @('transcript', "..\$id.jsonl"),
            @('cli-dir', "D--p\$id\tool-results\a.txt"), @('cli-dir', "D--p\$id"), @('profile-meta', 'acc\org\local_1.json'), @('profile-meta', 'acc\local_1.json'),
            @('rollout', 'sessions\2026\01\02\rollout-x.jsonl'), @('rollout', 'archived_sessions\rollout-x.jsonl.zst'), @('rollout', 'config.toml'),
            @('conversation-db', "conversations\$id.db-wal"), @('conversation-db', "$id.db"), @('brain', "brain\$id\a\b.md"), @('brain', 'brain\x\a.md'), @('other', 'a'))) {
    [ordered]@{ role = $s[0]; rel = $s[1]; ok = (Test-StorageRestoreRel -Role $s[0] -Rel $s[1] -Id $id) }
})
$map = [ordered]@{ 'D:\Old\' = 'E:\New' }
$moved = @(foreach ($p in 'D:\Old', 'd:\old\a\b', 'D:\Older\a', 'C:\x', '') { [ordered]@{ path = $p; to = (Convert-StoragePathByMap -Path $p -Map $map) } })

$long = ('a' * 3000) + ('b' * 20000) + ('c' * 2000)
$trimmed = Get-StorageTrimmedText -Text $long -Key 'claude:abc'
$short = Get-StorageTrimmedText -Text ('x' * 16384) -Key 'claude:abc'
$line = (@{ type = 'user'; message = @{ role = 'user'; content = @(
                @{ type = 'tool_result'; tool_use_id = 't1'; content = $long },
                @{ type = 'tool_result'; tool_use_id = 't2'; content = @(@{ type = 'image'; source = 'x' }, @{ type = 'text'; text = $long }, @{ type = 'text'; text = 'ok' }) }) } } | ConvertTo-Json -Depth 10 -Compress)
$claude = ConvertTo-StorageTrimmedClaudeLine -Line $line -Key 'claude:abc'
$codexLine = (@{ type = 'response_item'; payload = @{ type = 'function_call_output'; call_id = 'c'; output = $long } } | ConvertTo-Json -Depth 5 -Compress)
$codex = ConvertTo-StorageTrimmedCodexLine -Line $codexLine -Key 'codex:abc'

return [ordered]@{
    allowed = $allowed
    cli = $cli
    shapes = $shapes
    moved = $moved
    trim = [ordered]@{
        text = $trimmed.Text; cut = $trimmed.Cut; short = $short.Cut
        claudeIn = $line; claudeItems = $claude.Items; claudeOut = ($claude.Text | ConvertFrom-Json)
        codexIn = $codexLine; codexItems = $codex.Items; codexOut = ($codex.Text | ConvertFrom-Json)
    }
}
