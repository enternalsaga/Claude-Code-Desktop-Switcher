# Dot-sourced by dev.ps1 and check.ps1. Process-level only (nothing is written to the user or system environment): keeps NuGet's
# HTTP, plugin and scratch caches on H: too. nuget.config only moves the package folder.
$env:NUGET_HTTP_CACHE_PATH = 'H:\.nuget-cache\http'
$env:NUGET_PLUGINS_CACHE_PATH = 'H:\.nuget-cache\plugins'
$env:NUGET_SCRATCH = 'H:\.nuget-cache\scratch'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
