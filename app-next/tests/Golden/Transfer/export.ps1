# Which way a chat goes from one app to another (Resolve-TransferMode), with all three adapters registered as the app does.
foreach ($f in 'Harness.Core.ps1', 'Harness.Claude.ps1', 'Harness.Codex.Profiles.ps1', 'Harness.Antigravity.Profiles.ps1') { . (Join-Path $RepoRoot "src\$f") }
Register-Harnesses
$names = 'antigravity', 'claude', 'codex'
$modes = foreach ($from in $names) { foreach ($to in $names) { [ordered]@{ from = $from; to = $to; mode = (Resolve-TransferMode -Source $from -Target $to) } } }
[ordered]@{ modes = @($modes) }
