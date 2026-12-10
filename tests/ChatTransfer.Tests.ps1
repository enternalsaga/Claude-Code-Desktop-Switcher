$ErrorActionPreference = 'Stop'
$source = Join-Path (Split-Path $PSScriptRoot -Parent) 'ClaudeSwitcher.ps1'
$parseErrors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile($source, [ref]$null, [ref]$parseErrors)
if ($parseErrors.Count) { throw ($parseErrors | Out-String) }
foreach ($name in @('Get-FirstValue','Get-SessionActivity','Get-SessionActivityAt','Read-ChatJson', 'Read-ChatHead','Test-TitleNeedsSync','Set-JsonTopLevelString','Remove-JsonTopLevelKeys','Get-CodeSessionRoot','Get-CodeSessions','Get-CodeSessionStore','Copy-CodeSession')) {
    $node = $ast.Find({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq $name}, $true)
    if (-not $node) { throw "Missing function: $name" }
    . ([scriptblock]::Create($node.Extent.Text))
}
function Assert($condition, $message) { if (-not $condition) { throw $message } }
. (Join-Path (Split-Path $PSScriptRoot -Parent) 'src\Harness.SafeWrite.ps1')
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('claude-transfer-test-' + [guid]::NewGuid().ToString('N'))
$script:SwitcherHome = Join-Path $fixture 'SwitcherHome'   # the backup store stays inside the fixture
$originalLocal = $env:LOCALAPPDATA
try {
    $env:LOCALAPPDATA = Join-Path $fixture 'Local'
    $cache = Join-Path $env:LOCALAPPDATA 'Packages\TestPackage\LocalCache'
    $script:ClaudeApp = [pscustomobject]@{Kind='Msix'; DefaultProfilePath=(Join-Path $cache 'Roaming\Claude')}
    $secondary = [pscustomobject]@{Path=(Join-Path $env:LOCALAPPDATA 'ClaudeProfiles\Secondary')}
    $sourceProfile = [pscustomobject]@{Path=$script:ClaudeApp.DefaultProfilePath}
    $sourceStore = Join-Path $sourceProfile.Path 'claude-code-sessions\source-account\source-org'
    $targetStore = Join-Path $cache 'Local\ClaudeProfiles\Secondary\claude-code-sessions\target-account\target-org'
    New-Item -ItemType Directory -Path $sourceStore,$targetStore,$secondary.Path -Force | Out-Null
    $chat = '{"title":"Sample","cwd":"C:\\project","account":"source-account","org":"source-org","sessionId":"same-transcript","path":"C:\\source-account\\scratch"}'
    [IO.File]::WriteAllText((Join-Path $sourceStore 'local_test.json'), $chat)
    $sessions = @(Get-CodeSessions -Source $sourceProfile)
    Assert ($sessions.Count -eq 1) 'Default MSIX source chat missing'
    $store = Get-CodeSessionStore -Target $secondary
    Assert ($null -ne $store -and $store.FullName -eq $targetStore) 'MSIX redirected target not found'
    Assert ((Copy-CodeSession -Session $sessions[0] -Store $store) -eq 'copied') 'Copy failed'
    $copied = Get-Content -LiteralPath (Join-Path $targetStore 'local_test.json') -Raw | ConvertFrom-Json
    Assert ($copied.account -eq 'target-account' -and $copied.org -eq 'target-org') 'Target identity not rewritten'
    Assert ($copied.sessionId -eq 'same-transcript' -and $copied.path -eq 'C:\source-account\scratch') 'Transcript or path changed'
    Assert (@(Get-CodeSessions -Source $secondary).Count -eq 1) 'Redirected source chat missing'
    Assert ((Copy-CodeSession -Session $sessions[0] -Store $store) -eq 'exists') 'Existing chat overwritten'

    # updated copy backs up: an older target record is replaced and its old bytes stay in the backup store
    $targetFile = Join-Path $targetStore 'local_test.json'
    [IO.File]::WriteAllText($targetFile, $chat.Replace('"Sample"', '"Older copy"').Replace('source-account', 'target-account').Replace('source-org', 'target-org'))
    $oldBytes = [IO.File]::ReadAllText($targetFile)
    (Get-Item -LiteralPath $targetFile).LastWriteTimeUtc = [datetime]'2000-01-01'
    $fresh = @(Get-CodeSessions -Source $sourceProfile)
    (Get-Item -LiteralPath (Join-Path $sourceStore 'local_test.json')).LastWriteTimeUtc = [datetime]::UtcNow
    $fresh = @(Get-CodeSessions -Source $sourceProfile)
    $txn = New-ChatWriteTxn -Op 'copy-test'
    Assert ((Copy-CodeSession -Session $fresh[0] -Store $store -Txn $txn) -eq 'updated') 'an older target copy is not updated'
    $kept = @(Get-ChildItem -LiteralPath (Join-Path $script:SwitcherHome 'backups') -Recurse -File | Where-Object { $_.Name -like 'copy-test-*local_test.json' })
    Assert ($kept.Count -eq 1 -and [IO.File]::ReadAllText($kept[0].FullName) -eq $oldBytes) 'the replaced record is not in the backup store'
    Assert ($txn.Backups.Count -eq 1) 'the update is not in the transaction'
    Complete-ChatWriteTxn -Txn $txn

    # a chat copied while its source was mid-turn: the target record carries none of the open-turn or interrupted keys
    $busy = @'
{
  "title": "Busy",
  "turnOpenAt": 1700000000005,
  "lastTurnEdgeAt": 1700000000000,
  "interruptedByQuitAt": 1700000000009,
  "account": "source-account",
  "org": "source-org",
  "nested": { "turnOpenAt": 7, "crashCutAgents": [1] },
  "text": "he said \"turnOpenAt\": 1, then {",
  "interruptedByQuitFor": "update",
  "interruptedAgentsOnly": false,
  "crashCutAgents": [ { "id": "a,}" }, "b" ],
  "interruptedAtPermissionsCard": null,
  "interruptedUnseenResume": true,
  "interruptedAwaitingPerson": true
}
'@
    $expected = @'
{
  "title": "Busy",
  "lastTurnEdgeAt": 1700000000000,
  "account": "target-account",
  "org": "target-org",
  "nested": { "turnOpenAt": 7, "crashCutAgents": [1] },
  "text": "he said \"turnOpenAt\": 1, then {"
}
'@
    [IO.File]::WriteAllText((Join-Path $sourceStore 'local_busy.json'), $busy)
    $busySession = @(Get-CodeSessions -Source $sourceProfile | Where-Object { $_.File.Name -eq 'local_busy.json' })[0]
    Assert ((Copy-CodeSession -Session $busySession -Store $store) -eq 'copied') 'busy copy failed'
    $got = [IO.File]::ReadAllText((Join-Path $targetStore 'local_busy.json'))
    Assert ($got -ceq $expected) "open-turn keys dropped, every other byte kept:`n$got"
    Assert ([IO.File]::ReadAllText((Join-Path $sourceStore 'local_busy.json')) -ceq $busy) 'the source record is untouched'

    $keys = 'turnOpenAt', 'crashCutAgents'
    Assert ((Remove-JsonTopLevelKeys '{"a":1,"turnOpenAt":5,"crashCutAgents":[1,{"x":2}]}' $keys) -ceq '{"a":1}') 'two dropped keys at the end'
    Assert ((Remove-JsonTopLevelKeys '{"turnOpenAt":5}' $keys) -ceq '{}') 'the only key'
    Assert ((Remove-JsonTopLevelKeys '{"turnOpenAt":"a\\","b":2}' $keys) -ceq '{"b":2}') 'a first key with an escaped string value'
    Assert ((Remove-JsonTopLevelKeys '{"b":{"turnOpenAt":5},"c":"turnOpenAt"}' $keys) -ceq '{"b":{"turnOpenAt":5},"c":"turnOpenAt"}') 'nested keys and values are kept'

    $script:ClaudeApp.Kind = 'Classic'
    Assert ((Get-CodeSessionRoot -TargetProfile $secondary) -eq (Join-Path $secondary.Path 'claude-code-sessions')) 'Classic profile redirected'
    $script:ClaudeApp.Kind = 'Msix'
    $missing = [pscustomobject]@{Path=(Join-Path $env:LOCALAPPDATA 'ClaudeProfiles\Unused')}
    Assert ($null -eq (Get-CodeSessionStore -Target $missing)) 'Unused profile incorrectly accepted'
    $fallback = Join-Path $missing.Path 'claude-code-sessions\account\org'
    New-Item -ItemType Directory -Path $fallback -Force | Out-Null
    Assert ((Get-CodeSessionStore -Target $missing).FullName -eq $fallback) 'Direct store fallback failed'

    # junctions whose target is gone are newer than the real store, and are not the store
    $gone = Join-Path $fixture 'gone'
    New-Item -ItemType Directory -Path $gone -Force | Out-Null
    $links = @((Join-Path $missing.Path 'claude-code-sessions\account\dead-org'), (Join-Path $missing.Path 'claude-code-sessions\dead-account'))
    foreach ($link in $links) { cmd /c mklink /J "$link" "$gone" | Out-Null }
    [IO.Directory]::Delete($gone)
    try { $picked = (Get-CodeSessionStore -Target $missing).FullName } finally { foreach ($link in $links) { [IO.Directory]::Delete($link) } }
    Assert ($picked -eq $fallback) "a dead junction was picked as the store: $picked"
    Write-Output 'PASS: MSIX source/target, copy identity, shared transcript, duplicate preservation, classic and direct paths, unused profile.'
} finally {
    $env:LOCALAPPDATA = $originalLocal
    $resolved = [IO.Path]::GetFullPath($fixture)
    $tempPrefix = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') + '\'
    if (-not $resolved.StartsWith($tempPrefix, [StringComparison]::OrdinalIgnoreCase)) { throw 'Unexpected fixture path' }
    if (Test-Path -LiteralPath $resolved) {
        Get-ChildItem -LiteralPath $resolved -Recurse -File | ForEach-Object { Remove-Item -LiteralPath $_.FullName }
        Get-ChildItem -LiteralPath $resolved -Recurse -Directory | Sort-Object { $_.FullName.Length } -Descending | ForEach-Object { Remove-Item -LiteralPath $_.FullName }
        Remove-Item -LiteralPath $resolved
    }
}