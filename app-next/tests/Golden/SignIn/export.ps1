# Sign-in routing: link checks, target choice, signed-in detection and the registry round trip, as the PowerShell app answers
# them. The registry is only ever a throwaway key under HKCU\Software\ClaudeSwitcherTest; the real handlers are not read or
# written. ASCII only.
. (Join-Path $RepoRoot 'tests\_TestHelper.ps1')
$source = Join-Path $RepoRoot 'ClaudeSwitcher.ps1'
. (Import-TestFunctions -Files @($source) -Names @('Test-SafeLink', 'Test-SignInLink', 'Get-LinkShape', 'Select-SignInTarget', 'Select-RecentLinkTarget',
    'Test-ProfileSignedIn', 'Get-RouterCommand', 'Get-RegistryDefault', 'Set-RegistryValue', 'Get-RouterRegistryPath', 'Test-RouterRegistered',
    'Register-SignInRouter', 'Test-RouterChosen', 'Unregister-SignInRouter'))
$utf8 = New-Object Text.UTF8Encoding($false)

$links = @(foreach ($l in '', 'claude://login/abc123', 'claude://claude.ai/sso-callback?code=AbC-1_x.y~z&state=s%2Fq', "claude://login/x`n", "claude://login/x`r",
        'claude://login/x"', 'claude://login/x" -Revert "', 'claude://login/x y', 'claude://login/x\y', 'https://claude.ai/login', 'CLAUDE://login/x',
        ('claude://login/' + ('a' * 2040)), 'claude://claude.ai/sso-callback', 'claude://claude.ai/sso-callback/x', 'claude://claude.ai/sso-callback#f',
        'claude://claude.ai/sso-callbackother', 'claude://claude.ai/sso-callback-other', 'claude://claude.ai/new', 'claude://loginx', 'claude://open?next=claude://login/x',
        'claude://claude.ai/mcp/auth_callback?code=SECRET&state=x', 'claude://claude.ai/new#SECRET', ('claude://' + ('a' * 100))) {
    $shape = $null; if ($l) { $shape = Get-LinkShape -Link $l }
    [ordered]@{ link = $l; safe = (Test-SafeLink -Link $l); signIn = (Test-SignInLink -Link $l); shape = $shape }
})

function New-P($id, $isDefault, $processId, $signedIn) { [pscustomobject]@{ Id = $id; Name = $id; IsDefault = $isDefault; Pid = $processId; SignedIn = $signedIn } }
$targets = @(foreach ($workIn in $true, $false) {
    $all = @((New-P 'Default' $true 10 $null), (New-P 'Work' $false 20 $workIn), (New-P 'Fresh' $false 30 $false), (New-P 'Closed' $false $null $null))
    foreach ($pending in '', 'Closed', 'Default', 'Deleted', 'work') {
        foreach ($front in 0, 10, 20, 99) {
            $pick = Select-SignInTarget -Profiles $all -PendingId $pending -FrontmostPid $front
            $recent = Select-RecentLinkTarget -Profiles $all -FrontmostPid $front
            $id = $null; $reason = $null; if ($pick) { $id = $pick.Target.Id; $reason = $pick.Reason }
            $other = $null; if ($recent) { $other = $recent.Id }
            [ordered]@{ workSignedIn = $workIn; pending = $pending; front = $front; target = $id; reason = $reason; recent = $other }
        }
    }
})

$tmp = New-TestTempDir
$sandboxRoot = 'Software\ClaudeSwitcherTest'
$sandbox = "$sandboxRoot\" + [guid]::NewGuid().ToString('N')
try {
    $dir = Join-Path $tmp 'signed'; New-Item -ItemType Directory -Path $dir | Out-Null
    $configs = @('{"windowSizeWasSignedIn":true}', '{"windowSizeWasSignedIn":false,"oauth:tokenCacheV2":"x"}', ('{"oauth:tokenCacheV2":"' + ('t' * 1500) + '"}'),
        ('{"oauth:tokenCacheV2":"' + ('t' * 44) + '"}'), '{"somethingElse":1}', 'not json', '{"windowSizeWasSignedIn":null}', '{"windowSizeWasSignedIn":1}')
    $signed = @(foreach ($c in $configs) {
        [IO.File]::WriteAllText((Join-Path $dir 'config.json'), $c)
        [ordered]@{ config = $c; signedIn = (Test-ProfileSignedIn -Path $dir) }
    })

    # ---- registry round trip ----
    $script:LinkScheme = 'claude'; $script:RouterProgId = 'ClaudeProfileRouter.claude'
    $script:RouterAppName = 'ClaudeProfileRouter'; $script:RouterDisplayName = 'Claude Profile Router'
    $script:RouterRegistry = [pscustomobject]@{ Classes = "HKCU:\$sandbox\Classes"; Capability = "HKCU:\$sandbox\App\Capabilities"; AppList = "HKCU:\$sandbox\RegisteredApplications" }
    $script:HandlerBackupPath = Join-Path $tmp 'claude-handler-backup.json'
    $script:EffectiveProgId = $null
    function Get-LinkHandlerProgId { return $script:EffectiveProgId }
    function Get-LauncherScript { return 'C:\Tools\Claude Switcher\ClaudeSwitcher.ps1' }
    $keys = Get-RouterRegistryPath
    $original = '"C:\Claude\Claude.exe" "%1"'

    # every key and value under the sandbox, with the sandbox name taken out
    function Get-Tree([string]$Path, [string]$Shown) {
        $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($Path)
        if (-not $key) { return }
        try {
            $names = @($key.GetValueNames() | Sort-Object)
            if ($Shown) { $Shown }
            foreach ($n in $names) { "$Shown|$n=" + ([string]$key.GetValue($n)).Replace($sandbox, '~') }
            foreach ($s in @($key.GetSubKeyNames() | Sort-Object)) { Get-Tree "$Path\$s" $(if ($Shown) { "$Shown\$s" } else { $s }) }
        } finally { $key.Close() }
    }
    $steps = New-Object Collections.Generic.List[object]
    function Add-Step([string]$Name, $Done) {
        $backup = $null
        if (Test-Path -LiteralPath $script:HandlerBackupPath) {
            $b = Get-Content -LiteralPath $script:HandlerBackupPath -Raw | ConvertFrom-Json
            $backup = [ordered]@{ command = $b.Command; keyExisted = $b.KeyExisted; description = $b.Description; urlProtocol = $b.UrlProtocol }
        }
        $steps.Add([ordered]@{ name = $Name; registered = (Test-RouterRegistered); done = @($Done | Where-Object { $_ }); backup = $backup; tree = @(Get-Tree $sandbox '') })
    }

    Set-RegistryValue $keys.SchemeCommand '(default)' $original
    Set-RegistryValue $keys.AppList 'SomeOtherApp' 'Software\Other\Capabilities'
    Register-SignInRouter; Add-Step 'register over an original' @()
    Set-RegistryValue $keys.SchemeCommand '(default)' $original; Add-Step 'claude takes it back' @()
    Register-SignInRouter; Add-Step 'register again' @()
    $script:EffectiveProgId = 'ClaudeProfileRouter.claude'; Add-Step 'revert while chosen' (Unregister-SignInRouter)
    $script:EffectiveProgId = 'AppXclaude'; Add-Step 'revert once claude is picked' (Unregister-SignInRouter)
    Remove-Item -LiteralPath $keys.Scheme -Recurse -Force
    Register-SignInRouter; Add-Step 'register with no original' @()
    Add-Step 'revert with no original' (Unregister-SignInRouter)
    New-Item -Path $keys.Scheme -Force | Out-Null
    Set-ItemProperty -LiteralPath $keys.Scheme -Name 'URL Protocol' -Value ''
    Register-SignInRouter; Add-Step 'register over a bare key' @()
    Add-Step 'revert to the bare key' (Unregister-SignInRouter)
    Set-ItemProperty -LiteralPath $keys.Scheme -Name '(default)' -Value 'Claude link'
    Register-SignInRouter; Add-Step 'register over a described key' @()
    Add-Step 'revert to the described key' (Unregister-SignInRouter)
    Register-SignInRouter; Remove-Item -LiteralPath $script:HandlerBackupPath -Force; Add-Step 'backup lost' @()
    Add-Step 'revert without a backup' (Unregister-SignInRouter)
    Add-Step 'nothing left' (Unregister-SignInRouter)

    $command = Get-RouterCommand
    $chosen = @(foreach ($kind in 'Msix', 'Classic') {
        Register-SignInRouter
        foreach ($progId in $null, 'claude', 'AppXclaude', 'ClaudeProfileRouter.claude') {
            $script:ClaudeApp = [pscustomobject]@{ Kind = $kind }; $script:EffectiveProgId = $progId
            [ordered]@{ kind = $kind; progId = $progId; chosen = (Test-RouterChosen) }
        }
    })
    $registry = [ordered]@{ command = $command.Replace($env:SystemRoot, '~'); steps = $steps.ToArray(); chosen = $chosen }
} finally {
    if ($sandbox.StartsWith("$sandboxRoot\")) { [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKeyTree($sandbox, $false) }
    $parent = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($sandboxRoot)
    if ($parent) {
        $empty = ($parent.SubKeyCount -eq 0 -and $parent.ValueCount -eq 0); $parent.Close()
        if ($empty) { [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKey($sandboxRoot, $false) }
    }
    Remove-TestTempDir $tmp
}

return [ordered]@{ links = $links; targets = $targets; signedIn = $signed; registry = $registry }
