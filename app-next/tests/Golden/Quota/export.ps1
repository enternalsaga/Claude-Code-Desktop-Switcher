# Quota: Get-ProfileQuota of Harness.Quota.ps1 on the Pester fixtures, with a fixed clock. Temp folders only.
# The "value from <local time>" notes depend on the time zone, so the time is written as <time>.
. (Join-Path $RepoRoot 'tests\_TestHelper.ps1')
. (Join-Path $RepoRoot 'src\Harness.Core.ps1')
. (Join-Path $RepoRoot 'src\Harness.Quota.ps1')

$fx = Join-Path $RepoRoot 'tests\fixtures\quota'
$tmp = New-TestTempDir
try {
    $codexNow = [datetime]::SpecifyKind([datetime]'2026-12-09T15:20:00', 'Utc')
    $claudeNow = [DateTimeOffset]::FromUnixTimeMilliseconds(1796831265481).UtcDateTime
    $window = { param($w) if (-not $w) { return $null }; [ordered]@{ usedPercent = $w.usedPercent; resetsAt = $w.resetsAt } }
    $result = { param($q) [ordered]@{ harness = $q.harness; profileId = $q.profileId; source = $q.source; capturedAt = $q.capturedAt
        fiveHour = (& $window $q.fiveHour); sevenDay = (& $window $q.sevenDay); stale = $q.stale
        note = ($q.note -replace 'value from [0-9: -]+', 'value from <time>') } }

    $all = [ordered]@{}
    foreach ($case in 'ok', 'swapped', 'partial', 'null-limits') {
        $codexHome = Join-Path $tmp "codex-$case"; $day = Join-Path $codexHome 'sessions\2026\12\09'
        New-Item -ItemType Directory -Path $day -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $fx "codex-rollout-$case.jsonl") -Destination (Join-Path $day "rollout-$case.jsonl")
        $all["codex-$case"] = (& $result (Get-ProfileQuota -Harness codex -Profile ([pscustomobject]@{ Id = $case; CodexHome = $codexHome }) -Now $codexNow))
    }
    foreach ($case in '', '-missing-fh', '-missing-sd', '-fh-too-old', '-two-orgs') {
        $path = Join-Path $tmp "claude$case"; New-Item -ItemType Directory -Path $path -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $fx "plan-usage-history$case.json") -Destination (Join-Path $path 'plan-usage-history.json')
        $all["claude$case"] = (& $result (Get-ProfileQuota -Harness claude -Profile ([pscustomobject]@{ Id = "claude$case"; Path = $path }) -Now $claudeNow))
    }
} finally { Remove-TestTempDir $tmp }

return [ordered]@{ quota = $all }
