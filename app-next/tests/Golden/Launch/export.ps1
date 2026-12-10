# Launch: the command line, taskbar identity, shortcut target, badge colours and restart texts of ClaudeSwitcher.ps1 and
# src\Ui.ChatRestart.ps1. Nothing is started; the one file written is in a temp folder. "~win" stands for the Windows folder.
# Windows PowerShell reads a script without a BOM as ANSI, so non-ASCII text is built from char codes.
. (Join-Path $RepoRoot 'tests\_TestHelper.ps1')
. (Import-TestFunctions -Files @((Join-Path $RepoRoot 'ClaudeSwitcher.ps1')) -Names @('Get-ProfileArgs', 'Get-LaunchArgLine',
    'Get-BadgeLetter', 'Get-ProfileAumid', 'Get-LauncherScript', 'Get-ProfileRelaunchCommand', 'Set-LauncherTarget', 'Get-ProfileColor'))
. (Join-Path $RepoRoot 'src\Ui.ChatRestart.ps1')
Add-Type -AssemblyName System.Drawing

$tmp = New-TestTempDir
try {
    $vietnamese = '' + [char]0x0110 + [char]0x1EC1 + ' ' + [char]0x00E1 + 'n'

    $settings = '{"ProfileArgs":{"Work":["--a","b c","d\"e","--dir=C:\\My Dir\\","a\\\"b c","C:\\no\\spaces\\"],"Line":"--a\r\n--b","Default":"--d","Text":"--enable-logging --v=1"},"Colors":{"Old":0,"Gone":1,"Kept":2}}'
    $script:Bag = $settings | ConvertFrom-Json
    function Get-Setting { param($Name) return $script:Bag.$Name }
    $lines = @(foreach ($c in @(@('Work', 'C:\p q', ''), @('Line', 'C:\p', ''), @('Default', '', 'claude://claude.ai/new'), @('Text', 'C:\p', 'claude://x'), @('Other', 'C:\p', ''), @('Default', '', ''))) {
        [ordered]@{ id = $c[0]; path = $c[1]; link = $c[2]; extra = (Get-ProfileArgs -Id $c[0]); line = (Get-LaunchArgLine -Id $c[0] -Path $c[1] -Link $c[2]) }
    })

    $targets = @(@('Work', 'Work'), @('Account 2', 'Account 2'), @('Account2', 'Account2'), @(('x' * 40), 'Long'), @('Caf-e 1', '#1 cafe'), @($vietnamese, $vietnamese), @('p', '!!'))
    $identities = @(foreach ($t in $targets) {
        $target = [pscustomobject]@{ Id = $t[0]; Name = $t[1] }
        [ordered]@{ id = $t[0]; name = $t[1]; letter = (Get-BadgeLetter -Label $t[1]); aumid = (Get-ProfileAumid -Target $target) }
    })

    $script:InstalledScript = Join-Path $tmp 'not-installed\ClaudeSwitcher.ps1'
    $script:ScriptPath = 'C:\Tools\Claude Switcher\ClaudeSwitcher.ps1'
    $relaunch = (Get-ProfileRelaunchCommand -Target ([pscustomobject]@{ Id = 'Account 2'; Name = 'Account 2' })).Replace($env:SystemRoot, '~win')
    $links = @(foreach ($a in @('-Launch "Account 2"', '-Tray', '')) {
        $link = [pscustomobject]@{ TargetPath = ''; Arguments = ''; WindowStyle = 1 }
        Set-LauncherTarget -Link $link -ScriptArgs $a -Window
        [ordered]@{ scriptArgs = $a; target = $link.TargetPath.Replace($env:SystemRoot, '~win'); arguments = $link.Arguments.Replace($env:SystemRoot, '~win') }
    })

    $alive = @('Old', 'Kept', 'New', 'Newer')
    function Get-ProfileList { return @($alive | ForEach-Object { [pscustomobject]@{ Id = $_ } }) }
    function Set-Setting { param($Name, $Value) $script:Bag.$Name = [pscustomobject]$Value }
    $colors = @(foreach ($id in 'New', 'Newer', 'Kept') {
        $c = Get-ProfileColor -Id $id
        [ordered]@{ id = $id; rgb = ('{0},{1},{2}' -f $c.R, $c.G, $c.B) }
    })

    $titles = @('One', $vietnamese)
    $notices = [ordered]@{
        busy = (Get-ChatRestartPrompt -ProfileName 'DL1' -Count 3 -Verb 'moved' -Working @($titles | ForEach-Object { [pscustomobject]@{ Title = $_ } }))
        idle = (Get-ChatRestartPrompt -ProfileName 'DL1' -Count 1)
        graceful = (Get-InterruptedNoticeText -ProfileName 'DL1' -Titles $titles -QuitMode 'graceful')
        forced = (Get-InterruptedNoticeText -ProfileName 'DL1' -Titles $titles -QuitMode 'forced')
    }

    $script:SwitcherHome = Join-Path $tmp '.switcher'
    $profile = [pscustomobject]@{ Id = 'Account 2'; Name = $vietnamese }
    Save-InterruptedSessions -Profile $profile -Sessions @([pscustomobject]@{ Id = 'local_a'; Title = $vietnamese; Cwd = 'C:\w'; CliSessionId = $null })
    $file = Get-InterruptedFile -Profile $profile
    $saved = Get-Content -LiteralPath $file -Raw -Encoding UTF8 | ConvertFrom-Json
    $interrupted = [ordered]@{
        fileName = (Split-Path $file -Leaf); profileId = $saved.profileId; profileName = $saved.profileName
        sessions = @($saved.sessions | ForEach-Object { [ordered]@{ id = $_.id; title = $_.title; cwd = $_.cwd; cliSessionId = $_.cliSessionId } })
    }
} finally {
    Remove-TestTempDir $tmp
}

return [ordered]@{
    launch = [ordered]@{ settings = $settings; lines = $lines; identities = $identities; relaunch = $relaunch; links = $links; colors = $colors; notices = $notices; interrupted = $interrupted }
}
