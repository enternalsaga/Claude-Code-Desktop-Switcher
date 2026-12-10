# What src\Harness.Core.ps1 gives for the redaction, handoff, cwd-ref and bundle cases of tests\Core\BundleTests.cs.
# Fake secrets only, and each one is kept in pieces, so no committed file holds a string a secret scanner would match.
# Windows PowerShell reads a script without a BOM as ANSI, so non-ASCII text is built from char codes.
. (Join-Path $RepoRoot 'tests\_TestHelper.ps1')
. (Import-TestFunctions -Files @((Join-Path $RepoRoot 'src\Harness.Core.ps1')) -Names @(
    'Get-SecretPatterns', 'Invoke-SecretScan', 'Protect-TranscriptText', 'Protect-TranscriptEntries', 'Get-FirstSentence',
    'Format-TranscriptTurn', 'ConvertTo-HandoffMarkdown', 'ConvertTo-CwdRef', 'Resolve-CwdRef', 'Get-HarnessPathRoots',
    'Get-HarnessMachineInfo', 'Test-BundleEntryName', 'Get-BytesSha256Hex', 'New-HarnessBundle'))

$pad = 'A' * 30
$cases = @(
    @('before sk-', "ant-TEST$pad after"), @('before sk-', "proj$pad after"), @('x gh', "p_$pad y"), @('x gh', "o_$pad y"),
    @('x github', "_pat_$pad y"), @('x AK', ('IA' + ('B' * 16) + ' y')), @('x xo', 'xb-1234567890-abcdefghij y'),
    @('x AI', ('za' + ('C' * 35) + ' y')), @('x Bea', 'rer abcdefghijklmnop1234567890 y'),
    @("x`n-----BEGIN RSA PRIVATE", " KEY-----`nMIIEabc`n-----END RSA PRIVATE", " KEY-----`ny"),
    @('-----BEGIN PRIVATE', ' KEY----- cut off'),
    @('DB_PASS', "WORD=hunter2hunter2`nexport GITHUB_TO", "KEN = abcdef`nNORMAL=fine`nMY_SECRET_K", 'EY=zzz'),
    @('cd app && TOK', 'EN=abcdef123 npm run x'), @('run API_K', 'EY="a b c" now'),
    @('{"pass', 'word": "hunter2", "user": "bob"}'), @('{"accessTo', 'ken":"abc.def","client_sec', 'ret" : "x\"y"}'),
    @('mysql --pass', 'word=hunter2 --user=bob'), @('curl --api-', 'key=zzz9 http://x'),
    @("hotkey = Ctrl+S`nmonkey = banana`nAPI_K", 'EY=abc'),
    @('{"tokenizer": "gpt"}'), @('{"max_tokens": 100}'), @('run --tokenizer=gpt --keys=3 && monkey=banana'),
    @('Use sk-learn, the key idea, and Bearer tokens in general. C:\a\b https://x.y/z?k=v'), @('')
)
$secrets = @(foreach ($parts in $cases) {
    $scan = Invoke-SecretScan -Text ($parts -join '')
    [ordered]@{ parts = @($parts); text = $scan.Text; count = $scan.Count }
})

$viet = [string][char]0x0110 + [char]0x1EC1 + ' ' + [char]0x00E1 + 'n'
$entries = @()
foreach ($i in 1..4) {
    $entries += @{ role = 'user'; text = "Question $i. Second sentence of $i." }
    $entries += @{ role = 'assistant'; text = "$viet $i`r`nline two" }
}
$entries += @{ role = 'tool'; text = ''; tool = @{ name = 'Bash'; arg = "ls   -la`nsecond line " + ('y' * 220); output = ('x' * 2100) } }
$entries += @{ role = 'tool'; text = ''; tool = @{ name = 'Read'; arg = 'C:\a\b.txt'; output = '' } }
$handoff = [ordered]@{
    entries = @(foreach ($e in $entries) { [ordered]@{ role = $e.role; text = $e.text; tool = $(if ($e.tool) { [ordered]@{ name = $e.tool.name; arg = $e.tool.arg; output = $e.tool.output } } else { $null }) } })
    full = (ConvertTo-HandoffMarkdown -Entries $entries -Harness 'claude' -Title $viet -Cwd 'C:\proj' -Branch 'feature/x' -Artifacts @('task.md', 'plan.md'))
    kept = (ConvertTo-HandoffMarkdown -Entries $entries -Harness 'claude' -Title 't' -KeepTurns 2)
    empty = (ConvertTo-HandoffMarkdown -Entries @() -Harness 'codex' -Title 'Empty')
}

$roots = [ordered]@{ AI_Software = 'H:\AI_Software'; Proj = 'H:\AI_Software\Switcher'; Docs = 'C:\Users\x\Docs\' }
$from = @(foreach ($path in 'H:\AI_Software\Switcher\src', 'h:\ai_software\Other\deep', 'H:\AI_Software', 'H:\AI_Software2\x', 'C:\Users\x\Docs\a') {
    $r = ConvertTo-CwdRef -Path $path -PathRoots $roots
    [ordered]@{ path = $path; absolute = $r.absolute; root = $r.root; relative = $r.relative }
})
# a plain table, as Get-SyncPathRoots gives: it ignores case, which a converted [ordered] one does not
$target = @{ AI_Software = 'E:\Work'; Docs = 'D:\Documents' }
$refs = @(
    @('H:\x', 'AI_Software', 'x\y'), @('H:\x', 'ai_software', ''), @('X:\a', 'Unknown', 'a'), @('C:\proj', $null, $null),
    @('\\srv\share\p', $null, $null), @('rel\path', $null, $null), @('', $null, $null), @("C:\a`nb", $null, $null), @('\\', $null, $null),
    @('H:\x', 'AI_Software', '..\..\Windows'), @('H:\x', 'AI_Software', 'a/../b'), @('H:\x', 'AI_Software', 'C:\x'),
    @('H:\x', 'AI_Software', '\x'), @('H:\x', 'AI_Software', "a`tb"), @('H:\x', 'AI_Software', 'x.y\z w')
)
$resolve = @(foreach ($ref in $refs) {
    [ordered]@{ absolute = $ref[0]; root = $ref[1]; relative = $ref[2]
        resolved = (Resolve-CwdRef -Ref @{ absolute = $ref[0]; root = $ref[1]; relative = $ref[2] } -PathRoots $target) }
})

# entry names that the Windows and the ICU orderings put differently
$files = @(foreach ($name in 'native/a-b.json', 'native/ab.json', 'native/Z_1.json', 'native/a.b', 'native/agent-1.jsonl', 'native/agent_1.jsonl', 'transcript.md') {
    @{ Role = 'native'; Path = $name; Content = "$viet $name" }
})
$source = @{ harness = 'claude'; chatId = 'abc'; machineId = 'm-1'; machineName = 'PC'; title = ('key sk-' + "ant-TEST$pad"); cwd = @{ absolute = 'C:\proj'; root = $null; relative = $null } }
$zip = Join-Path ([IO.Path]::GetTempPath()) ('golden-' + [guid]::NewGuid().ToString('N') + '.zip')
try { $m = New-HarnessBundle -OutPath $zip -Source $source -Files $files } finally { Remove-Item -LiteralPath $zip -Force -ErrorAction SilentlyContinue }
$bundle = [ordered]@{
    names = @($files | ForEach-Object { $_.Path })
    content = $viet
    chatKey = $m.chatKey
    title = $m.source.title
    files = @(foreach ($f in $m.files) { [ordered]@{ role = $f.role; path = $f.path; size = $f.size; sha256 = $f.sha256 } })
    contentSha256 = $m.lineage.contentSha256
}

return [ordered]@{ secrets = $secrets; handoff = $handoff; cwdFrom = $from; cwdResolve = $resolve; bundle = $bundle }
