$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '_TestHelper.ps1')
$root = Split-Path $PSScriptRoot -Parent
. (Import-TestFunctions -Files @((Join-Path $root 'ClaudeSwitcher.ps1')) -Names @('Get-Setting', 'Set-Setting'))

$dir = New-TestTempDir
try {
    $script:ProfileRoot = Join-Path $dir 'switcher'
    $script:SettingsPath = Join-Path $script:ProfileRoot 'settings.json'
    $bak = "$($script:SettingsPath).bak"

    # first write: the file appears whole, no .bak (nothing to keep), no temp file left
    Set-Setting 'A' 'one'
    Assert (Test-Path -LiteralPath $script:SettingsPath) 'first write creates the file'
    Assert (-not (Test-Path -LiteralPath $bak)) 'first write: no .bak'
    Assert (@(Get-ChildItem -LiteralPath $script:ProfileRoot -Filter '*.tmp*' -Force).Count -eq 0) 'first write: no temp file left'
    Assert ((Get-Setting 'A') -eq 'one') 'first write: value stored'

    # second write: replaces whole, keeps the previous content as .bak, keeps other keys
    $before = [IO.File]::ReadAllText($script:SettingsPath)
    Set-Setting 'B' 'two'
    Assert ((Get-Setting 'A') -eq 'one' -and (Get-Setting 'B') -eq 'two') 'second write keeps earlier keys'
    Assert (Test-Path -LiteralPath $bak) 'second write leaves .bak'
    Assert ([IO.File]::ReadAllText($bak) -eq $before) '.bak holds the previous content'
    Assert (@(Get-ChildItem -LiteralPath $script:ProfileRoot -Filter '*.tmp*' -Force).Count -eq 0) 'second write: no temp file left'

    # a failed write leaves the live file untouched: make the temp path unusable by locking the target directory name for the temp
    $live = [IO.File]::ReadAllText($script:SettingsPath)
    $script:Locked = [IO.File]::Open($script:SettingsPath, 'Open', 'Read', 'None')
    $threw = $false
    try { Set-Setting 'C' 'three' } catch { $threw = $true } finally { $script:Locked.Dispose() }
    Assert ($threw) 'a locked settings file makes the write fail loudly'
    Assert ([IO.File]::ReadAllText($script:SettingsPath) -eq $live) 'a failed write leaves the live file as it was'
    Assert (@(Get-ChildItem -LiteralPath $script:ProfileRoot -Filter '*.tmp*' -Force).Count -eq 0) 'a failed write leaves no temp file'
} finally {
    Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
}
Write-Output 'PASS: SettingsAtomic - Set-Setting writes through a temp file, keeps .bak, leaves nothing behind.'
