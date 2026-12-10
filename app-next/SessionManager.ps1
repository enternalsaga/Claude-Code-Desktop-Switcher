# Runs Session Manager from this folder: shortcuts, "start with Windows" and the claude:// handler all run this script. It
# passes its arguments to the host (-Launch, -Tray, -AddAccount, -HandleLink) and builds first only when a source is newer than
# the last build. It ends as soon as the host has started, so that no shell stays for as long as the app does. With -Wait (apxn
# Companion) it stays until that host exits and returns its exit code; a start that only hands over to a running Session Manager
# ends then and there. No param block and no log of the arguments: a claude:// link comes from a browser and can carry a code.
$ErrorActionPreference = 'Stop'

# Pure: is a build made at $Built (null: none) newer than everything that goes into it?
function Test-UpToDate {
    param([Nullable[datetime]]$Built, [datetime[]]$Sources)
    if ($null -eq $Built) { return $false }
    foreach ($time in $Sources) { if ($time -gt $Built) { return $false } }
    return $true
}

# The write times of every file and folder (a deleted file shows on its folder), without the build output.
function Get-SourceTimes {
    param([string[]]$Folders)
    $left = New-Object System.Collections.Generic.Stack[System.IO.DirectoryInfo]
    foreach ($folder in $Folders) { $left.Push((New-Object System.IO.DirectoryInfo $folder)) }
    while ($left.Count) {
        $folder = $left.Pop()
        $folder.LastWriteTimeUtc
        foreach ($file in $folder.GetFiles()) { $file.LastWriteTimeUtc }
        foreach ($child in $folder.GetDirectories()) { if ($child.Name -ne 'bin' -and $child.Name -ne 'obj') { $left.Push($child) } }
    }
}

# The write times of what the page is built from, and of everything a build is made from.
function Get-PageTimes {
    param([string]$Root)
    Get-SourceTimes (Join-Path $Root 'ui\src')
    foreach ($name in 'index.html', 'vite.config.ts', 'package.json', 'tsconfig.json') {
        $file = Join-Path $Root "ui\$name"
        if ([IO.File]::Exists($file)) { [IO.File]::GetLastWriteTimeUtc($file) }
    }
}

function Get-BuildTimes {
    param([string]$Root)
    Get-SourceTimes (@('host', 'core') | ForEach-Object { Join-Path $Root $_ })
    foreach ($file in [IO.Directory]::GetFiles($Root, 'Directory.Build.*')) { [IO.File]::GetLastWriteTimeUtc($file) }
    Get-PageTimes $Root
}

# One argument of a command line, so that the host gets exactly the arguments this script got.
function Format-Argument {
    param([string]$Value)
    '"' + (($Value -replace '(\\*)"', '$1$1\"') -replace '(\\+)$', '$1$1') + '"'
}

# dot-sourced (the tests): the functions only
if ($MyInvocation.InvocationName -eq '.') { return }

try {
    $exe = Join-Path $PSScriptRoot 'host\bin\Release\net10.0-windows10.0.19041.0\Switcher.Host.exe'
    # written after a good build, with the time it started: the exe itself keeps its time when only a library changed
    $stamp = Join-Path $PSScriptRoot 'host\bin\Release\built.stamp'
    $page = Join-Path $PSScriptRoot 'ui\dist\index.html'

    function Get-WriteTime([string]$File) { if ([IO.File]::Exists($File)) { [IO.File]::GetLastWriteTimeUtc($File) } else { $null } }

    function Test-Built {
        [IO.File]::Exists($exe) -and [IO.File]::Exists($page) -and (Test-UpToDate (Get-WriteTime $stamp) (Get-BuildTimes $PSScriptRoot))
    }

    # A running Session Manager holds its files, so nothing is built: this start goes through the built host, which hands over,
    # and the new sources are built at the next start after it quits. The mutex is the app's (SingleInstance); a -Launch that
    # runs on its own holds no mutex, only the files.
    function Test-Running {
        if (-not [IO.File]::Exists($exe)) { return $false }
        $mutex = $null
        if ([System.Threading.Mutex]::TryOpenExisting('Local\ClaudeSwitcherNext', [ref]$mutex)) { $mutex.Dispose(); return $true }
        @(Get-Process -Name 'Switcher.Host' -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }).Count -gt 0
    }

    function Invoke-Tool([string]$Name, [scriptblock]$Command) {
        # a native tool's stderr is not a PowerShell error
        $ErrorActionPreference = 'Continue'
        $output = & $Command 2>&1
        if ($LASTEXITCODE) { throw "$Name failed:`r`n$(($output | Select-Object -Last 15) -join "`r`n")" }
    }

    if (-not (Test-Built)) {
        $lock = New-Object System.Threading.Mutex($false, 'Local\SessionManagerBuild')
        try { $owned = $lock.WaitOne([TimeSpan]::FromMinutes(10)) } catch [System.Threading.AbandonedMutexException] { $owned = $true }
        if (-not $owned) { throw 'Another start has been building Session Manager for 10 minutes.' }
        try {
            # another start may have built it while this one waited
            if (-not (Test-Built) -and -not (Test-Running)) {
                $started = [DateTime]::UtcNow
                [Console]::WriteLine('Session Manager: building...')
                # the build's cache settings must not reach the apps the host starts
                $before = [Environment]::GetEnvironmentVariables('Process')
                . (Join-Path $PSScriptRoot 'env.ps1')
                try {
                    $built = Get-WriteTime $page
                    if (-not (Test-UpToDate $built (Get-PageTimes $PSScriptRoot))) {
                        Push-Location (Join-Path $PSScriptRoot 'ui')
                        try {
                            $installed = Get-WriteTime (Join-Path $PWD 'node_modules\.package-lock.json')
                            if (-not (Test-UpToDate $installed (Get-WriteTime (Join-Path $PWD 'package-lock.json')))) { Invoke-Tool 'npm install' { npm install } }
                            Invoke-Tool 'npm run build' { npm run build }
                        } finally { Pop-Location }
                    }
                    Invoke-Tool 'dotnet build' { dotnet build (Join-Path $PSScriptRoot 'host\Switcher.Host.csproj') -c Release --disable-build-servers }
                } finally {
                    foreach ($name in @([Environment]::GetEnvironmentVariables('Process').Keys)) {
                        if (-not $before.Contains($name)) { [Environment]::SetEnvironmentVariable($name, [NullString]::Value, 'Process') }
                    }
                    foreach ($name in $before.Keys) { [Environment]::SetEnvironmentVariable($name, $before[$name], 'Process') }
                }
                [IO.File]::WriteAllText($stamp, '')
                [IO.File]::SetLastWriteTimeUtc($stamp, $started)
                [Console]::WriteLine("Session Manager: built in $([int]([DateTime]::UtcNow - $started).TotalSeconds) s.")
            }
        } finally { $lock.ReleaseMutex() }
    }

    # -Wait is the script's own. Never beside -HandleLink: a quote in a crafted link can add arguments, and the host must see
    # all of them to refuse it.
    $passed = @($args)
    $wait = $passed -notcontains '-HandleLink' -and $passed -contains '-Wait'
    if ($wait) { $passed = @($passed | Where-Object { $_ -ne '-Wait' }) }

    $start = New-Object System.Diagnostics.ProcessStartInfo $exe
    $start.Arguments = ($passed | ForEach-Object { Format-Argument $_ }) -join ' '
    $start.UseShellExecute = $false
    $process = [System.Diagnostics.Process]::Start($start)
    if ($wait) {
        $process.WaitForExit()
        exit $process.ExitCode
    }
} catch {
    $message = $_.Exception.Message
    $log = Join-Path $env:LOCALAPPDATA 'ClaudeProfiles\switcher-error.log'
    try {
        $null = New-Item -ItemType Directory -Force -Path (Split-Path $log)
        Add-Content -LiteralPath $log -Value "[$(Get-Date -Format s)] SessionManager.ps1: $message" -Encoding UTF8
    } catch { }
    Add-Type -AssemblyName System.Windows.Forms
    $null = [System.Windows.Forms.MessageBox]::Show("$message`r`n`r`nDetails written to:`r`n$log", 'Session Manager', 'OK', 'Error')
    exit 1
}
