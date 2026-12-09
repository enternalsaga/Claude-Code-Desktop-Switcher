$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '_TestHelper.ps1')
$root = Split-Path $PSScriptRoot -Parent
. (Join-Path $root 'src\Harness.Core.ps1')
. (Join-Path $root 'src\Harness.Quota.ps1')

# Temp homes only. Nothing here reads the real .codex or the real Claude data folders, and nothing is written outside %TEMP%.
$fx = Join-Path $PSScriptRoot 'fixtures\quota'
$tmp = New-TestTempDir
# The switcher's own Get-CodeSessionRoot lives in ClaudeSwitcher.ps1; the reader only needs "<profile data dir>\claude-code-sessions".
function Get-CodeSessionRoot {
    param([Parameter(Mandatory)]$TargetProfile)
    if ($TargetProfile.PSObject.Properties['SessionRoot']) { return $TargetProfile.SessionRoot }   # a test can put the session root somewhere else
    return (Join-Path $TargetProfile.Path 'claude-code-sessions')
}
function New-CodexHome($name, $fixture, $day = '2026\12\09') {
    $h = Join-Path $tmp "codex-$name"; $d = Join-Path $h "sessions\$day"; New-Item -ItemType Directory -Path $d -Force | Out-Null
    if ($fixture) { Copy-Item -LiteralPath (Join-Path $fx $fixture) -Destination (Join-Path $d "rollout-2026-12-09T15-00-00-$name.jsonl") }
    return $h
}
function New-CodexProfile($home2, $id = 'Default') { [pscustomobject]@{ Harness = 'codex'; Id = $id; Name = $id; IsDefault = ($id -eq 'Default'); CodexHome = $home2 } }
function New-ClaudeHome($name, $fixture) {
    $p = Join-Path $tmp "claude-$name"; New-Item -ItemType Directory -Path $p -Force | Out-Null
    if ($fixture) { Copy-Item -LiteralPath (Join-Path $fx $fixture) -Destination (Join-Path $p 'plan-usage-history.json') }
    return [pscustomobject]@{ Harness = 'claude'; Id = $name; Name = $name; IsDefault = $false; Path = $p }
}
function Iso($seconds) { [DateTimeOffset]::FromUnixTimeSeconds($seconds).UtcDateTime.ToString('yyyy-MM-ddTHH:mm:ssZ') }
$capturedCodex = [datetime]::SpecifyKind([datetime]'2026-12-09T15:20:00', 'Utc')
$capturedClaude = [DateTimeOffset]::FromUnixTimeMilliseconds(1796831265481).UtcDateTime
try {
    # ---------------------------------------------------------------- Task 1: Codex
    $p = New-CodexProfile (New-CodexHome 'ok' 'codex-rollout-ok.jsonl')
    $q = Get-ProfileQuota -Harness codex -Profile $p -Now $capturedCodex.AddMinutes(1)
    Assert ($q.harness -eq 'codex' -and $q.profileId -eq 'Default' -and $q.source -eq 'codex-rollout') "reads windows: source ($($q | ConvertTo-Json -Compress -Depth 4))"
    Assert ($q.fiveHour.usedPercent -eq 25 -and $q.fiveHour.resetsAt -eq (Iso 1796842289) -and $q.sevenDay.usedPercent -eq 50 -and $q.sevenDay.resetsAt -eq (Iso 1796915585)) "reads windows: the LAST token_count wins, resets_at becomes ISO-8601 UTC ($($q | ConvertTo-Json -Compress -Depth 4))"
    Assert ($q.capturedAt -eq '2026-12-09T15:20:00Z' -and $q.stale -eq $false) 'capturedAt is the time of that line; before the reset it is not stale'
    Assert (@($q.PSObject.Properties.Name) -join ',' -eq 'harness,profileId,source,capturedAt,fiveHour,sevenDay,stale,note') 'the contract fields, in order'

    $q = Get-ProfileQuota -Harness codex -Profile (New-CodexProfile (New-CodexHome 'swapped' 'codex-rollout-swapped.jsonl')) -Now $capturedCodex
    Assert ($q.fiveHour.usedPercent -eq 25 -and $q.sevenDay.usedPercent -eq 50) 'swapped windows: mapped by window_minutes (300 / 10080), not by position'

    $q = Get-ProfileQuota -Harness codex -Profile (New-CodexProfile (New-CodexHome 'partial' 'codex-rollout-partial.jsonl')) -Now $capturedCodex
    Assert ($q.source -eq 'codex-rollout' -and $q.fiveHour.usedPercent -eq 25 -and $q.sevenDay.usedPercent -eq 50) "partial line: the half-written last token_count is skipped, the previous complete one is used ($($q | ConvertTo-Json -Compress -Depth 4))"

    $q = Get-ProfileQuota -Harness codex -Profile (New-CodexProfile (New-CodexHome 'nulllim' 'codex-rollout-null-limits.jsonl')) -Now $capturedCodex
    Assert ($q.source -eq 'codex-rollout' -and $null -eq $q.fiveHour -and $null -eq $q.sevenDay -and $q.note -eq 'no rate limits (API key?)') "null limits: both windows null with a note ($($q | ConvertTo-Json -Compress -Depth 4))"

    $q = Get-ProfileQuota -Harness codex -Profile (New-CodexProfile (New-CodexHome 'empty' $null)) -Now $capturedCodex
    Assert ($q.source -eq 'none' -and $q.note -eq 'no turn yet' -and $null -eq $q.fiveHour -and $null -eq $q.sevenDay) 'no rollout: source none, "no turn yet"'
    $q = Get-ProfileQuota -Harness codex -Profile (New-CodexProfile (Join-Path $tmp 'codex-does-not-exist')) -Now $capturedCodex
    Assert ($q.source -eq 'none') 'no CODEX_HOME at all: source none, no exception'

    $okProfile = New-CodexProfile (New-CodexHome 'stale' 'codex-rollout-ok.jsonl')
    Assert ((Get-ProfileQuota -Harness codex -Profile $okProfile -Now ([DateTimeOffset]::FromUnixTimeSeconds(1796842288).UtcDateTime)).stale -eq $false) 'one second before the 5-hour reset: not stale'
    $q = Get-ProfileQuota -Harness codex -Profile $okProfile -Now ([DateTimeOffset]::FromUnixTimeSeconds(1796842290).UtcDateTime)
    Assert ($q.stale -eq $true -and $q.fiveHour.usedPercent -eq 25) 'stale after reset: the 5-hour window has reset since the reading, stale is true and the value is still given'

    # the newest day folder that holds a plain rollout wins; a day that holds only .zst is skipped
    $home3 = New-CodexHome 'days' 'codex-rollout-ok.jsonl' '2026\12\08'
    $d9 = Join-Path $home3 'sessions\2026\12\09'; New-Item -ItemType Directory -Path $d9 -Force | Out-Null; Set-Content -LiteralPath (Join-Path $d9 'rollout-x.jsonl.zst') -Value 'z'
    $found = Find-CodexNewestRollout -CodexHome $home3
    Assert ($found -and $found.FullName -like '*\2026\12\08\rollout-*.jsonl') "Find-CodexNewestRollout skips a day with only .zst: $($found.FullName)"
    $d10 = Join-Path $home3 'sessions\2026\12\10'; New-Item -ItemType Directory -Path $d10 -Force | Out-Null; Copy-Item (Join-Path $fx 'codex-rollout-swapped.jsonl') (Join-Path $d10 'rollout-newer.jsonl')
    $found = Find-CodexNewestRollout -CodexHome $home3
    Assert ($found.FullName -like '*\2026\12\10\rollout-newer.jsonl') 'a newer day folder is found at the next call (the cache follows the day folder time)'
    Assert ($null -eq (Find-CodexNewestRollout -CodexHome (Join-Path $tmp 'nowhere'))) 'no home: $null'

    # the file keeps growing between calls: the reader sees the new last line
    $grow = New-CodexHome 'grow' 'codex-rollout-ok.jsonl'; $gf = @(Get-ChildItem (Join-Path $grow 'sessions') -Recurse -Filter 'rollout-*.jsonl')[0].FullName
    $gp = New-CodexProfile $grow
    Assert ((Get-ProfileQuota -Harness codex -Profile $gp -Now $capturedCodex).fiveHour.usedPercent -eq 25) 'before the append'
    [IO.File]::AppendAllText($gf, '{"timestamp":"2026-12-09T15:30:00.000Z","ordinal":9,"type":"event_msg","payload":{"type":"token_count","info":null,"rate_limits":{"limit_id":"codex","primary":{"used_percent":31.0,"window_minutes":300,"resets_at":1796842289},"secondary":{"used_percent":52.0,"window_minutes":10080,"resets_at":1796915585}}}}' + "`n")
    Assert ((Get-ProfileQuota -Harness codex -Profile $gp -Now $capturedCodex).fiveHour.usedPercent -eq 31) 'after the append: the cache key (path, size, mtime) changed, so the new value is read'

    # a rollout larger than 256 KB: only the tail is read, and the answer is still right
    $big = New-CodexHome 'big' $null; $bf = Join-Path $big 'sessions\2026\12\09\rollout-big.jsonl'
    $filler = ('{"timestamp":"2026-12-09T14:00:00.000Z","ordinal":1,"type":"response_item","payload":{"type":"message","text":"' + ('x' * 900) + '"}}' + "`n") * 500
    [IO.File]::WriteAllText($bf, $filler + (Get-Content -LiteralPath (Join-Path $fx 'codex-rollout-ok.jsonl') -Raw))
    Assert ((Get-Item $bf).Length -gt 400KB -and (Get-ProfileQuota -Harness codex -Profile (New-CodexProfile $big) -Now $capturedCodex).fiveHour.usedPercent -eq 25) 'a 400 KB rollout: the tail has the answer'

    # warm: 20 calls, the average under 20 ms
    $null = Get-ProfileQuota -Harness codex -Profile $okProfile
    $sw = [Diagnostics.Stopwatch]::StartNew(); 1..20 | ForEach-Object { $null = Get-ProfileQuota -Harness codex -Profile $okProfile }; $sw.Stop()
    $avgCodex = $sw.Elapsed.TotalMilliseconds / 20
    Assert ($avgCodex -lt 20) "warm cache under 20 ms (codex): $([Math]::Round($avgCodex, 2)) ms"

    # ---------------------------------------------------------------- Task 2: Claude
    $c = Get-ProfileQuota -Harness claude -Profile (New-ClaudeHome 'newest' 'plan-usage-history.json') -Now $capturedClaude.AddMinutes(2)
    Assert ($c.source -eq 'claude-desktop-history' -and $c.harness -eq 'claude' -and $c.profileId -eq 'newest') "claude newest sample: source ($($c | ConvertTo-Json -Compress -Depth 4))"
    Assert ($c.fiveHour.usedPercent -eq 3 -and $c.sevenDay.usedPercent -eq 69 -and $null -eq $c.fiveHour.resetsAt -and $null -eq $c.sevenDay.resetsAt) 'claude newest sample: the sample with the largest t (not the last in the file), resetsAt null'
    Assert ($c.capturedAt -eq [DateTimeOffset]::FromUnixTimeMilliseconds(1796831265481).UtcDateTime.ToString('yyyy-MM-ddTHH:mm:ssZ') -and $c.stale -eq $false -and $c.note -eq '') 'capturedAt is the newest t, 2 minutes old is fresh, no note'

    $c = Get-ProfileQuota -Harness claude -Profile (New-ClaudeHome 'nosd' 'plan-usage-history-missing-sd.json') -Now $capturedClaude
    Assert ($c.fiveHour.usedPercent -eq 3 -and $null -eq $c.sevenDay) 'missing sd: sevenDay is null when no sample has it (never 0)'

    $c = Get-ProfileQuota -Harness claude -Profile (New-ClaudeHome 'nofh' 'plan-usage-history-missing-fh.json') -Now $capturedClaude
    $hhmm = [DateTimeOffset]::FromUnixTimeMilliseconds(1796827665481).LocalDateTime.ToString('HH:mm')
    Assert ($c.fiveHour.usedPercent -eq 12 -and $c.sevenDay.usedPercent -eq 67 -and $c.note -like "*5-hour value from $hhmm*") "fh from earlier sample: 12 taken from the sample one hour older, sd 67 from the newest, note names the time ($($c | ConvertTo-Json -Compress -Depth 4))"
    Assert ($c.capturedAt -eq [DateTimeOffset]::FromUnixTimeMilliseconds(1796831265481).UtcDateTime.ToString('yyyy-MM-ddTHH:mm:ssZ')) 'capturedAt stays the newest sample'

    $c = Get-ProfileQuota -Harness claude -Profile (New-ClaudeHome 'fhold' 'plan-usage-history-fh-too-old.json') -Now $capturedClaude
    Assert ($null -eq $c.fiveHour -and $c.sevenDay.usedPercent -eq 67) 'fh too old: the only fh is 6 h older than the newest sample, so fiveHour is null, not 0'

    $c = Get-ProfileQuota -Harness claude -Profile (New-ClaudeHome 'orgs' 'plan-usage-history-two-orgs.json') -Now $capturedClaude
    Assert ($c.fiveHour.usedPercent -eq 8 -and $c.sevenDay.usedPercent -eq 40 -and $c.note -like '*9999bbbb-0000-4000-8000-000000000002*') 'several orgs: the newest sample overall, its org in the note'

    $c = Get-ProfileQuota -Harness claude -Profile (New-ClaudeHome 'nofile' $null) -Now $capturedClaude
    Assert ($c.source -eq 'none' -and $c.note -eq 'Claude has not recorded usage yet' -and $null -eq $c.fiveHour -and $null -eq $c.sevenDay) 'no file: source none and the note'

    $cp = New-ClaudeHome 'fresh' 'plan-usage-history.json'
    Assert ((Get-ProfileQuota -Harness claude -Profile $cp -Now $capturedClaude.AddMinutes(14)).stale -eq $false -and (Get-ProfileQuota -Harness claude -Profile $cp -Now $capturedClaude.AddMinutes(16)).stale -eq $true) 'stale after 15 min: 14 minutes old is fresh, 16 is stale'

    $bad = New-ClaudeHome 'bad' $null; Set-Content -LiteralPath (Join-Path $bad.Path 'plan-usage-history.json') -Value '{ not json'
    $threw = $null; $c = $null; try { $c = Get-ProfileQuota -Harness claude -Profile $bad -Now $capturedClaude } catch { $threw = $_.Exception.Message }
    Assert (-not $threw -and $c.source -eq 'none') "never throws: bad JSON gives source none ($threw)"
    $empty = New-ClaudeHome 'emptysamples' $null; Set-Content -LiteralPath (Join-Path $empty.Path 'plan-usage-history.json') -Value '{"version":2,"samples":[]}'
    $c = Get-ProfileQuota -Harness claude -Profile $empty -Now $capturedClaude
    Assert ($c.source -eq 'none') 'no samples at all: source none'
    $threw = $null; try { $null = Get-ProfileQuota -Harness claude -Profile $null; $null = Get-ProfileQuota -Harness codex -Profile ([pscustomobject]@{}); $null = Get-ProfileQuota -Harness 'nonsense' -Profile $cp } catch { $threw = $_.Exception.Message }
    Assert (-not $threw) "never throws: a null profile, a profile without fields, an unknown harness ($threw)"

    # the history is not always next to the session root: Profile.Path, then the MSIX LocalCache copy of it
    $elsewhere = New-ClaudeHome 'elsewhere' 'plan-usage-history.json'; $elsewhere | Add-Member -NotePropertyName SessionRoot -NotePropertyValue (Join-Path $tmp 'redirected\claude-code-sessions')
    $c = Get-ProfileQuota -Harness claude -Profile $elsewhere -Now $capturedClaude
    Assert ($c.source -eq 'claude-desktop-history' -and $c.fiveHour.usedPercent -eq 3) 'profile path fallback: the session root is in another folder, the file only under Profile.Path: found'
    $savedLocal = $env:LOCALAPPDATA; $savedApp = $script:ClaudeApp
    try {
        $env:LOCALAPPDATA = Join-Path $tmp 'local'; $pkg = Join-Path $tmp 'pkg\LocalCache'
        New-Item -ItemType Directory -Path (Join-Path $pkg 'Local\ClaudeProfile-cache') -Force | Out-Null
        Copy-Item (Join-Path $fx 'plan-usage-history.json') (Join-Path $pkg 'Local\ClaudeProfile-cache\plan-usage-history.json')
        $script:ClaudeApp = [pscustomobject]@{ Kind = 'Msix'; DefaultProfilePath = (Join-Path $pkg 'Roaming\Claude') }
        $viaCache = [pscustomobject]@{ Harness = 'claude'; Id = 'cache'; Name = 'cache'; IsDefault = $false; Path = (Join-Path $env:LOCALAPPDATA 'ClaudeProfile-cache'); SessionRoot = (Join-Path $tmp 'nowhere\claude-code-sessions') }
        New-Item -ItemType Directory -Path $viaCache.Path -Force | Out-Null
        Assert ((Get-ProfileQuota -Harness claude -Profile $viaCache -Now $capturedClaude).source -eq 'claude-desktop-history') 'profile path fallback: the MSIX LocalCache copy of the profile folder is tried last'
    } finally { $env:LOCALAPPDATA = $savedLocal; $script:ClaudeApp = $savedApp }

    # the file the app rewrites: a new value is seen at the next call
    $live = New-ClaudeHome 'live' 'plan-usage-history.json'; $lf = Join-Path $live.Path 'plan-usage-history.json'
    Assert ((Get-ProfileQuota -Harness claude -Profile $live -Now $capturedClaude).fiveHour.usedPercent -eq 3) 'before the rewrite'
    Set-Content -LiteralPath $lf -Value '{"version":2,"samples":[{"t":1796831999000,"org":"o","u":{"fh":44,"sd":70}}]}'
    Assert ((Get-ProfileQuota -Harness claude -Profile $live -Now $capturedClaude).fiveHour.usedPercent -eq 44) 'after the rewrite: new size and mtime, new value'

    $null = Get-ProfileQuota -Harness claude -Profile $cp
    $sw = [Diagnostics.Stopwatch]::StartNew(); 1..20 | ForEach-Object { $null = Get-ProfileQuota -Harness claude -Profile $cp }; $sw.Stop()
    $avgClaude = $sw.Elapsed.TotalMilliseconds / 20
    Assert ($avgClaude -lt 20) "warm cache under 20 ms (claude): $([Math]::Round($avgClaude, 2)) ms"

    # ---------------------------------------------------------------- Antigravity and the batch
    $a = Get-ProfileQuota -Harness antigravity -Profile ([pscustomobject]@{ Harness = 'antigravity'; Id = 'app'; Name = 'Antigravity'; IsDefault = $true })
    Assert ($a.source -eq 'none' -and $a.note -eq 'not available' -and $null -eq $a.fiveHour -and $null -eq $a.sevenDay -and $a.profileId -eq 'app') 'antigravity none: "not available"'

    Reset-HarnessRegistry
    $cl1 = New-ClaudeHome 'Default' 'plan-usage-history.json'; $cl2 = New-ClaudeHome 'Work' $null
    $cx1 = New-CodexProfile (New-CodexHome 'b1' 'codex-rollout-ok.jsonl') 'Default'; $cx2 = New-CodexProfile (Join-Path $tmp 'codex-b2') 'P2'
    $ag1 = [pscustomobject]@{ Harness = 'antigravity'; Id = 'app'; Name = 'Antigravity'; IsDefault = $true }
    $mk = { param($name, $profiles) $null = $name; $ps = $profiles; @{ Detect = { @{ Installed = $true } }; GetProfiles = { $ps }.GetNewClosure(); Launch = { }; ListChats = { @() }; Export = { }; ImportHandoff = { } } }
    Register-Harness -Name 'claude' -Adapter (& $mk 'claude' @($cl1, $cl2))
    Register-Harness -Name 'codex' -Adapter (& $mk 'codex' @($cx1, $cx2))
    Register-Harness -Name 'antigravity' -Adapter (& $mk 'antigravity' @($ag1))
    $all = Get-ProfileQuotas -Now $capturedClaude
    $keys = @($all.Keys | Sort-Object)
    Assert (($keys -join ',') -ceq 'antigravity|app,claude|Default,claude|Work,codex|Default,codex|P2') "batch keys: <harness>|<profileId> for every profile ($($keys -join ','))"
    Assert ($all['claude|Default'].fiveHour.usedPercent -eq 3 -and $all['claude|Work'].source -eq 'none' -and $all['codex|Default'].fiveHour.usedPercent -eq 25 -and $all['codex|P2'].source -eq 'none' -and $all['antigravity|app'].note -eq 'not available') 'batch values match the single calls'
    Register-Harness -Name 'codex' -Adapter @{ Detect = { @{ Installed = $true } }; GetProfiles = { throw 'profiles unreadable' }; Launch = { }; ListChats = { @() }; Export = { }; ImportHandoff = { } }
    $threw = $null; $all2 = $null; try { $all2 = Get-ProfileQuotas -Now $capturedClaude } catch { $threw = $_.Exception.Message }
    Assert (-not $threw -and $all2.ContainsKey('claude|Default') -and -not $all2.ContainsKey('codex|Default')) "never throws: a harness whose profiles cannot be listed is left out ($threw)"
    # given profiles, no listing: the UI passes what it already holds, so GetProfiles (which asks Windows for processes) is never called
    Register-Harness -Name 'claude' -Adapter @{ Detect = { @{ Installed = $true } }; GetProfiles = { throw 'must not be called' }; Launch = { }; ListChats = { @() }; Export = { }; ImportHandoff = { } }
    Register-Harness -Name 'codex' -Adapter @{ Detect = { @{ Installed = $true } }; GetProfiles = { throw 'must not be called' }; Launch = { }; ListChats = { @() }; Export = { }; ImportHandoff = { } }
    $threw = $null; $given = $null; try { $given = Get-ProfileQuotas -Now $capturedClaude -Profiles @{ claude = @($cl1); codex = @($cx1); antigravity = @($ag1) } } catch { $threw = $_.Exception.Message }
    Assert (-not $threw -and (@($given.Keys | Sort-Object) -join ',') -ceq 'antigravity|app,claude|Default,codex|Default' -and $given['codex|Default'].fiveHour.usedPercent -eq 25) "given profiles, no listing: results for the profiles given, no exception ()"
    Reset-HarnessRegistry
} finally {
    Remove-TestTempDir $tmp
}
Write-Output ('Quota.Tests: OK (warm average: codex {0} ms, claude {1} ms)' -f [Math]::Round($avgCodex, 2), [Math]::Round($avgClaude, 2))
