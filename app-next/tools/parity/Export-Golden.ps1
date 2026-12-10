# Writes the golden files of one area: what today's PowerShell functions give on the test fixtures, for ParityAssert.Golden.
#
# Each area brings its own tests\Golden\<Area>\export.ps1. It is dot-sourced with $RepoRoot set and returns one ordered dictionary,
# file name (no extension) -> value; keys inside the values are written as they are, so use camelCase, and [ordered] tables so the
# output does not change between runs. Export scripts read fixtures and temp folders only, never real profile data.
#   Export-Golden.ps1 -Area Foundations
#   -PassThru : write nothing, return file name -> JSON text (Test-Golden.ps1 uses it)
param([Parameter(Mandatory)][string]$Area, [switch]$PassThru)
$ErrorActionPreference = 'Stop'

$appRoot = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$RepoRoot = Split-Path $appRoot -Parent
$folder = Join-Path $appRoot "tests\Golden\$Area"
$script = Join-Path $folder 'export.ps1'
if (-not (Test-Path -LiteralPath $script)) { throw "No golden export for area '$Area': $script is missing." }

$values = . $script
if ($values -isnot [System.Collections.IDictionary]) { throw "$script must return one dictionary of file name -> value." }

$texts = [ordered]@{}
foreach ($name in $values.Keys) {
    # -InputObject keeps a one-item array an array; LF and a final newline, so a checkout's line endings never matter
    $texts["$name.json"] = ((ConvertTo-Json -InputObject $values[$name] -Depth 30) -replace "`r`n", "`n") + "`n"
}
if ($PassThru) { return $texts }

foreach ($file in $texts.Keys) {
    [IO.File]::WriteAllText((Join-Path $folder $file), $texts[$file], (New-Object Text.UTF8Encoding($false)))
    Write-Host "wrote tests\Golden\$Area\$file"
}
