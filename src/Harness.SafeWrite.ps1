# Harness.SafeWrite.ps1 - one way to write a chat file: a temp file next to the target, a backup of what it replaces, an atomic
# put-in-place and a SHA-256 read-back. A transaction collects several writes so they can be undone as one unit. Backups go to
# $script:SwitcherHome\backups\<yyyyMMdd>\<op>-<HHmmssfff>-<leaf> with one line per backup in backups\index.jsonl
# { at, op, original, backup, sha256 }; retention keeps at most 5 per original path, 7 days and 200 MB, and never a backup
# that an open transaction holds. Plain functions, no UI. ASCII only.

# The open transactions of this process (a background job has its own copy of the functions, so the list is made on first use, not here).
function Get-SafeWriteOpenTxns {
    if ($null -eq $script:SafeWriteOpenTxns) { $script:SafeWriteOpenTxns = New-Object System.Collections.Generic.List[object] }
    return ,$script:SafeWriteOpenTxns
}

function Get-SafeWriteBackupRoot {
    if (-not $script:SwitcherHome) { throw 'SwitcherHome is not set, so there is no place for backups.' }
    return (Join-Path $script:SwitcherHome 'backups')
}

function Write-SafeWriteLog {
    param([string]$Message)
    if (Get-Command Write-HarnessLog -ErrorAction SilentlyContinue) { try { Write-HarnessLog $Message } catch { } }
}

function Get-SafeWriteSha256 {
    param([Parameter(Mandatory)][string]$Path)
    $fs = New-Object IO.FileStream($Path, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite)
    try {
        $sha = [Security.Cryptography.SHA256]::Create()
        try { return ([BitConverter]::ToString($sha.ComputeHash($fs)) -replace '-', '') } finally { $sha.Dispose() }
    } finally { $fs.Dispose() }
}

function New-ChatWriteTxn {
    param([Parameter(Mandatory)][string]$Op)
    $txn = [pscustomobject]@{ Op = $Op; Created = (New-Object System.Collections.Generic.List[string]); Backups = (New-Object System.Collections.Generic.List[object]); Dirs = (New-Object System.Collections.Generic.List[string]); Done = $false }
    (Get-SafeWriteOpenTxns).Add($txn)
    return $txn
}

# Creates the folders above a new file and remembers the ones it made, so an undo can take them away again.
function New-SafeWriteFolder {
    param([Parameter(Mandatory)][string]$Folder, $Txn)
    $missing = New-Object System.Collections.Generic.List[string]
    for ($d = $Folder; $d -and -not (Test-Path -LiteralPath $d); $d = Split-Path -Parent $d) { $missing.Add($d) }
    if ($missing.Count) {
        [void](New-Item -ItemType Directory -Path $Folder -Force)
        if ($Txn) { foreach ($m in $missing) { $Txn.Dirs.Add($m) } }
    }
}

# Copies the current target into the backup store and returns the backup path. The index line is written by the caller once the write has worked.
function Copy-SafeWriteBackup {
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][string]$Op)
    $now = [DateTime]::UtcNow
    $folder = Join-Path (Get-SafeWriteBackupRoot) $now.ToString('yyyyMMdd')
    [void](New-Item -ItemType Directory -Path $folder -Force)
    $base = '{0}-{1}-{2}' -f $Op, $now.ToString('HHmmssfff'), (Split-Path -Leaf $Path)
    $backup = Join-Path $folder $base
    for ($i = 1; Test-Path -LiteralPath $backup; $i++) { $backup = Join-Path $folder ($base + '.' + $i) }
    [IO.File]::Copy($Path, $backup)
    return $backup
}

function Add-SafeWriteIndexLine {
    param([Parameter(Mandatory)][string]$Op, [Parameter(Mandatory)][string]$Original, [Parameter(Mandatory)][string]$Backup)
    $line = ([ordered]@{ at = [DateTime]::UtcNow.ToString('o'); op = $Op; original = $Original; backup = $Backup; sha256 = (Get-SafeWriteSha256 -Path $Backup) } | ConvertTo-Json -Compress)
    [IO.File]::AppendAllText((Join-Path (Get-SafeWriteBackupRoot) 'index.jsonl'), $line + "`n", (New-Object Text.UTF8Encoding($false)))
}

# Writes -Text (UTF-8, no BOM), -Bytes or the content of -FromFile to -Path. Returns 'created', 'replaced' or 'unchanged'.
# -Verify { param($path, $expectedSha) <bool> } is a hook for tests; the default compares the SHA-256 of the file on disk.
function Write-FileSafe {
    param([Parameter(Mandatory)][string]$Path, [string]$Text, [byte[]]$Bytes, [string]$FromFile, $Txn, [string]$Op = 'write', [scriptblock]$Verify)
    $Path = [IO.Path]::GetFullPath($Path)
    $folder = Split-Path -Parent $Path
    $opName = $(if ($Txn) { $Txn.Op } else { $Op })
    $tmp = Join-Path $folder ('.{0}.tmp-{1}' -f (Split-Path -Leaf $Path), [guid]::NewGuid().ToString('N'))
    $backup = ''
    $isNew = -not (Test-Path -LiteralPath $Path)
    $result = ''
    try {
        New-SafeWriteFolder -Folder $folder -Txn $Txn
        if ($FromFile) { [IO.File]::Copy($FromFile, $tmp) }
        else {
            if ($PSBoundParameters.ContainsKey('Text')) { $Bytes = (New-Object Text.UTF8Encoding($false)).GetBytes($Text) }
            if ($null -eq $Bytes) { throw 'Write-FileSafe needs -Text, -Bytes or -FromFile.' }
            [IO.File]::WriteAllBytes($tmp, $Bytes)
        }
        $fs = New-Object IO.FileStream($tmp, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
        try { $fs.Flush($true) } finally { $fs.Dispose() }
        $expected = Get-SafeWriteSha256 -Path $tmp
        if (-not $isNew) {
            if ((Get-Item -LiteralPath $Path).Length -eq (Get-Item -LiteralPath $tmp).Length -and (Get-SafeWriteSha256 -Path $Path) -eq $expected) { return 'unchanged' }
            $backup = Copy-SafeWriteBackup -Path $Path -Op $opName
            [IO.File]::Replace($tmp, $Path, [NullString]::Value)
            $result = 'replaced'
            if ($Txn) { $Txn.Backups.Add(@{ Original = $Path; Backup = $backup }) }   # at once: from here on an undo must put the old file back
        } else {
            [IO.File]::Move($tmp, $Path)
            $result = 'created'
            if ($Txn) { $Txn.Created.Add($Path) }
        }
        $ok = $(if ($Verify) { [bool](& $Verify $Path $expected) } else { (Get-SafeWriteSha256 -Path $Path) -eq $expected })
        if (-not $ok) {
            if ($backup) { [IO.File]::Copy($backup, $Path, $true) } else { Remove-Item -LiteralPath $Path -Force -ErrorAction SilentlyContinue }
            if ($backup) { Remove-Item -LiteralPath $backup -Force -ErrorAction SilentlyContinue }
            if ($Txn) { [void]$Txn.Backups.RemoveAll([Predicate[object]]{ param($b) $b.Original -eq $Path }); [void]$Txn.Created.Remove($Path) }
            throw "write-verify-failed: $Path"
        }
        # The file is in place and checked: what follows is bookkeeping and must never turn a good write into an error.
        try {
            if ($backup) { Add-SafeWriteIndexLine -Op $opName -Original $Path -Backup $backup }
            if (-not $Txn) { Invoke-SafeWriteRetention }
        } catch { Write-SafeWriteLog "Backup bookkeeping failed for ${Path}: $($_.Exception.Message)" }
        return $result
    } catch {
        # a failed Replace leaves the target as it was; the copy made for it is of no use
        if ($backup -and -not $result -and (Test-Path -LiteralPath $backup)) { Remove-Item -LiteralPath $backup -Force -ErrorAction SilentlyContinue }
        throw
    } finally {
        if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue }
    }
}

# Takes back everything the transaction wrote: created files and folders are deleted, replaced files are restored from their backups,
# newest first. Never throws; returns the paths it could not put back.
function Undo-ChatWriteTxn {
    param([Parameter(Mandatory)]$Txn)
    $failed = New-Object System.Collections.Generic.List[string]
    for ($i = $Txn.Backups.Count - 1; $i -ge 0; $i--) {
        $b = $Txn.Backups[$i]
        try { [IO.File]::Copy([string]$b.Backup, [string]$b.Original, $true) } catch { $failed.Add([string]$b.Original) }
    }
    foreach ($p in @($Txn.Created)) {
        try { if (Test-Path -LiteralPath $p) { Remove-Item -LiteralPath $p -Force } } catch { $failed.Add($p) }
    }
    foreach ($d in @($Txn.Dirs | Sort-Object { $_.Length } -Descending)) {   # the deepest first
        try { if ((Test-Path -LiteralPath $d) -and -not @(Get-ChildItem -LiteralPath $d -Force).Count) { Remove-Item -LiteralPath $d -Force } } catch { $failed.Add($d) }
    }
    [void](Get-SafeWriteOpenTxns).Remove($Txn)
    $Txn.Done = $true
    return @($failed)
}

# The transaction worked: its backups stay (they are the history), the undo list is dropped and retention runs.
function Complete-ChatWriteTxn {
    param([Parameter(Mandatory)]$Txn)
    $Txn.Done = $true
    [void](Get-SafeWriteOpenTxns).Remove($Txn)
    try { Invoke-SafeWriteRetention } catch { }
}

function Invoke-SafeWriteRetention {
    param([int]$MaxPerPath = 5, [int]$MaxDays = 7, [long]$MaxBytes = 200MB, [string[]]$Held = @(), [DateTime]$Now = [DateTime]::UtcNow)
    $indexPath = Join-Path (Get-SafeWriteBackupRoot) 'index.jsonl'
    if (-not (Test-Path -LiteralPath $indexPath)) { return }
    $holdSet = @{}
    foreach ($h in @($Held) + @((Get-SafeWriteOpenTxns) | ForEach-Object { $_.Backups | ForEach-Object { $_.Backup } })) { if ($h) { $holdSet[[string]$h] = $true } }
    $entries = @(foreach ($l in [IO.File]::ReadAllLines($indexPath)) {
        if (-not $l.Trim()) { continue }
        try { $e = $l | ConvertFrom-Json } catch { continue }
        if ($e.backup -and (Test-Path -LiteralPath ([string]$e.backup))) {
            [pscustomobject]@{ At = $(if ($e.at -is [datetime]) { $e.at.ToUniversalTime() } else { [DateTime]::Parse([string]$e.at, [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::RoundtripKind).ToUniversalTime() }); Entry = $e; Line = $l; Size = (Get-Item -LiteralPath ([string]$e.backup)).Length }
        }
    })
    $drop = @{}
    foreach ($e in $entries) { if (($Now - $e.At).TotalDays -gt $MaxDays -and -not $holdSet[[string]$e.Entry.backup]) { $drop[[string]$e.Entry.backup] = $true } }
    foreach ($g in ($entries | Group-Object { ([string]$_.Entry.original).ToLowerInvariant() })) {
        $keep = 0
        foreach ($e in ($g.Group | Sort-Object At -Descending)) {
            if ($drop[[string]$e.Entry.backup]) { continue }
            $keep++
            if ($keep -gt $MaxPerPath -and -not $holdSet[[string]$e.Entry.backup]) { $drop[[string]$e.Entry.backup] = $true }
        }
    }
    $total = [long](($entries | Where-Object { -not $drop[[string]$_.Entry.backup] } | Measure-Object Size -Sum).Sum)
    foreach ($e in ($entries | Sort-Object At)) {
        if ($total -le $MaxBytes) { break }
        if ($drop[[string]$e.Entry.backup] -or $holdSet[[string]$e.Entry.backup]) { continue }
        $drop[[string]$e.Entry.backup] = $true; $total -= $e.Size
    }
    foreach ($b in @($drop.Keys)) {
        try { Remove-Item -LiteralPath $b -Force } catch { $drop.Remove($b) }
        $dir = Split-Path -Parent $b
        if ((Test-Path -LiteralPath $dir) -and -not @(Get-ChildItem -LiteralPath $dir -Force).Count) { Remove-Item -LiteralPath $dir -Force -ErrorAction SilentlyContinue }
    }
    $left = @($entries | Where-Object { -not $drop[[string]$_.Entry.backup] } | ForEach-Object { $_.Line })
    $tmp = $indexPath + '.tmp-' + [guid]::NewGuid().ToString('N')
    [IO.File]::WriteAllText($tmp, $(if ($left.Count) { ($left -join "`n") + "`n" } else { '' }), (New-Object Text.UTF8Encoding($false)))
    [IO.File]::Replace($tmp, $indexPath, [NullString]::Value)
}
