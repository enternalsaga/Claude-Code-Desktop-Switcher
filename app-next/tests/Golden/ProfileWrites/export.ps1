# Profile writes: name checks, labels, delete and the one-time move, as the PowerShell app does them, in a temp LocalAppData.
# No real profile folder, shortcut or process is touched. ASCII only ([char] for the rest).
. (Join-Path $RepoRoot 'tests\_TestHelper.ps1')
$source = Join-Path $RepoRoot 'ClaudeSwitcher.ps1'
. (Import-TestFunctions -Files @($source) -Names @('Get-Setting', 'Set-Setting', 'Test-Junction', 'Get-ProfilePath', 'Get-ProfileLabels', 'Set-ProfileLabel',
    'Get-ProfileList', 'Resolve-ClaudeProfile', 'Test-ProfileName', 'Get-NextAccountName', 'Remove-ClaudeProfile', 'Move-LegacyProfileFolder'))
$script:Running = @{}
function Get-RunningProfileMap { return $script:Running }
function Get-LastUsed { param($Path) return $null }
function Remove-ProfileShortcuts { param($Label) }

$tmp = New-TestTempDir
$originalLocal = $env:LOCALAPPDATA
try {
    $local = Join-Path $tmp 'Local'
    $env:LOCALAPPDATA = $local
    $script:ProfileDirPrefix = 'ClaudeProfile-'; $script:DefaultName = 'Default'
    $script:ProfileRoot = Join-Path $local 'ClaudeProfiles'
    $script:SettingsPath = Join-Path $script:ProfileRoot 'settings.json'
    $script:IconDir = Join-Path $script:ProfileRoot '.switcher\icons'
    $script:LogPath = Join-Path $tmp 'switcher-error.log'
    $cache = Join-Path $local 'Packages\Claude_test\LocalCache'
    $script:ClaudeApp = [pscustomobject]@{ Kind = 'Msix'; DefaultProfilePath = (Join-Path $cache 'Roaming\Claude') }
    $script:DefaultProfilePath = $script:ClaudeApp.DefaultProfilePath

    # d = folder, f = file (content is the relative path)
    $seed = @('d|ClaudeProfiles\.switcher\icons', 'f|ClaudeProfiles\.switcher\icons\Work.ico', 'f|ClaudeProfiles\.switcher\icons\Work-W.ico', 'f|ClaudeProfiles\.switcher\icons\Work2.ico',
        'f|ClaudeProfile-Work\config.json', 'f|ClaudeProfile-Work\Cache\data', 'f|ClaudeProfiles\Personal\config.json', 'f|ClaudeProfiles\Busy\config.json',
        'd|ClaudeProfile-Busy\ChromeNativeHost', 'f|ClaudeProfiles\Blocked\config.json', 'f|ClaudeProfile-Blocked\keep.txt', 'f|ClaudeProfiles\Running\config.json',
        'f|ClaudeProfiles\Stranded\config.json', 'f|Packages\Claude_test\LocalCache\Local\ClaudeProfiles\Personal\claude-code-sessions\a.json',
        'd|Packages\Claude_test\LocalCache\Local\ClaudeProfiles\Stranded\claude-code-sessions', 'd|Packages\Claude_test\LocalCache\Local\ClaudeProfile-Stranded',
        'd|Packages\Claude_test\LocalCache\Roaming\Claude')
    foreach ($s in $seed) {
        $kind, $rel = $s.Split('|')
        $path = Join-Path $local $rel
        if ($kind -eq 'd') { New-Item -ItemType Directory -Path $path -Force | Out-Null }
        else { New-Item -ItemType Directory -Path (Split-Path $path) -Force | Out-Null; [IO.File]::WriteAllText($path, $rel) }
    }

    function Get-Tree([string]$Dir, [string]$Shown) {
        foreach ($e in @(Get-ChildItem -LiteralPath $Dir -Force)) {
            $name = $(if ($Shown) { "$Shown\$($e.Name)" } else { $e.Name })
            if ($e.Attributes -band [IO.FileAttributes]::ReparsePoint) { "$name ->" }
            elseif ($e.PSIsContainer) { "$name\"; Get-Tree $e.FullName $name }
            else { $name }
        }
    }
    function Get-Sorted { $a = [string[]]@(Get-Tree $local '' | Where-Object { $_ -notlike '*settings.json*' });[Array]::Sort($a, [StringComparer]::OrdinalIgnoreCase); $a }
    function Get-Labels { $m = [ordered]@{}; $l = Get-ProfileLabels; foreach ($k in @($l.Keys | Sort-Object)) { $m[$k] = $l[$k] }; $m }

    $d = [string][char]0x110 + [char]0x1EC1
    $labelSteps = @(@('Work', "$d an"), @('Personal', 'Home'), @('work', 'Job'), @('Personal', 'Personal'), @('Busy', '  '), @('Running', 'running'), @('Default', 'Main'))
    $labels = @(foreach ($s in $labelSteps) { Set-ProfileLabel -Id $s[0] -Label $s[1]; [ordered]@{ id = $s[0]; label = $s[1]; labels = (Get-Labels) } })

    $names = @('', '   ', 'a\b', 'a/b', 'a:b', 'a*b', 'a?b', 'a"b', 'a<b', 'a|b', "a`tb", '.hidden', 'end.', 'end ', ' lead', 'CON', 'con.txt', 'Com1', 'COM10', 'LPT9', 'NUL', 'console',
        ('x' * 40), ('x' * 41), 'Add account', 'add Account', 'Work', 'WORK', 'Job', 'job', 'Main', 'Default', 'Personal', 'Busy', 'Fresh', "$d an", 'Account 2')
    $checks = @(foreach ($n in $names) {
        foreach ($except in '', 'Work') {
            $why = Test-ProfileName -Name $n -ExceptId $except
            if ($why) { $why = $why.Replace($local, '~') }
            [ordered]@{ name = $n; except = $except; problem = $why }
        }
    })
    $next = @(Get-NextAccountName)
    New-Item -ItemType Directory -Path (Join-Path $local 'ClaudeProfile-Account 2'), (Join-Path $local 'ClaudeProfiles\Account 3') -Force | Out-Null
    $next += Get-NextAccountName
    Remove-Item -LiteralPath (Join-Path $local 'ClaudeProfile-Account 2'), (Join-Path $local 'ClaudeProfiles\Account 3') -Force

    # ---- the one-time move ----
    $script:Running = @{ (Join-Path $local 'ClaudeProfiles\Running') = 42 }
    Move-LegacyProfileFolder
    $logged = @(Get-Content -LiteralPath $script:LogPath | ForEach-Object { ($_ -replace '^\[[^\]]*\] ', '').Replace($local, '~') } | Sort-Object)
    $moved = [ordered]@{ tree = @(Get-Sorted); log = $logged }

    # ---- delete: the Default one, a running one, then a moved one with its junction and icons ----
    $script:Running = @{ (Join-Path $local 'ClaudeProfile-Busy') = 7 }
    $removals = @(foreach ($id in 'Default', 'Busy', 'Work', 'Personal') {
        $target = Resolve-ClaudeProfile -Name $id -SkipStatus
        $target = @(Get-ProfileList -SkipStatus | Where-Object { $_.Id -eq $id })[0]
        $why = $null
        try { Remove-ClaudeProfile -Target $target } catch { $why = $_.Exception.Message }
        [ordered]@{ id = $id; problem = $why; labels = (Get-Labels) }
    })
    $removed = [ordered]@{ cases = $removals; tree = @(Get-Sorted) }
} finally {
    $env:LOCALAPPDATA = $originalLocal
    # junctions first: Windows PowerShell can follow them when it removes a tree
    Get-ChildItem -LiteralPath (Join-Path $tmp 'Local\ClaudeProfiles') -Force -ErrorAction SilentlyContinue |
        Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint } | ForEach-Object { [IO.Directory]::Delete($_.FullName, $false) }
    Remove-TestTempDir $tmp
}

return [ordered]@{ seed = $seed; labels = $labels; names = $checks; next = $next; moved = $moved; removed = $removed }
