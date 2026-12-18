# Runs Session Manager from this folder: shortcuts, "start with Windows" and the claude:// handler all run this script. It
# passes its arguments to the host (-Launch, -Tray, -AddAccount, -HandleLink) and opens the last build: it checks no source
# (the host does, and says so on its splash card when the code is newer). Only a folder with no usable build (exe, page and
# built.stamp) is built once first. -Build builds both parts into a staging folder, swaps them in and ends (0, or 1 and a message
# on stderr); it refuses while the app runs from this folder. It ends as soon as the host has started, so that no shell stays for
# as long as the app does. With -Wait (apxn Companion) it stays until that host exits and returns its exit code; a start that only
# hands over to a running Session Manager ends then and there. No param block and no log of the arguments: a claude:// link comes
# from a browser and can carry a code.
$ErrorActionPreference = 'Stop'

# One argument of a command line, so that the host gets exactly the arguments this script got.
function Format-Argument {
    param([string]$Value)
    '"' + (($Value -replace '(\\*)"', '$1$1\"') -replace '(\\+)$', '$1$1') + '"'
}

# dot-sourced (the tests): the functions only
if ($MyInvocation.InvocationName -eq '.') { return }

# -Wait and -Build are the script's own. Never beside -HandleLink: a quote in a crafted link can add arguments, and the host must
# see all of them to refuse it.
$passed = @($args)
$own = $passed -notcontains '-HandleLink'
$wait = $own -and $passed -contains '-Wait'
$build = $own -and $passed -contains '-Build'
if ($wait) { $passed = @($passed | Where-Object { $_ -ne '-Wait' }) }

try {
    $release = Join-Path $PSScriptRoot 'host\bin\Release'
    $exe = Join-Path $release 'net10.0-windows10.0.19041.0\Switcher.Host.exe'
    # written after a good build, with the time it started: the exe itself keeps its time when only a library changed. The host
    # compares the sources with it (BuildFreshness).
    $stamp = Join-Path $release 'built.stamp'
    $dist = Join-Path $PSScriptRoot 'ui\dist'
    $page = Join-Path $dist 'index.html'
    $staging = Join-Path $PSScriptRoot 'host\bin\staging'
    $aside = Join-Path $PSScriptRoot 'host\bin\replaced'

    # usable: the exe, the page and the stamp, which a swap removes first and writes last
    function Test-Usable { [IO.File]::Exists($exe) -and [IO.File]::Exists($page) -and [IO.File]::Exists($stamp) }

    # A running Session Manager holds its files, so nothing is built or swapped. Only a Switcher.Host of this very folder counts:
    # a copy in another folder locks nothing here. A process whose path cannot be read is not seen; the swap then fails and rolls back.
    function Test-Running {
        if (-not [IO.File]::Exists($exe)) { return $false }
        @(Get-Process -Name 'Switcher.Host' -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }).Count -gt 0
    }

    function Invoke-Tool([string]$Name, [scriptblock]$Command) {
        # a native tool's stderr is not a PowerShell error
        $ErrorActionPreference = 'Continue'
        $output = & $Command 2>&1
        if ($LASTEXITCODE) { throw "$Name failed:`r`n$(($output | Select-Object -Last 15) -join "`r`n")" }
    }

    function Get-WriteTime([string]$File) { if ([IO.File]::Exists($File)) { [IO.File]::GetLastWriteTimeUtc($File) } else { $null } }

    function Remove-Quietly([string]$Path) {
        try { if (Test-Path -LiteralPath $Path) { Remove-Item -LiteralPath $Path -Recurse -Force -ErrorAction Stop } } catch { }
    }

    # A plain rename: it throws when the target exists. Move-Item would move into a folder that is there.
    function Move-Folder([string]$From, [string]$To) { [IO.Directory]::Move($From, $To) }

    # builds both parts into staging, then replaces the old ones; the old ones come back when the swap fails
    function Build-All {
        $before = [Environment]::GetEnvironmentVariables('Process')
        . (Join-Path $PSScriptRoot 'env.ps1')
        try {
            # host\bin, host\obj and core\obj change the write time of host and core when they are made: the time below is taken
            # after that, or a first build would look unbuilt for ever
            foreach ($folder in 'host\bin', 'host\obj', 'core\obj') { $null = New-Item -ItemType Directory -Force -Path (Join-Path $PSScriptRoot $folder) }
            $started = [DateTime]::UtcNow
            Remove-Quietly $staging
            Remove-Quietly $aside
            # what an earlier build left and a program holds open would take the build that runs into it, or be put back as the build
            foreach ($left in $staging, $aside) {
                if (Test-Path -LiteralPath $left) { throw "$left could not be emptied (a program may hold a file in it): delete it, then build again." }
            }
            $null = New-Item -ItemType Directory -Force -Path $staging

            Push-Location (Join-Path $PSScriptRoot 'ui')
            try {
                $installed = Get-WriteTime (Join-Path $PWD 'node_modules\.package-lock.json')
                $lock = Get-WriteTime (Join-Path $PWD 'package-lock.json')
                if ($null -eq $installed -or ($null -ne $lock -and $lock -gt $installed)) { Invoke-Tool 'npm install' { npm install } }
                # Windows PowerShell can swallow the "--": the page is checked where it lands
                Invoke-Tool 'npm run build' { npm run build -- --outDir (Join-Path $staging 'dist') --emptyOutDir }
            } finally { Pop-Location }
            if (-not [IO.File]::Exists((Join-Path $staging 'dist\index.html'))) { throw 'npm run build did not put the page into the staging folder.' }
            Invoke-Tool 'dotnet build' { dotnet build (Join-Path $PSScriptRoot 'host\Switcher.Host.csproj') -c Release --disable-build-servers -o (Join-Path $staging 'host\net10.0-windows10.0.19041.0') }
            if (-not [IO.File]::Exists((Join-Path $staging 'host\net10.0-windows10.0.19041.0\Switcher.Host.exe'))) { throw 'dotnet build did not put the host into the staging folder.' }
        } finally {
            foreach ($name in @([Environment]::GetEnvironmentVariables('Process').Keys)) {
                if (-not $before.Contains($name)) { [Environment]::SetEnvironmentVariable($name, [NullString]::Value, 'Process') }
            }
            foreach ($name in $before.Keys) { [Environment]::SetEnvironmentVariable($name, $before[$name], 'Process') }
        }

        if (Test-Running) { throw 'Session Manager started from this folder while it was being built: quit it and build again.' }
        $oldStamp = Get-WriteTime $stamp
        $steps = @{}
        try {
            if ($oldStamp) { [IO.File]::Delete($stamp) }
            $null = New-Item -ItemType Directory -Force -Path $aside
            # the host goes first: it is the one a running app locks
            if (Test-Path -LiteralPath $release) { Move-Folder $release (Join-Path $aside 'host'); $steps.OldHost = $true }
            Move-Folder (Join-Path $staging 'host') $release; $steps.NewHost = $true
            if (Test-Path -LiteralPath $dist) { Move-Folder $dist (Join-Path $aside 'dist'); $steps.OldDist = $true }
            Move-Folder (Join-Path $staging 'dist') $dist; $steps.NewDist = $true
            [IO.File]::WriteAllText($stamp, '')
            [IO.File]::SetLastWriteTimeUtc($stamp, $started)
        } catch {
            $failure = $_
            # each part is put back by itself: the new one out to staging, the old one in
            try {
                if ($steps.NewDist) { Move-Folder $dist (Join-Path $staging 'dist'); $steps.NewDist = $false }
                if ($steps.OldDist) { Move-Folder (Join-Path $aside 'dist') $dist; $steps.OldDist = $false }
            } catch { }
            try {
                if ($steps.NewHost) { Move-Folder $release (Join-Path $staging 'host'); $steps.NewHost = $false }
                if ($steps.OldHost) { Move-Folder (Join-Path $aside 'host') $release; $steps.OldHost = $false }
            } catch { }
            if ($steps.NewDist -or $steps.OldDist -or $steps.NewHost -or $steps.OldHost) {
                # no stamp: the next start builds
                throw "$($failure.Exception.Message) The old build could not be put back (see host\bin\replaced): the next start builds."
            }
            if ($oldStamp) {
                [IO.File]::WriteAllText($stamp, '')
                [IO.File]::SetLastWriteTimeUtc($stamp, $oldStamp)
            }
            throw $failure
        }
        # what was moved aside is cleaned up now, or by the next build
        Remove-Quietly $aside
        Remove-Quietly $staging
        $started
    }

    function Invoke-Build([bool]$Forced) {
        $lock = New-Object System.Threading.Mutex($false, 'Local\SessionManagerBuild')
        try { $owned = $lock.WaitOne([TimeSpan]::FromMinutes(10)) } catch [System.Threading.AbandonedMutexException] { $owned = $true }
        if (-not $owned) { throw 'Another start has been building Session Manager for 10 minutes.' }
        try {
            if (Test-Running) {
                if ($Forced) { throw 'Session Manager is running from this folder: quit it, then build again.' }
                return
            }
            # another start may have built it while this one waited
            if (-not $Forced -and (Test-Usable)) { return }
            $began = [DateTime]::UtcNow
            [Console]::WriteLine('Session Manager: building...')
            $null = Build-All
            [Console]::WriteLine("Session Manager: built in $([int]([DateTime]::UtcNow - $began).TotalSeconds) s.")
        } finally { $lock.ReleaseMutex() }
    }

    if ($build) {
        Invoke-Build $true
        exit 0
    }
    if (-not (Test-Usable)) { Invoke-Build $false }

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
    # an unattended -Build has nobody to click a box: it says so on stderr
    if ($build) {
        [Console]::Error.WriteLine($message)
        exit 1
    }
    Add-Type -AssemblyName System.Windows.Forms
    $null = [System.Windows.Forms.MessageBox]::Show("$message`r`n`r`nDetails written to:`r`n$log", 'Session Manager', 'OK', 'Error')
    exit 1
}
