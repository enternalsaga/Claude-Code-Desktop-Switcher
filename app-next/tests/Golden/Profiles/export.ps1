# Profiles: Get-ProfileList, Get-ProfileLabels and Get-LastUsed of ClaudeSwitcher.ps1 on a temp layout; "~" stands for the temp root.
# Windows PowerShell reads a script without a BOM as ANSI, so non-ASCII text is built from char codes.
. (Join-Path $RepoRoot 'tests\_TestHelper.ps1')
. (Import-TestFunctions -Files @((Join-Path $RepoRoot 'ClaudeSwitcher.ps1')) -Names @('Get-Setting', 'Test-Junction', 'Get-ProfilePath',
    'Get-ProfileLabels', 'Get-LastUsed', 'Get-ProfileList'))

$tmp = New-TestTempDir
$savedLocal = $env:LOCALAPPDATA
try {
    $env:LOCALAPPDATA = Join-Path $tmp 'Local'
    $script:ProfileRoot = Join-Path $env:LOCALAPPDATA 'ClaudeProfiles'
    $script:SettingsPath = Join-Path $script:ProfileRoot 'settings.json'
    $script:ProfileDirPrefix = 'ClaudeProfile-'
    $script:DefaultName = 'Default'
    $script:DefaultProfilePath = Join-Path $tmp 'Roaming\Claude'
    $vietnamese = 'C' + [char]0x00F4 + 'ng'
    foreach ($d in 'ClaudeProfile-work', 'ClaudeProfile-Alpha', "ClaudeProfile-$vietnamese", 'ClaudeProfileSwitcher', 'ClaudeProfiles\.switcher', 'ClaudeProfiles\Busy', 'ClaudeProfiles\work') {
        New-Item -ItemType Directory -Path (Join-Path $env:LOCALAPPDATA $d) -Force | Out-Null
    }
    [IO.File]::WriteAllText((Join-Path $env:LOCALAPPDATA 'ClaudeProfiles\Busy\config.json'), '{}')
    $settings = '{"Labels":{"Alpha":"First one","busy":"","Gone":"x"}}'
    [IO.File]::WriteAllText($script:SettingsPath, $settings)
    $base = [datetime]::SpecifyKind([datetime]'2026-12-01T08:00:00', 'Utc')
    [IO.File]::SetLastWriteTimeUtc((Join-Path $env:LOCALAPPDATA 'ClaudeProfiles\Busy\config.json'), $base)
    $files = @(@('ClaudeProfile-Alpha\Preferences', 1), @('ClaudeProfile-Alpha\Network\Cookies', 90), @('ClaudeProfile-work\window-state.json', 5), @('ClaudeProfile-work\other.txt', 500))
    foreach ($f in $files) {
        $file = Join-Path $env:LOCALAPPDATA $f[0]
        New-Item -ItemType Directory -Path (Split-Path $file) -Force | Out-Null
        [IO.File]::WriteAllText($file, '{}')
        [IO.File]::SetLastWriteTimeUtc($file, $base.AddMinutes($f[1]))
    }
    function Get-RunningProfileMap { return @{ (Join-Path $env:LOCALAPPDATA 'ClaudeProfile-Alpha') = 4242 } }
    $profiles = @(Get-ProfileList | ForEach-Object {
        $used = $null
        if ($_.LastUsed) { $used = $_.LastUsed.ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ') }
        [ordered]@{ id = $_.Id; name = $_.Name; path = $_.Path.Replace($tmp, '~'); isDefault = $_.IsDefault; pid = $_.Pid; lastUsed = $used }
    })
} finally {
    $env:LOCALAPPDATA = $savedLocal
    Remove-TestTempDir $tmp
}

return [ordered]@{ list = [ordered]@{ settings = $settings; profiles = $profiles } }
