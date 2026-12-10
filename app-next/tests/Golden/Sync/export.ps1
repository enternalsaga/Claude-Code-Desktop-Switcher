# What src\Harness.Sync.Crypto.ps1 writes, for tests\Core\SyncCryptoTests.cs. The passphrase and the key are made up.
# Windows PowerShell reads a script without a BOM as ANSI, so non-ASCII text is built from char codes.
. (Join-Path $RepoRoot 'src\Harness.Sync.Crypto.ps1')

$kdf = @{ salt = 'AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8='; iterations = 1000; keyCheck = '2d68b4b33ad19a5ba9f6773e095bbdc0d849f1fd657d22869a57598a040ffcec' }
$key = Get-SyncKey -Passphrase 'test-only fake passphrase' -Kdf $kdf
$text = 'from PowerShell ' + [char]0x0111 + [char]0x4E2D + (' line' * 20)

# every encryption has a fresh iv, so the committed value is kept while PowerShell still reads it back to the same text
$enc = ''
$committed = Join-Path $RepoRoot 'app-next\tests\Golden\Sync\crypto.json'
if (Test-Path -LiteralPath $committed) {
    try {
        $old = (Get-Content -LiteralPath $committed -Raw | ConvertFrom-Json).enc
        if ((Unprotect-SyncString -Text $old -Key $key) -ceq $text) { $enc = $old }
    } catch { }
}
if (-not $enc) { $enc = Protect-SyncString -Text $text -Key $key }

# what Export-ClaudeChat makes of a transcript (ClaudeExport.Entries and the handoff text)
. (Join-Path $RepoRoot 'tests\_TestHelper.ps1')
. (Import-TestFunctions -Files @((Join-Path $RepoRoot 'src\Harness.Core.ps1'), (Join-Path $RepoRoot 'src\Harness.Claude.ps1')) -Names @(
    'Get-SecretPatterns', 'Invoke-SecretScan', 'Protect-TranscriptText', 'Protect-TranscriptEntries', 'Get-FirstSentence',
    'Format-TranscriptTurn', 'ConvertTo-HandoffMarkdown', 'Get-ClaudeToolArg', 'ConvertTo-ClaudeResultText', 'ConvertFrom-ClaudeJsonl'))
$lines = @(
    '{"type":"user","timestamp":"2026-12-01T00:00:00Z","message":{"content":"Fix the build. Then test."}}',
    '{"type":"assistant","message":{"content":[{"type":"thinking","thinking":"no"},{"type":"text","text":"Running it"},{"type":"tool_use","id":"t1","name":"Bash","input":{"timeout":5,"command":"dotnet build"}},{"type":"tool_use","id":"t2","name":"Other","input":{"n":1,"note":"first string"}}]}}',
    '{"type":"user","message":{"content":[{"type":"tool_result","tool_use_id":"t1","content":[{"type":"text","text":"ok"},{"type":"image"},{"type":"text","text":"done"}]},{"type":"tool_result","tool_use_id":"t2","content":"plain"}]}}',
    '{"type":"user","isMeta":true,"message":{"content":"hidden"}}', '{"type":"queue-operation"}', 'not json', '',
    '{"type":"assistant","message":{"content":[{"type":"text","text":"one"},{"type":"text","text":"two"}]}}')
$jsonl = Join-Path ([IO.Path]::GetTempPath()) ('golden-' + [guid]::NewGuid().ToString('N') + '.jsonl')
try {
    [IO.File]::WriteAllLines($jsonl, [string[]]$lines)
    $entries = @(Protect-TranscriptEntries -Entries (ConvertFrom-ClaudeJsonl -Path $jsonl))
} finally { Remove-Item -LiteralPath $jsonl -Force -ErrorAction SilentlyContinue }
$transcript = [ordered]@{ lines = $lines; markdown = (ConvertTo-HandoffMarkdown -Entries $entries -Harness 'claude' -Title 'T' -Cwd 'C:\p') }

return [ordered]@{ transcript = $transcript; crypto = [ordered]@{ keyCheck = (Get-SyncKeyCheck -Key $key); text = $text; enc = $enc } }
