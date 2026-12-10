# Regenerates the golden files in memory and fails when a committed one differs, is missing, or is no longer produced.
#   Test-Golden.ps1 -Area Foundations
#   Test-Golden.ps1 -All
param([string]$Area, [switch]$All)
$ErrorActionPreference = 'Stop'
if (-not $Area -and -not $All) { throw 'Give -Area <name> or -All.' }

$golden = Join-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) 'tests\Golden'
$areas = @($(if ($All) { Get-ChildItem -LiteralPath $golden -Directory | Where-Object { Test-Path (Join-Path $_.FullName 'export.ps1') } | ForEach-Object Name } else { $Area }))

$bad = New-Object Collections.Generic.List[string]
foreach ($a in $areas) {
    $texts = & (Join-Path $PSScriptRoot 'Export-Golden.ps1') -Area $a -PassThru
    $folder = Join-Path $golden $a
    foreach ($file in $texts.Keys) {
        $path = Join-Path $folder $file
        if (-not (Test-Path -LiteralPath $path)) { $bad.Add("$a\$file is not committed"); continue }
        if (([IO.File]::ReadAllText($path) -replace "`r`n", "`n") -cne $texts[$file]) { $bad.Add("$a\$file differs from what PowerShell gives now") }
    }
    foreach ($f in @(Get-ChildItem -LiteralPath $folder -File -Filter '*.json')) {
        if (-not $texts.Contains($f.Name)) { $bad.Add("$a\$($f.Name) is no longer produced") }
    }
}
if ($bad.Count) { $bad | ForEach-Object { Write-Host "golden: $_" }; throw "$($bad.Count) golden file(s) out of date." }
Write-Host "golden: $($areas -join ', ') match"
