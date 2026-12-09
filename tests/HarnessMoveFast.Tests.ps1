$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '_TestHelper.ps1')
$root = Split-Path $PSScriptRoot -Parent
$switcher = Join-Path $root 'ClaudeSwitcher.ps1'
$core = Join-Path $root 'src\Harness.Core.ps1'
$claude = Join-Path $root 'src\Harness.Claude.ps1'
$ui = Join-Path $root 'src\Ui.Harness.ps1'
. (Import-TestFunctions -Files @($switcher) -Names @('Get-FirstValue','Get-SessionActivity','Get-SessionActivityAt','Read-ChatJson', 'Read-ChatHead','Test-TitleNeedsSync','Set-JsonTopLevelString', 'Remove-JsonTopLevelKeys','Get-CodeSessionRoot','Get-CodeSessions','Copy-CodeSession'))
. (Import-TestFunctions -Files @($core) -Names @(
    'Get-HarnessRequiredCapabilities','Register-Harness','Get-Harness','Reset-HarnessRegistry','Resolve-TransferMode',
    'Get-BytesSha256Hex','Get-FileSha256Hex','Test-BundleEntryName','New-HarnessBundle','Read-ZipEntryBytes','Read-HarnessBundle','Get-HarnessBundleLimits','Copy-ZipEntryChecked','ConvertTo-CwdRef','Resolve-CwdRef','Get-HarnessMachineInfo','Get-HarnessPathRoots',
    'Get-SecretPatterns','Invoke-SecretScan','Protect-TranscriptText','Measure-SecretFindings','Protect-TranscriptEntries','Get-FirstSentence','Format-TranscriptTurn','ConvertTo-HandoffMarkdown'))
. (Import-TestFunctions -Files @($claude) -Names @('ConvertTo-ClaudeProjectSlug','Find-ClaudeProjectDir','Get-ClaudeHomePath','Get-ClaudeToolArg','ConvertTo-ClaudeResultText','ConvertFrom-ClaudeJsonl','Get-ClaudeNativeFiles','Get-ClaudeFolderFiles','Export-ClaudeChat','Import-ClaudeNative','Resolve-ClaudeImportCwd','Resolve-ClaudeScratchCwd'))
. (Import-TestFunctions -Files @($ui) -Names @('Invoke-HarnessTransfer','Test-HarnessImportBlocked','Export-HarnessChatBundle','Invoke-HarnessImport','Get-HandoffDir'))

# Claude to Claude on this machine: Invoke-HarnessTransfer copies the chat file with Copy-CodeSession and writes no bundle.
# The result must be the one the bundle path (Export-ClaudeChat + Import-ClaudeNative) gives for the same chat.
. (Join-Path (Split-Path $PSScriptRoot -Parent) 'src\Harness.SafeWrite.ps1')
$fixture = New-TestTempDir
$script:SwitcherHome = Join-Path $fixture 'SwitcherHome'   # the backup store stays inside the fixture
try {
    $cwd = 'C:\work\demo_project'
    $cli = 'cli-session-1'
    $home1 = Join-Path $fixture 'claudehome'
    $proj = Join-Path $home1 ('projects\' + (ConvertTo-ClaudeProjectSlug $cwd))
    New-Item -ItemType Directory -Path $proj -Force | Out-Null
    # about 5 MB of text that does not compress to nothing (the bundle reader refuses that)
    $rng = New-Object Random 7
    $sb = New-Object Text.StringBuilder
    for ($i = 0; $i -lt 5000; $i++) {
        $noise = -join (1..1000 | ForEach-Object { [char]$rng.Next(97, 123) })
        [void]$sb.Append('{"type":"user","message":{"role":"user","content":"' + $noise + '"}}' + "`n")
    }
    $big = $sb.ToString()
    [IO.File]::WriteAllText((Join-Path $proj "$cli.jsonl"), $big)

    $srcProfile = [pscustomobject]@{ Path = (Join-Path $fixture 'profA') }
    $srcStore = Join-Path $srcProfile.Path 'claude-code-sessions\acctA\orgA'
    New-Item -ItemType Directory -Path $srcStore -Force | Out-Null
    function Write-Chat($store, $title, $at) {
        $json = '{"title":"' + $title + '","cwd":"C:\\work\\demo_project","account":"acctA","org":"orgA","sessionId":"local_demo","cliSessionId":"' + $cli + '","lastActivityAt":' + $at + ',"createdAt":1699999999000}'
        [IO.File]::WriteAllText((Join-Path $store 'local_demo.json'), $json)
    }
    function New-Store($name) { $d = Join-Path $fixture "$name\claude-code-sessions\acctB\orgB"; New-Item -ItemType Directory -Path $d -Force | Out-Null; return $d }
    Write-Chat $srcStore 'Demo chat' 1700000000000
    $script:ClaudeApp = [pscustomobject]@{ Kind = 'Classic' }

    # the target store the fast path writes into is the one Get-CodeSessionStore names
    $script:FastStore = $null
    function Get-CodeSessionStore { param($Target) return (Get-Item -LiteralPath $script:FastStore) }
    function Get-HandoffDir { return (Join-Path $fixture 'handoff') }
    Reset-HarnessRegistry
    Register-Harness -Name 'claude' -Adapter @{ Detect = { }; GetProfiles = { }; Launch = { }; ListChats = { }; Export = { throw 'the bundle path must not run' }; ImportNative = { throw 'the bundle path must not run' }; ImportHandoff = { }; ImportNeedsClose = { $false } }
    $target = [pscustomobject]@{ Harness = 'claude'; Id = 'Work2'; Name = 'Work2' }
    $bundles = Join-Path $fixture 'bundles'

    function Test-Scenario($label, [scriptblock]$Prepare, $ExpectStatus) {
        $fast = New-Store ('fast-' + $label); $ref = New-Store ('ref-' + $label)
        foreach ($s in $fast, $ref) { & $Prepare $s }
        $session = @(Get-CodeSessions -Source $srcProfile)[0]
        $chat = [pscustomobject]@{ ChatId = 'local_demo'; Title = $session.Title; Session = $session }
        $script:FastStore = $fast
        $r = Invoke-HarnessTransfer -Chat $chat -SourceHarness 'claude' -Target $target -BundleDir $bundles
        $b = Join-Path $fixture "$label.hbundle.zip"
        [void](Export-ClaudeChat -Session $session -OutPath $b -ClaudeHome $home1)
        $refStatus = Import-ClaudeNative -BundlePath $b -Store (Get-Item -LiteralPath $ref) -ClaudeHome $home1
        Assert ($r.Mode -eq 'native' -and $r.Status -eq $ExpectStatus -and $refStatus -eq $ExpectStatus) "$label status: fast=$($r.Status) bundle=$refStatus expected=$ExpectStatus"
        Assert ((Get-FileSha256Hex (Join-Path $fast 'local_demo.json')) -eq (Get-FileSha256Hex (Join-Path $ref 'local_demo.json'))) "${label}: the target file differs from the bundle path's"
        Assert (-not $r.Bundle -and -not (Test-Path -LiteralPath $bundles)) "${label}: the fast path wrote a bundle"
    }

    Test-Scenario 'copied' { param($s) } 'copied'
    Test-Scenario 'exists' { param($s) Write-Chat $s 'Demo chat' 1700000000000 } 'exists'
    Test-Scenario 'updated' { param($s) Write-Chat $s 'Demo chat' 1600000000000 } 'updated'
    Test-Scenario 'renamed' { param($s) Write-Chat $s 'Old name' 1700000000000 } 'renamed'

    # a Codex target still goes through the bundle
    Reset-HarnessRegistry
    Register-Harness -Name 'claude' -Adapter @{ Detect = { }; GetProfiles = { }; Launch = { }; ListChats = { }; Export = { param($Chat, $OutPath) $script:Exported = $OutPath; Export-ClaudeChat -Session $Chat.Session -OutPath $OutPath -ClaudeHome $home1 }; ImportNative = { }; ImportHandoff = { }; ImportNeedsClose = { $false } }
    Register-Harness -Name 'codex' -Adapter @{ Detect = { }; GetProfiles = { }; Launch = { }; ListChats = { }; Export = { }; ImportNative = { }; ImportExternalClaude = { param($BundlePath, $Profile) @{ Status = 'imported'; ThreadId = 't1' } }; ImportHandoff = { }; ImportNeedsClose = { $false } }
    $session = @(Get-CodeSessions -Source $srcProfile)[0]
    $chat = [pscustomobject]@{ ChatId = 'local_demo'; Title = $session.Title; Session = $session }
    $r = Invoke-HarnessTransfer -Chat $chat -SourceHarness 'claude' -Target ([pscustomobject]@{ Harness = 'codex'; Id = 'Default'; Name = 'Default' }) -BundleDir $bundles
    Assert ($r.Mode -eq 'codex-import' -and $script:Exported -and (Test-Path -LiteralPath $script:Exported) -and $r.Bundle) 'a Codex target still takes the bundle path'

    # timing: one chat with a ~5 MB transcript, fast path on temp copies
    $script:FastStore = New-Store 'timing'
    Reset-HarnessRegistry
    Register-Harness -Name 'claude' -Adapter @{ Detect = { }; GetProfiles = { }; Launch = { }; ListChats = { }; Export = { throw 'no' }; ImportNative = { throw 'no' }; ImportHandoff = { }; ImportNeedsClose = { $false } }
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $r = Invoke-HarnessTransfer -Chat $chat -SourceHarness 'claude' -Target $target -BundleDir $bundles
    $fastSec = $sw.Elapsed.TotalSeconds
    $b = Join-Path $fixture 'timing.hbundle.zip'; $sw.Restart()
    [void](Export-ClaudeChat -Session $session -OutPath $b -ClaudeHome $home1)
    [void](Import-ClaudeNative -BundlePath $b -Store (Get-Item -LiteralPath (New-Store 'timing-ref')) -ClaudeHome $home1)
    $bundleSec = $sw.Elapsed.TotalSeconds
    Write-Output ('TIMING: transcript {0:N1} MB, fast path {1:N3} s, bundle path {2:N1} s' -f ((Get-Item (Join-Path $proj "$cli.jsonl")).Length / 1MB), $fastSec, $bundleSec)
    Write-Output 'PASS: Claude to Claude move skips the bundle and matches the bundle path (copied, exists, updated, renamed); Codex keeps the bundle.'
} finally {
    Remove-Item -LiteralPath $fixture -Recurse -Force -ErrorAction SilentlyContinue
}
