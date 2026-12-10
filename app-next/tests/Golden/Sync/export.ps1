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

return [ordered]@{ crypto = [ordered]@{ keyCheck = (Get-SyncKeyCheck -Key $key); text = $text; enc = $enc } }
