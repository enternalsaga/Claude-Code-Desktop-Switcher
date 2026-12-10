# One command for the dev loop: Vite on a free port (from 5317) plus `dotnet watch` for the host, which loads the Vite URL.
# Ctrl+C or closing the watcher stops both; only the processes started here are stopped.
#   -Dist : no dev server, the host loads ui\dist from disk (run `npm run build` in ui first).
param([switch]$Dist, [int]$CdpPort = 0, [switch]$NoDevTools)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'env.ps1')

$hostArgs = @()
if ($CdpPort) { $hostArgs += @('--cdp-port', $CdpPort) }
if ($NoDevTools) { $hostArgs += '--no-devtools' }
$project = Join-Path $PSScriptRoot 'host\Switcher.Host.csproj'

if ($Dist) { dotnet run --project $project -- @hostArgs; return }

$ui = Join-Path $PSScriptRoot 'ui'
if (-not (Test-Path (Join-Path $ui 'node_modules'))) { Push-Location $ui; try { npm install } finally { Pop-Location } }

$port = 5317
while ($true) {
    $probe = New-Object Net.Sockets.TcpListener([Net.IPAddress]::Loopback, $port)
    try { $probe.Start(); $probe.Stop(); break } catch { $port++ }
}
$url = "http://127.0.0.1:$port"
$vite = Start-Process -FilePath 'node' -ArgumentList @('node_modules/vite/bin/vite.js', '--host', '127.0.0.1', '--port', $port, '--strictPort') -WorkingDirectory $ui -PassThru -NoNewWindow
try {
    $env:DOTNET_WATCH_RESTART_ON_RUDE_EDIT = '1'
    dotnet watch --non-interactive --project $project run -- --dev-url $url @hostArgs
} finally {
    if ($vite -and -not $vite.HasExited) { Stop-Process -Id $vite.Id -Force }
}
