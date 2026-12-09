# Harness.Quota.ps1 - the 5-hour and weekly quota of every profile, read from files on this machine (no network).
#   codex   : the last token_count line of the newest Codex rollout (its rate_limits).
#   claude  : plan-usage-history.json, which Claude Desktop keeps per profile (about one sample every 270 s while it runs).
#   antigravity : nothing is recorded, so source 'none'.
# Read only: nothing is written into Claude or Codex data. Nothing here throws; a profile that cannot be read gives source 'none'.
# Results are cached by (path, size, mtime) so a refresh of the profile list costs a few milliseconds. Needs Harness.Core.ps1 only for
# Get-Harnesses (used by Get-ProfileQuotas); Get-CodeSessionRoot of ClaudeSwitcher.ps1 is used when it exists. ASCII only.

$script:QuotaFileCache = @{}
$script:QuotaDayCache = @{}
$script:QuotaClaudeStaleMinutes = 15
$script:QuotaCodexTailBytes = 262144

function Get-QuotaIsoUtc { param([datetime]$Utc) return $Utc.ToString('yyyy-MM-ddTHH:mm:ssZ') }

function ConvertFrom-QuotaUnixSeconds {
    param($Seconds)
    if ($null -eq $Seconds -or $Seconds -isnot [ValueType]) { return $null }
    try { return (Get-QuotaIsoUtc ([DateTimeOffset]::FromUnixTimeSeconds([long]$Seconds).UtcDateTime)) } catch { return $null }
}

function ConvertFrom-QuotaUnixMs {
    param($Ms)
    if ($null -eq $Ms -or $Ms -isnot [ValueType]) { return $null }
    try { return (Get-QuotaIsoUtc ([DateTimeOffset]::FromUnixTimeMilliseconds([long]$Ms).UtcDateTime)) } catch { return $null }
}

# One window of the result: @{ usedPercent; resetsAt }. $null when the percent is not a number.
function New-QuotaWindow {
    param($Percent, $ResetsAt = $null)
    if ($null -eq $Percent -or $Percent -isnot [ValueType]) { return $null }
    return @{ usedPercent = [double]$Percent; resetsAt = $ResetsAt }
}

# The result every caller gets. Field order is part of the contract.
function New-ProfileQuotaResult {
    param([string]$Harness, [string]$ProfileId, [string]$Source = 'none', $CapturedAt = $null, $FiveHour = $null, $SevenDay = $null, [bool]$Stale = $false, [string]$Note = '')
    return [pscustomobject][ordered]@{ harness = $Harness; profileId = $ProfileId; source = $Source; capturedAt = $CapturedAt; fiveHour = $FiveHour; sevenDay = $SevenDay; stale = $Stale; note = $Note }
}

# Parsed content of a file, remembered while its size and write time stay the same. $Reader gets the path.
function Get-QuotaCached {
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][scriptblock]$Reader)
    $fi = New-Object IO.FileInfo $Path
    $sig = '{0}|{1}' -f $fi.Length, $fi.LastWriteTimeUtc.Ticks
    $hit = $script:QuotaFileCache[$Path]
    if ($hit -and $hit.Sig -eq $sig) { return $hit.Value }
    $value = & $Reader $Path
    $script:QuotaFileCache[$Path] = @{ Sig = $sig; Value = $value }
    return $value
}

# ---- Codex -------------------------------------------------------------------------------------------------------------------

# Subfolders of a folder whose names are all digits, highest first.
function Get-QuotaNumberedDirs {
    param([string]$Path, [string]$Pattern)
    if (-not [IO.Directory]::Exists($Path)) { return @() }
    return @((New-Object IO.DirectoryInfo $Path).GetDirectories() | Where-Object { $_.Name -match $Pattern } | Sort-Object { [int]$_.Name } -Descending)
}

# The newest plain rollout-*.jsonl of a CODEX_HOME: sessions\YYYY\MM\DD, newest day first, the first day that holds one. The answer is
# remembered while the time of that day folder stays the same (a new rollout changes it); the file itself is looked at again each time.
function Find-CodexNewestRollout {
    param([Parameter(Mandatory)][string]$CodexHome)
    $sessions = Join-Path $CodexHome 'sessions'
    foreach ($y in (Get-QuotaNumberedDirs $sessions '\A\d{4}\z')) {
        foreach ($m in (Get-QuotaNumberedDirs $y.FullName '\A\d{2}\z')) {
            foreach ($d in (Get-QuotaNumberedDirs $m.FullName '\A\d{2}\z')) {
                $cached = $script:QuotaDayCache[$CodexHome]
                if ($cached -and $cached.Day -eq $d.FullName -and $cached.Ticks -eq $d.LastWriteTimeUtc.Ticks -and [IO.File]::Exists($cached.File)) { return (New-Object IO.FileInfo $cached.File) }
                $file = @($d.GetFiles('rollout-*.jsonl') | Where-Object { $_.Name -like 'rollout-*.jsonl' } | Sort-Object LastWriteTimeUtc -Descending)[0]
                if ($file) { $script:QuotaDayCache[$CodexHome] = @{ Day = $d.FullName; Ticks = $d.LastWriteTimeUtc.Ticks; File = $file.FullName }; return $file }
            }
        }
    }
    return $null
}

# The last 256 KB of a file as text; the first line may be cut and is dropped by the parser later.
function Read-QuotaTail {
    param([string]$Path, [int]$Bytes)
    $fs = [IO.File]::Open($Path, [IO.FileMode]::Open, [IO.FileAccess]::Read, ([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
    try {
        $n = [int][Math]::Min($Bytes, $fs.Length); [void]$fs.Seek(-$n, [IO.SeekOrigin]::End)
        $buf = New-Object byte[] $n; $got = 0
        while ($got -lt $n) { $r = $fs.Read($buf, $got, $n - $got); if ($r -le 0) { break }; $got += $r }
        return [Text.Encoding]::UTF8.GetString($buf, 0, $got)
    } finally { $fs.Dispose() }
}

# @{ capturedAt; fiveHour; sevenDay; note } from the last token_count line that parses. Windows are told apart by window_minutes
# (300 = 5 hours, 10080 = 7 days), never by position. A last line that is cut off is skipped, so the previous complete one is used.
function Read-CodexRolloutQuota {
    param([Parameter(Mandatory)][string]$Path)
    return (Get-QuotaCached -Path $Path -Reader {
        param($p)
        $lines = @((Read-QuotaTail -Path $p -Bytes $script:QuotaCodexTailBytes) -split "`n")
        for ($i = $lines.Count - 1; $i -ge 0; $i--) {
            $line = $lines[$i]
            if (-not $line.Contains('"token_count"')) { continue }
            $o = $null; try { $o = $line | ConvertFrom-Json } catch { continue }
            if ($o.type -ne 'event_msg' -or $o.payload.type -ne 'token_count') { continue }
            $at = $null; try { $at = Get-QuotaIsoUtc ([DateTimeOffset]::Parse([string]$o.timestamp).UtcDateTime) } catch { $at = Get-QuotaIsoUtc ((Get-Item -LiteralPath $p).LastWriteTimeUtc) }
            $rl = $o.payload.rate_limits
            if ($null -eq $rl) { return @{ capturedAt = $at; fiveHour = $null; sevenDay = $null; note = 'no rate limits (API key?)' } }
            $out = @{ capturedAt = $at; fiveHour = $null; sevenDay = $null; note = '' }
            foreach ($w in @($rl.primary, $rl.secondary)) {
                if ($null -eq $w) { continue }
                $win = New-QuotaWindow $w.used_percent (ConvertFrom-QuotaUnixSeconds $w.resets_at)
                if ($w.window_minutes -eq 300) { $out.fiveHour = $win } elseif ($w.window_minutes -eq 10080) { $out.sevenDay = $win }
            }
            return $out
        }
        return $null
    })
}

# ---- Claude ------------------------------------------------------------------------------------------------------------------

# The folders that may hold plan-usage-history.json for a profile, best first: the parent of the session root (the rules of
# Get-CodeSessionRoot), the profile folder itself, and the MSIX LocalCache copy of the profile folder.
function Get-ClaudeUsageHistoryDirs {
    param([Parameter(Mandatory)]$Profile)
    $dirs = New-Object Collections.Generic.List[string]
    if (Get-Command Get-CodeSessionRoot -CommandType Function -ErrorAction SilentlyContinue) { try { $dirs.Add((Split-Path -Parent (Get-CodeSessionRoot -TargetProfile $Profile))) } catch { } }
    if ($Profile.PSObject.Properties['Path'] -and $Profile.Path) {
        $dirs.Add([string]$Profile.Path)
        $app = $script:ClaudeApp; $local = $env:LOCALAPPDATA
        if ($app -and $app.Kind -eq 'Msix' -and $app.DefaultProfilePath -and $local -and ([string]$Profile.Path).StartsWith($local.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
            $cache = Split-Path (Split-Path ([string]$app.DefaultProfilePath) -Parent) -Parent
            $dirs.Add((Join-Path (Join-Path $cache 'Local') ([string]$Profile.Path).Substring($local.TrimEnd('\').Length + 1)))
        }
    }
    return $dirs.ToArray()
}

# <profile data dir>\plan-usage-history.json: the first folder of Get-ClaudeUsageHistoryDirs that has it, or $null.
function Get-ClaudeUsageHistoryPath {
    param([Parameter(Mandatory)]$Profile)
    foreach ($d in (Get-ClaudeUsageHistoryDirs -Profile $Profile)) {
        if (-not $d) { continue }
        $file = Join-Path $d 'plan-usage-history.json'
        if ([IO.File]::Exists($file)) { return $file }
    }
    return $null
}

# One window of the newest sample: its value, or else the value of the newest earlier sample that has the key and is younger than the
# window (5 h, 7 days) counted from the newest sample. Never 0 for a missing value. Returns @{ Window; Note }.
function Get-QuotaHistoryWindow {
    param([Parameter(Mandatory)]$Newest, [Parameter(Mandatory)][array]$Samples, [Parameter(Mandatory)][string]$Key, [Parameter(Mandatory)][long]$MaxAgeMs, [Parameter(Mandatory)][string]$Label, [Parameter(Mandatory)][string]$TimeFormat)
    $has = { param($s) $s.u -and $s.u.PSObject.Properties[$Key] -and $s.u.$Key -is [ValueType] }
    if (& $has $Newest) { return @{ Window = (New-QuotaWindow $Newest.u.$Key); Note = '' } }
    $older = @($Samples | Where-Object { $_.t -lt $Newest.t -and ($Newest.t - $_.t) -lt $MaxAgeMs -and (& $has $_) } | Sort-Object t -Descending)[0]
    if (-not $older) { return @{ Window = $null; Note = '' } }
    $when = [DateTimeOffset]::FromUnixTimeMilliseconds([long]$older.t).LocalDateTime.ToString($TimeFormat)
    return @{ Window = (New-QuotaWindow $older.u.$Key); Note = "$Label value from $when" }
}

# @{ capturedAt; fiveHour; sevenDay; note } from the sample with the largest t. fh is the 5-hour use, sd the 7-day use; the history has
# no reset time, so resetsAt is $null. Throws on a file that is not the expected JSON (the caller turns that into source 'none').
function Read-ClaudeUsageHistory {
    param([Parameter(Mandatory)][string]$Path)
    return (Get-QuotaCached -Path $Path -Reader {
        param($p)
        $doc = [IO.File]::ReadAllText($p, [Text.Encoding]::UTF8) | ConvertFrom-Json
        $samples = @(@($doc.samples) | Where-Object { $_ -and $_.t -is [ValueType] })
        if (-not $samples.Count) { return $null }
        $newest = @($samples | Sort-Object t -Descending)[0]
        $five = Get-QuotaHistoryWindow -Newest $newest -Samples $samples -Key 'fh' -MaxAgeMs (5 * 3600000) -Label '5-hour' -TimeFormat 'HH:mm'
        $seven = Get-QuotaHistoryWindow -Newest $newest -Samples $samples -Key 'sd' -MaxAgeMs (7 * 86400000) -Label '7-day' -TimeFormat 'yyyy-MM-dd HH:mm'
        $notes = @($five.Note, $seven.Note) | Where-Object { $_ }
        if (@($samples | ForEach-Object { [string]$_.org } | Sort-Object -Unique).Count -gt 1) { $notes = @($notes) + @("org $($newest.org)") }
        return @{ capturedAt = (ConvertFrom-QuotaUnixMs $newest.t); fiveHour = $five.Window; sevenDay = $seven.Window; note = (@($notes) -join '; ') }
    })
}

# ---- the calls the UI makes ----------------------------------------------------------------------------------------------------

function Get-QuotaProfileId {
    param($Profile)
    if ($null -eq $Profile) { return '' }
    if ($Profile.PSObject.Properties['Id'] -and $Profile.Id) { return [string]$Profile.Id }
    if ($Profile.PSObject.Properties['Name'] -and $Profile.Name) { return [string]$Profile.Name }
    return ''
}

function Get-CodexProfileQuota {
    param($Profile, [string]$Id, [datetime]$Now)
    $none = { param($note) New-ProfileQuotaResult -Harness 'codex' -ProfileId $Id -Note $note }
    if (-not $Profile.CodexHome) { return (& $none 'no turn yet') }
    $file = Find-CodexNewestRollout -CodexHome ([string]$Profile.CodexHome)
    if (-not $file) { return (& $none 'no turn yet') }
    $r = Read-CodexRolloutQuota -Path $file.FullName
    if (-not $r) { return (& $none 'no turn yet') }
    $stale = $false
    foreach ($w in @($r.fiveHour, $r.sevenDay)) { if ($w -and $w.resetsAt -and [DateTimeOffset]::Parse($w.resetsAt).UtcDateTime -le $Now) { $stale = $true } }
    return (New-ProfileQuotaResult -Harness 'codex' -ProfileId $Id -Source 'codex-rollout' -CapturedAt $r.capturedAt -FiveHour $r.fiveHour -SevenDay $r.sevenDay -Stale $stale -Note $r.note)
}

function Get-ClaudeProfileQuota {
    param($Profile, [string]$Id, [datetime]$Now)
    $none = { param($note) New-ProfileQuotaResult -Harness 'claude' -ProfileId $Id -Note $note }
    $path = Get-ClaudeUsageHistoryPath -Profile $Profile
    if (-not $path) { return (& $none 'Claude has not recorded usage yet') }
    $r = $null
    try { $r = Read-ClaudeUsageHistory -Path $path } catch { return (& $none 'the usage history of Claude could not be read') }
    if (-not $r) { return (& $none 'Claude has not recorded usage yet') }
    $stale = ($Now - [DateTimeOffset]::Parse($r.capturedAt).UtcDateTime).TotalMinutes -gt $script:QuotaClaudeStaleMinutes
    return (New-ProfileQuotaResult -Harness 'claude' -ProfileId $Id -Source 'claude-desktop-history' -CapturedAt $r.capturedAt -FiveHour $r.fiveHour -SevenDay $r.sevenDay -Stale $stale -Note $r.note)
}

# The quota of one profile. Never throws, never uses the network. -Now is for tests (UTC).
function Get-ProfileQuota {
    param([Parameter(Mandatory)][string]$Harness, $Profile, [datetime]$Now = [DateTime]::UtcNow)
    $id = Get-QuotaProfileId $Profile
    try {
        switch ($Harness) {
            'codex' { return (Get-CodexProfileQuota -Profile $Profile -Id $id -Now $Now) }
            'claude' { return (Get-ClaudeProfileQuota -Profile $Profile -Id $id -Now $Now) }
            'antigravity' { return (New-ProfileQuotaResult -Harness $Harness -ProfileId $id -Note 'not available') }
            default { return (New-ProfileQuotaResult -Harness $Harness -ProfileId $id -Note 'not available') }
        }
    } catch { return (New-ProfileQuotaResult -Harness $Harness -ProfileId $id -Note 'the quota could not be read') }
}

# Every profile of every harness, as @{ '<harness>|<profileId>' = result }. Without -Profiles it lists the profiles itself through each
# registered harness (GetProfiles asks Windows for processes: it can take about 1 s, so call it from a background job or pass -Profiles);
# a harness whose profiles cannot be listed is left out. With -Profiles (@{ '<harness>' = @(profiles) }, what the UI already holds)
# nothing is listed and the call is as cheap as the readers.
function Get-ProfileQuotas {
    param([datetime]$Now = [DateTime]::UtcNow, [hashtable]$Profiles)
    $all = @{}
    $sources = New-Object Collections.Generic.List[object]
    if ($PSBoundParameters.ContainsKey('Profiles')) { foreach ($k in $Profiles.Keys) { $sources.Add(@{ Name = ([string]$k).ToLowerInvariant(); Profiles = @($Profiles[$k]) }) } }
    else {
        foreach ($h in @(Get-Harnesses)) { try { $sources.Add(@{ Name = $h.Name; Profiles = @(& $h.Adapter.GetProfiles) }) } catch { } }
    }
    foreach ($src in $sources) {
        foreach ($p in $src.Profiles) {
            $q = Get-ProfileQuota -Harness $src.Name -Profile $p -Now $Now
            $all['{0}|{1}' -f $src.Name, $q.profileId] = $q
        }
    }
    return $all
}
