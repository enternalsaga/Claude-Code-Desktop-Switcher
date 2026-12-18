# The check of this folder: host build, xUnit tests, UI type check, tests and build.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'env.ps1')
Push-Location $PSScriptRoot
try {
    dotnet build app-next.slnx --disable-build-servers; if ($LASTEXITCODE) { throw 'dotnet build failed' }
    dotnet test app-next.slnx --no-build --disable-build-servers; if ($LASTEXITCODE) { throw 'dotnet test failed' }
    Push-Location ui
    try {
        # also when the lock file is newer than what was installed from it: a stale node_modules breaks the type check
        $installed = Get-Item node_modules\.package-lock.json -ErrorAction SilentlyContinue
        if (-not $installed -or (Get-Item package-lock.json).LastWriteTimeUtc -gt $installed.LastWriteTimeUtc) { npm install; if ($LASTEXITCODE) { throw 'npm install failed' } }
        # into a git-ignored folder that is not ui\dist: a check must not put a new page under the host that is built
        npm run build -- --outDir ../host/bin/check-page --emptyOutDir; if ($LASTEXITCODE) { throw 'npm run build failed' }
        npm test; if ($LASTEXITCODE) { throw 'npm test failed' }
    } finally { Pop-Location }
} finally { Pop-Location }
