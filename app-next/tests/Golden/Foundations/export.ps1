# Foundations: record text edits, profile paths and the chat list, as ClaudeSwitcher.ps1 gives them today. Temp folders only.
# Windows PowerShell reads a script without a BOM as ANSI, so non-ASCII text is built from char codes.
. (Join-Path $RepoRoot 'tests\_TestHelper.ps1')
. (Import-TestFunctions -Files @((Join-Path $RepoRoot 'ClaudeSwitcher.ps1')) -Names @('Set-JsonTopLevelString', 'Remove-JsonTopLevelKeys',
    'Get-FirstValue', 'Get-SessionActivity', 'Read-ChatHead', 'Get-ProfilePath', 'Test-Junction', 'Get-CodeSessionRoot', 'Get-CodeSessions'))

# ---- text edits: every sample, every key, byte for byte --------------------------------------------------------------------
$e = [string][char]0x00E9
$samples = New-Object Collections.Generic.List[string]
$samples.Add('{"title":"Old","cwd":"C:\\w","spawnedFrom":{"sessionId":"local_p","title":"inner"},"lastActivityAt":5}')
$samples.Add("{`r`n  `"sessionId`": `"local_a`",`r`n  `"remote`": { `"title`": `"not me`", `"list`": [1, `"}]`", {`"cwd`": 2}] },`r`n  `"title`": `"Caf$e \`"q\`" \\`",`r`n  `"cwd`": `"D:\\x`"`r`n}")
$samples.Add('{"turnOpenAt":2,"title":"first","lastTurnEdgeAt":3}')
$samples.Add('{"cwd":"x","turnOpenAt":null}')
$samples.Add('{"title":7,"cwd":["a"]}')
foreach ($f in @(Get-ChildItem -LiteralPath (Join-Path $RepoRoot 'tests\fixtures\rebuild') -Filter '*.jsonl' | Sort-Object Name)) {
    $line = @([IO.File]::ReadAllLines($f.FullName) | Where-Object { $_.StartsWith('{') })[0]
    if ($line) { $samples.Add($line) }
}
# local_broken01 is cut off in the middle of a string: Set-JsonTopLevelString throws on it (Core answers null), so there is nothing to compare
foreach ($f in @(Get-ChildItem -LiteralPath (Join-Path $RepoRoot 'app-next\tests\Fixtures\sessions') -Recurse -Filter 'local_*.json' | Where-Object { $_.Name -notlike 'local_broken*' } | Sort-Object FullName)) {
    $samples.Add([IO.File]::ReadAllText($f.FullName))
}
$newValue = 'New ' + $e + ' "t" \ <a> & ''b''' + "`n`t" + [char]0x2028 + [char]1
$removals = @(@('title'), @('cwd'), @('turnOpenAt', 'lastTurnEdgeAt'), @('title', 'cwd', 'spawnedFrom', 'remote'), @('type'))
$edits = @(foreach ($s in $samples) {
    foreach ($key in 'title', 'cwd', 'type') {
        [ordered]@{ input = $s; op = 'set'; keys = @($key); value = $newValue; result = (Set-JsonTopLevelString -Json $s -Key $key -Value $newValue) }
    }
    foreach ($keys in $removals) { [ordered]@{ input = $s; op = 'remove'; keys = @($keys); value = $null; result = (Remove-JsonTopLevelKeys -Json $s -Keys $keys) } }
})

# ---- paths and the chat list, on a temp layout; "~" stands for the temp root ------------------------------------------------
$tmp = New-TestTempDir
$savedLocal = $env:LOCALAPPDATA
try {
    $env:LOCALAPPDATA = Join-Path $tmp 'Local'
    $script:ProfileRoot = Join-Path $env:LOCALAPPDATA 'ClaudeProfiles'
    $script:ProfileDirPrefix = 'ClaudeProfile-'
    $script:DefaultName = 'Default'
    $cache = Join-Path $env:LOCALAPPDATA 'Packages\Claude_test\LocalCache'
    $script:DefaultProfilePath = Join-Path $cache 'Roaming\Claude'
    $script:ClaudeApp = [pscustomobject]@{ Kind = 'Msix'; DefaultProfilePath = $script:DefaultProfilePath }
    $rel = { param($p) if ($p) { $p.Replace($tmp, '~') } else { $p } }
    $dirs = @('ClaudeProfiles\Busy', 'ClaudeProfile-Busy\ChromeNativeHost', 'ClaudeProfile-Moved', 'ClaudeProfiles\Moved', 'ClaudeProfile-Cached\claude-code-sessions',
        'Packages\Claude_test\LocalCache\Local\ClaudeProfile-Cached\claude-code-sessions', 'Claude-Data\Claude_test\claude-code-sessions')
    foreach ($d in $dirs) { New-Item -ItemType Directory -Path (Join-Path $env:LOCALAPPDATA $d) -Force | Out-Null }
    [IO.File]::WriteAllText((Join-Path $env:LOCALAPPDATA 'ClaudeProfile-Moved\config.json'), '{}')
    $paths = @(foreach ($id in 'Default', 'Work', 'Busy', 'Moved', 'Cached') {
        $path = Get-ProfilePath -Id $id
        $root = Get-CodeSessionRoot -TargetProfile ([pscustomobject]@{ Path = $path; IsDefault = ($id -eq 'Default') })
        [ordered]@{ id = $id; path = (& $rel $path); sessions = (& $rel $root) }
    })

    $store = Join-Path $tmp 'list\claude-code-sessions'
    $records = @(
        @('a\o\local_aaaa0001-x.json', '{"title":" Spaced title ","cwd":"C:\\work\\proj","lastActivityAt":1796830000000,"spawnedFrom":{"sessionId":"local_p"}}', 10),
        @('a\o\local_bbbb0002-x.json', '{"name":"Named","workingDirectory":"D:\\a\\Scratch-Workspaces\\x","forkedFromSessionId":"local_aaaa0001-x","lastActivityAt":9}', 30),
        @('a\o\local_cccc0003-x.json', 'broken', 20),
        @('b\o2\local_aaaa0001-x.json', '{"title":"Older copy"}', 5),
        @('b\o2\local_dddd0004-x.json', '{"summary":"From summary","folder":"E:\\f\\leaf\\"}', 40)
    )
    $base = [datetime]::SpecifyKind([datetime]'2026-12-01T00:00:00', 'Utc')
    foreach ($r in $records) {
        $file = Join-Path $store $r[0]
        New-Item -ItemType Directory -Path (Split-Path $file) -Force | Out-Null
        [IO.File]::WriteAllText($file, $r[1])
        [IO.File]::SetLastWriteTimeUtc($file, $base.AddMinutes($r[2]))
    }
    $chats = @(Get-CodeSessions -Source ([pscustomobject]@{ Path = (Join-Path $tmp 'list'); IsDefault = $false }) | ForEach-Object {
        # a missing spawnedFrom is "no output" in PowerShell, which ConvertTo-Json would write as {}
        $spawned = $null
        if ($_.SpawnedFrom) { $spawned = [string]$_.SpawnedFrom }
        [ordered]@{ id = $_.Id; account = $_.Account; org = $_.Org; title = $_.Title; folder = $_.Folder; parent = $_.Parent; spawnedFrom = $spawned; activity = $_.Activity }
    })
    $list = [ordered]@{ records = @($records | ForEach-Object { [ordered]@{ file = $_[0]; text = $_[1]; minutes = $_[2] } }); chats = $chats }
} finally {
    $env:LOCALAPPDATA = $savedLocal
    Remove-TestTempDir $tmp
}

# ---- the backups index line, with the temp root and the clock replaced -------------------------------------------------------
. (Join-Path $RepoRoot 'src\Harness.SafeWrite.ps1')
$tmp = New-TestTempDir
try {
    $script:SwitcherHome = Join-Path $tmp 'home'
    $file = Join-Path $tmp ('work\' + [char]0x0110 + [char]0x1EC1 + ' ' + [char]0x00E1 + "n's.json")
    [void](Write-FileSafe -Path $file -Text 'one' -Op 'golden')
    [void](Write-FileSafe -Path $file -Text 'two' -Op 'golden')
    $line = [IO.File]::ReadAllText((Join-Path $script:SwitcherHome 'backups\index.jsonl'), (New-Object Text.UTF8Encoding($false))).TrimEnd("`n")
    $line = $line.Replace($tmp.Replace('\', '\\'), '~') -replace '"at":"[^"]+"', '"at":"<at>"' -replace '\d{8}(?=\\\\golden-)', '<day>' -replace '(?<=golden-)\d{9}', '<time>'
    $index = @($line)
} finally { Remove-TestTempDir $tmp }

return [ordered]@{ edits = $edits; paths = $paths; chats = $list; index = $index }
