# Dot-sourced by dev.ps1, check.ps1 and SessionManager.ps1 -Build. Process-level only (nothing is written to the user or system
# environment): keeps NuGet's HTTP, plugin and scratch caches on H: too. nuget.config only moves the package folder.
# Where H: takes no folder (no such drive, or a Google Drive letter) NuGet would wait on it for ever: the user's own folders then.
$cacheOnH = try { [IO.Directory]::CreateDirectory('H:\.nuget-cache').Exists } catch { $false }
if ($cacheOnH) {
    $env:NUGET_HTTP_CACHE_PATH = 'H:\.nuget-cache\http'
    $env:NUGET_PLUGINS_CACHE_PATH = 'H:\.nuget-cache\plugins'
    $env:NUGET_SCRATCH = 'H:\.nuget-cache\scratch'
} else {
    $env:NUGET_PACKAGES = Join-Path $env:USERPROFILE '.nuget\packages'
    $env:npm_config_cache = Join-Path $env:LOCALAPPDATA 'npm-cache'
}
# an SDK installed for this user only: the dotnet.exe of Program Files comes first on PATH and does not see it
$userDotnet = Join-Path $env:USERPROFILE '.dotnet'
if ((Test-Path (Join-Path $userDotnet 'sdk')) -and -not (Test-Path (Join-Path $env:ProgramFiles 'dotnet\sdk'))) {
    $env:DOTNET_ROOT = $userDotnet
    $env:PATH = "$userDotnet;$env:PATH"
}
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
