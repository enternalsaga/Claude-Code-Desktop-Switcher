# The check of this folder: host build, xUnit tests, UI type check and build.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'env.ps1')
Push-Location $PSScriptRoot
try {
    dotnet build app-next.slnx --disable-build-servers; if ($LASTEXITCODE) { throw 'dotnet build failed' }
    dotnet test app-next.slnx --no-build --disable-build-servers; if ($LASTEXITCODE) { throw 'dotnet test failed' }
    Push-Location ui
    try {
        if (-not (Test-Path node_modules)) { npm install; if ($LASTEXITCODE) { throw 'npm install failed' } }
        npm run build; if ($LASTEXITCODE) { throw 'npm run build failed' }
    } finally { Pop-Location }
} finally { Pop-Location }
