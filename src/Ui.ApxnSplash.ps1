# Ui.ApxnSplash.ps1 - drives the start card Apxn Companion shows while the switcher starts. Apxn sets APXN_SPLASH_EXE (the path of
# apxn-splash.exe) only when its tray starts the app; without it every function here does nothing.
# Contract: start the exe as early as possible without waiting; append lines to the status file: "step <text>" (the current phase),
# "log <text>" (a tail line), "ready" (the window is on screen, the card fades out), "fail <text>" (a caught startup error).
# Nothing here ever throws or blocks the start. ASCII only.

function Test-ApxnSplashGuiStart {
    # The window (or the tray) starts only when every parameter that was passed is one that does not pick a command.
    param([Collections.IDictionary]$Bound)
    foreach ($key in $Bound.Keys) { if (@('Tray', 'ClaudePath') -notcontains $key) { return $false } }
    return $true
}

# Starts the card and creates its status file. Returns the status path, or $null when there is no card.
function Start-ApxnSplash {
    param([string]$AppId = 'claude-switcher', [string]$ExePath = $env:APXN_SPLASH_EXE, [string]$StatusDir = $env:TEMP)
    try {
        $script:ApxnSplash = $null
        $script:ApxnSplashReady = $false
        if (-not $ExePath -or -not (Test-Path -LiteralPath $ExePath -PathType Leaf)) { return $null }
        $status = Join-Path $StatusDir ('apxn-splash-{0}-{1}.txt' -f $AppId, $PID)
        [IO.File]::WriteAllText($status, '', (New-Object Text.UTF8Encoding($false)))
        $script:ApxnSplash = $status
        $argLine = '--app {0} --status "{1}" --pid {2}' -f $AppId, $status, $PID
        Start-Process -FilePath $ExePath -ArgumentList $argLine | Out-Null
        return $status
    } catch { return $null }
}

# Appends one line ("step ...", "log ...", "ready", "fail ...") to the status file; "ready" is written once.
function Write-ApxnSplash {
    param([string]$Line)
    try {
        if (-not $script:ApxnSplash -or -not $Line) { return }
        $text = ($Line -replace '[\r\n]+', ' ').Trim()
        if ($text.Length -gt 200) { $text = $text.Substring(0, 200) }
        if ($text -eq 'ready') {
            if ($script:ApxnSplashReady) { return }
            $script:ApxnSplashReady = $true
        }
        [IO.File]::AppendAllText($script:ApxnSplash, $text + "`r`n", (New-Object Text.UTF8Encoding($false)))
    } catch { }
}

# Removes the status file (best effort) and forgets the card.
function Stop-ApxnSplash {
    try { if ($script:ApxnSplash) { Remove-Item -LiteralPath $script:ApxnSplash -Force -ErrorAction SilentlyContinue } } catch { }
    $script:ApxnSplash = $null
}
