# Ui.AppIcon.ps1 - the switcher's own window and taskbar identity. Apxn Companion starts it with APXN_APP_ICON (the icon it shows
# for the app) and APXN_APP_ID in the environment; the window, the tray and the taskbar button follow that icon. Without them the
# badged Claude icon stays. The process gets an AppUserModelID of its own, so its button no longer joins powershell.exe's.
# The pure parts (icon choice, id) are tested without a window. ASCII only.

# The icon file to use, or $null: it must exist and be an .ico or a .png.
function Get-AppIconFile {
    param([string]$IconPath)
    if (-not $IconPath) { return $null }
    try {
        if (-not (Test-Path -LiteralPath $IconPath -PathType Leaf)) { return $null }
        $ext = [IO.Path]::GetExtension($IconPath).ToLowerInvariant()
        if ($ext -eq '.ico' -or $ext -eq '.png') { return (Get-Item -LiteralPath $IconPath).FullName }
    } catch { }
    return $null
}

# The AppUserModelID: Apxn.<id> for an app Apxn started, ClaudeProfileSwitcher otherwise. Letters, digits and dots only.
function Get-AppAumid {
    param([string]$AppId)
    $clean = ($AppId -replace '[^A-Za-z0-9]', '')
    if (-not $clean) { return 'ClaudeProfileSwitcher' }
    if ($clean.Length -gt 100) { $clean = $clean.Substring(0, 100) }
    return 'Apxn.' + $clean
}

function Write-AppIconLog {
    param([string]$Message)
    try { Add-Content -LiteralPath $script:LogPath -Value ('[{0}] {1}' -f (Get-Date -Format 's'), $Message) } catch { }
}

# One icon of the file at about this size (.ico: the closest frame; .png: scaled), or $null when it cannot be read.
function New-AppIconFromFile {
    param([Parameter(Mandatory)][string]$Path, [int]$Size = 32)
    try {
        if ([IO.Path]::GetExtension($Path).ToLowerInvariant() -eq '.ico') { return (New-Object System.Drawing.Icon($Path, $Size, $Size)) }
        $src = [System.Drawing.Image]::FromFile($Path)
        try {
            $bmp = New-Object System.Drawing.Bitmap($Size, $Size)
            $g = [System.Drawing.Graphics]::FromImage($bmp)
            $g.InterpolationMode = 'HighQualityBicubic'; $g.DrawImage($src, 0, 0, $Size, $Size); $g.Dispose()
            $h = $bmp.GetHicon(); $icon = [System.Drawing.Icon]::FromHandle($h).Clone(); $bmp.Dispose()
            return $icon
        } finally { $src.Dispose() }
    } catch { return $null }
}

# The window and tray icon: the one Apxn named when it can be read, else $Default. Never throws.
function Resolve-AppIcon {
    param($Default, [string]$IconPath = $env:APXN_APP_ICON)
    if (-not $IconPath) { return $Default }
    $file = Get-AppIconFile -IconPath $IconPath
    if (-not $file) { Write-AppIconLog "App icon: '$IconPath' is not an existing .ico or .png, the Claude icon stays."; return $Default }
    $icon = New-AppIconFromFile -Path $file -Size 32
    if (-not $icon) { Write-AppIconLog "App icon: '$file' could not be read, the Claude icon stays."; return $Default }
    return $icon
}

function Initialize-AppIconNative {
    if ('ClaudeSwitcher.AppIconNative' -as [type]) { return }
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
namespace ClaudeSwitcher
{
    public static class AppIconNative
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SetCurrentProcessExplicitAppUserModelID(string id);
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
        public static int SetProcessId(string id) { return SetCurrentProcessExplicitAppUserModelID(id); }
        public static void SetWindowIcons(IntPtr hwnd, IntPtr small, IntPtr big)
        {
            if (small != IntPtr.Zero) SendMessage(hwnd, 0x0080, (IntPtr)0, small);
            if (big != IntPtr.Zero) SendMessage(hwnd, 0x0080, (IntPtr)1, big);
        }
    }
}
'@
}

# Before the form exists: the process gets its own taskbar identity. Never throws.
function Set-AppProcessIdentity {
    param([string]$AppId = $env:APXN_APP_ID)
    try {
        Initialize-AppIconNative
        $id = Get-AppAumid -AppId $AppId
        $hr = [ClaudeSwitcher.AppIconNative]::SetProcessId($id)
        if ($hr -ne 0) { Write-AppIconLog "App identity: SetCurrentProcessExplicitAppUserModelID returned $hr." }
    } catch { Write-AppIconLog "App identity failed: $($_.Exception.Message)" }
}

# Once the window has a handle: the small and the big icon from the file, and for an .ico the relaunch icon and name, so a
# pinned button keeps it. Never throws.
function Set-AppWindowIdentity {
    param([Parameter(Mandatory)]$Form, [string]$IconPath = $env:APXN_APP_ICON, [string]$AppId = $env:APXN_APP_ID, [string]$ScriptPath)
    try {
        $file = Get-AppIconFile -IconPath $IconPath
        if (-not $file) { return }
        Initialize-AppIconNative
        $small = New-AppIconFromFile -Path $file -Size 16; $big = New-AppIconFromFile -Path $file -Size 256
        if (-not $big) { $big = New-AppIconFromFile -Path $file -Size 48 }
        $script:AppWindowIcons = @($small, $big)   # kept: the window uses the handles
        [ClaudeSwitcher.AppIconNative]::SetWindowIcons($Form.Handle, $(if ($small) { $small.Handle } else { [IntPtr]::Zero }), $(if ($big) { $big.Handle } else { [IntPtr]::Zero }))
        if ($file.ToLowerInvariant().EndsWith('.ico') -and $ScriptPath -and (Get-Command Initialize-TaskbarIdentity -ErrorAction SilentlyContinue)) {
            Initialize-TaskbarIdentity
            $cmd = 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File "{0}"' -f $ScriptPath
            [ClaudeSwitcher.TaskbarIdentity]::SetWindowIdentity($Form.Handle, (Get-AppAumid -AppId $AppId), $cmd, [string]$Form.Text, ($file + ',0'))
        }
    } catch { Write-AppIconLog "App window identity failed: $($_.Exception.Message)" }
}
