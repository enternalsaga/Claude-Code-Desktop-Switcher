$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '_TestHelper.ps1')
$root = Split-Path $PSScriptRoot -Parent
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
. (Join-Path $root 'src\Ui.AppIcon.ps1')

$tmp = New-TestTempDir
$script:LogPath = Join-Path $tmp 'log.txt'
try {
    # the AppUserModelID
    Assert ((Get-AppAumid -AppId $null) -ceq 'ClaudeProfileSwitcher') 'no Apxn: the switcher keeps its own id'
    Assert ((Get-AppAumid -AppId '') -ceq 'ClaudeProfileSwitcher') 'empty app id: the same'
    Assert ((Get-AppAumid -AppId 'claude-switcher') -ceq 'Apxn.claudeswitcher') 'Apxn app id: Apxn.<id> without symbols'
    Assert ((Get-AppAumid -AppId '!!!') -ceq 'ClaudeProfileSwitcher') 'an id with no letters or digits falls back'
    Assert ((Get-AppAumid -AppId ('a' * 300)).Length -le 128) 'the id stays under the 128 character limit'

    # a real .ico (16 and 32 frames written by hand) and a .png
    $png = Join-Path $tmp 'icon.png'
    $bmp = New-Object System.Drawing.Bitmap(64, 64); $g = [System.Drawing.Graphics]::FromImage($bmp); $g.Clear([System.Drawing.Color]::OrangeRed); $g.Dispose()
    $bmp.Save($png, [System.Drawing.Imaging.ImageFormat]::Png)
    $ico = Join-Path $tmp 'icon.ico'
    $ms = New-Object IO.MemoryStream
    $frames = foreach ($s in 16, 32) { $b = New-Object System.Drawing.Bitmap($s, $s); $gg = [System.Drawing.Graphics]::FromImage($b); $gg.Clear([System.Drawing.Color]::Teal); $gg.Dispose(); $p = New-Object IO.MemoryStream; $b.Save($p, [System.Drawing.Imaging.ImageFormat]::Png); ,@($s, $p.ToArray()) }
    $w = New-Object IO.BinaryWriter($ms)
    $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]2)
    $off = 6 + 16 * 2
    foreach ($f in $frames) { $w.Write([byte]$f[0]); $w.Write([byte]$f[0]); $w.Write([byte]0); $w.Write([byte]0); $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$f[1].Length); $w.Write([uint32]$off); $off += $f[1].Length }
    foreach ($f in $frames) { $w.Write($f[1]) }
    $w.Flush(); [IO.File]::WriteAllBytes($ico, $ms.ToArray())
    $txt = Join-Path $tmp 'icon.txt'; Set-Content -LiteralPath $txt 'x'

    # the choice
    Assert ((Get-AppIconFile -IconPath $ico) -eq (Get-Item $ico).FullName) 'an existing .ico is used'
    Assert ((Get-AppIconFile -IconPath $png) -eq (Get-Item $png).FullName) 'an existing .png is used'
    Assert ($null -eq (Get-AppIconFile -IconPath $txt) -and $null -eq (Get-AppIconFile -IconPath (Join-Path $tmp 'missing.ico')) -and $null -eq (Get-AppIconFile -IconPath $null) -and $null -eq (Get-AppIconFile -IconPath $tmp)) 'another type, a missing file, nothing, a folder: none'

    $default = [System.Drawing.SystemIcons]::Application
    $i16 = New-AppIconFromFile -Path $ico -Size 16; $i32 = New-AppIconFromFile -Path $ico -Size 32
    Assert ($i16.Width -eq 16 -and $i32.Width -eq 32) "an .ico gives the closest frame: $($i16.Width)/$($i32.Width)"
    Assert ((New-AppIconFromFile -Path $png -Size 32).Width -eq 32) 'a .png is scaled'
    $r = Resolve-AppIcon -Default $default -IconPath $ico
    Assert (-not [object]::ReferenceEquals($r, $default) -and $r.Width -eq 32) 'Apxn icon chosen'
    Assert ([object]::ReferenceEquals((Resolve-AppIcon -Default $default -IconPath ''), $default)) 'no env: the default stays, nothing logged'
    Assert (-not (Test-Path -LiteralPath $script:LogPath)) 'nothing logged without an icon path'
    Assert ([object]::ReferenceEquals((Resolve-AppIcon -Default $default -IconPath (Join-Path $tmp 'missing.ico')), $default) -and (Get-Content -LiteralPath $script:LogPath).Count -eq 1) 'a missing file: the default stays, one log line'
    Set-Content -LiteralPath (Join-Path $tmp 'broken.ico') 'not an icon'
    $before = (Get-Content -LiteralPath $script:LogPath).Count
    Assert ([object]::ReferenceEquals((Resolve-AppIcon -Default $default -IconPath (Join-Path $tmp 'broken.ico')), $default) -and (Get-Content -LiteralPath $script:LogPath).Count -eq $before + 1) 'a broken .ico: the default stays, one log line, no error'

    # a window: the icons are set without an error, also when the file is unusable
    $form = New-Object System.Windows.Forms.Form
    [void]$form.Handle
    Set-AppWindowIdentity -Form $form -IconPath $ico -AppId 'claude-switcher' -ScriptPath 'C:\x\ClaudeSwitcher.ps1'
    Set-AppWindowIdentity -Form $form -IconPath $png -AppId $null -ScriptPath $null
    Set-AppWindowIdentity -Form $form -IconPath (Join-Path $tmp 'broken.ico') -AppId $null -ScriptPath $null
    Assert ($script:AppWindowIcons.Count -eq 2) 'the window icons are kept'
    $form.Dispose()
    Write-Output 'PASS: app icon - icon choice and fallback, own AppUserModelID string, window icon helpers.'
} finally { Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue }
