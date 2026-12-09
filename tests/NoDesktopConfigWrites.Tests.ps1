$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '_TestHelper.ps1')
$root = Split-Path $PSScriptRoot -Parent

# The switcher must never write Claude Desktop's own config files (spec Part C). This scans the code with the PowerShell
# parser: a write call with a string literal naming one of these files is a failure. Comments are not code, so they are ignored.
$protected = 'claude_desktop_config.json', 'Local State', 'Preferences'
$writeCmds = 'Set-Content', 'Out-File', 'Add-Content', 'Write-FileSafe', 'Copy-Item', 'Move-Item', 'Rename-Item', 'New-Item'
$writeMethods = 'WriteAllText', 'WriteAllBytes', 'WriteAllLines', 'AppendAllText', 'AppendAllLines', 'Copy', 'Move', 'Replace', 'Create', 'OpenWrite'

function Find-ProtectedWrites([string]$File) {
    $tokens = $null; $errs = $null
    $ast = [Management.Automation.Language.Parser]::ParseFile($File, [ref]$tokens, [ref]$errs)
    if ($errs.Count) { throw "Parse errors in ${File}" }
    $hits = New-Object Collections.Generic.List[string]
    $strings = { param($n) $n -is [Management.Automation.Language.StringConstantExpressionAst] -or $n -is [Management.Automation.Language.ExpandableStringExpressionAst] }
    $mentions = {
        param($node)
        foreach ($s in $node.FindAll($strings, $true)) { foreach ($p in $protected) { if ($s.Extent.Text.IndexOf($p, [StringComparison]::OrdinalIgnoreCase) -ge 0) { return $true } } }
        return $false
    }
    foreach ($c in $ast.FindAll({ param($n) $n -is [Management.Automation.Language.CommandAst] }, $true)) {
        if ($writeCmds -contains $c.GetCommandName() -and (& $mentions $c)) { $hits.Add("${File}:$($c.Extent.StartLineNumber): $($c.Extent.Text.Split("`n")[0].Trim())") }
    }
    foreach ($m in $ast.FindAll({ param($n) $n -is [Management.Automation.Language.InvokeMemberExpressionAst] }, $true)) {
        if ($m.Member.Extent.Text -in $writeMethods -and $m.Expression.Extent.Text -match 'IO\.File' -and (& $mentions $m)) { $hits.Add("${File}:$($m.Extent.StartLineNumber): $($m.Extent.Text.Split("`n")[0].Trim())") }
    }
    return $hits.ToArray()
}

# 1. The scanner works: each shape of write is flagged, and comments and plain reads are not.
$tmp = New-TestTempDir
try {
    $bad = Join-Path $tmp 'bad.ps1'
    [IO.File]::WriteAllText($bad, @'
Set-Content -LiteralPath "C:\x\claude_desktop_config.json" -Value 'x'
'y' | Out-File -FilePath 'D:\a\Local State'
Copy-Item -LiteralPath $src -Destination 'E:\p\Preferences'
[IO.File]::WriteAllText("$dir\claude_desktop_config.json", 'z')
Write-FileSafe -Path 'F:\q\Preferences' -Content 'k'
'@)
    Assert (@(Find-ProtectedWrites $bad).Count -eq 5) "the scanner flags all five write shapes, got $(@(Find-ProtectedWrites $bad).Count)"
    $ok = Join-Path $tmp 'ok.ps1'
    [IO.File]::WriteAllText($ok, @'
# Set-Content -Path 'claude_desktop_config.json' would be a bug (this is a comment)
$x = Get-Content -LiteralPath 'C:\a\Local State' -Raw
$y = [IO.File]::ReadAllText('C:\a\claude_desktop_config.json')
Set-Content -LiteralPath 'C:\a\settings.json' -Value $x
'@)
    Assert (@(Find-ProtectedWrites $ok).Count -eq 0) 'comments and reads are not flagged'
} finally { Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue }

# 2. The switcher itself never writes them.
$files = @(Get-Item -LiteralPath (Join-Path $root 'ClaudeSwitcher.ps1')) + @(Get-ChildItem -LiteralPath (Join-Path $root 'src') -Filter '*.ps1' -File)
$found = @($files | ForEach-Object { Find-ProtectedWrites $_.FullName })
Assert ($found.Count -eq 0) ("the switcher writes a Claude Desktop config file:`n" + ($found -join "`n"))

Write-Output "PASS: NoDesktopConfigWrites - scanner proven on samples; $($files.Count) files have no write to Claude Desktop's own config."
