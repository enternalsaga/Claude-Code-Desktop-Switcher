$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '_TestHelper.ps1')
$root = Split-Path $PSScriptRoot -Parent
. (Join-Path $root 'src\Harness.SafeWrite.ps1')

# Everything happens under %TEMP%; no real profile or backup store is touched.
$tmp = New-TestTempDir
try {
    $script:SwitcherHome = Join-Path $tmp 'home'
    $work = Join-Path $tmp 'work'
    New-Item -ItemType Directory -Path $work | Out-Null
    $utf8 = New-Object Text.UTF8Encoding($false)
    function Read-All($p) { return [IO.File]::ReadAllText($p, $utf8) }
    function Get-IndexLines { $i = Join-Path (Get-SafeWriteBackupRoot) 'index.jsonl'; if (Test-Path -LiteralPath $i) { @([IO.File]::ReadAllLines($i) | Where-Object { $_ }) } else { @() } }
    function Get-BackupFiles { $r = Get-SafeWriteBackupRoot; if (Test-Path -LiteralPath $r) { @(Get-ChildItem -LiteralPath $r -Recurse -File | Where-Object { $_.Name -ne 'index.jsonl' }) } else { @() } }

    # create: a new file, no backup
    $a = Join-Path $work 'a.txt'
    Assert ((Write-FileSafe -Path $a -Text 'one' -Op 'test') -eq 'created') 'create: status'
    Assert ((Read-All $a) -eq 'one' -and (Get-BackupFiles).Count -eq 0) 'create: content or a backup was made'
    Assert (-not [IO.File]::ReadAllBytes($a).Count -eq 0 -and [IO.File]::ReadAllBytes($a)[0] -eq [byte][char]'o') 'create: BOM written'
    Assert (@(Get-ChildItem -LiteralPath $work -Force | Where-Object { $_.Name -like '*.tmp-*' }).Count -eq 0) 'create: temp file left'

    # replace backs up: the old content is in the store, with an index line
    Assert ((Write-FileSafe -Path $a -Text 'two' -Op 'test') -eq 'replaced') 'replace: status'
    Assert ((Read-All $a) -eq 'two') 'replace: new content'
    $b = @(Get-BackupFiles)
    Assert ($b.Count -eq 1 -and (Read-All $b[0].FullName) -eq 'one') 'replace: old content not in the store'
    $idx = @(Get-IndexLines | ForEach-Object { $_ | ConvertFrom-Json })
    Assert ($idx.Count -eq 1 -and $idx[0].original -eq $a -and $idx[0].op -eq 'test' -and $idx[0].backup -eq $b[0].FullName -and $idx[0].sha256.Length -eq 64 -and $idx[0].at) 'replace: index line'

    # unchanged: the same bytes write nothing and back up nothing
    Assert ((Write-FileSafe -Path $a -Text 'two' -Op 'test') -eq 'unchanged') 'unchanged: status'
    Assert ((Get-BackupFiles).Count -eq 1) 'unchanged: a backup was made'

    # bytes and a source file
    $src = Join-Path $work 'src.bin'; [IO.File]::WriteAllBytes($src, [byte[]](1, 2, 3, 255))
    $c = Join-Path $work 'sub\c.bin'
    Assert ((Write-FileSafe -Path $c -FromFile $src -Op 'test') -eq 'created' -and (Get-SafeWriteSha256 -Path $c) -eq (Get-SafeWriteSha256 -Path $src)) 'FromFile: not copied exactly (and the folder made)'
    Assert ((Write-FileSafe -Path $c -Bytes ([byte[]](9, 9)) -Op 'test') -eq 'replaced' -and [IO.File]::ReadAllBytes($c).Count -eq 2) 'Bytes: not replaced'

    # verify failure restores: the old content comes back and the error says so
    $v = Join-Path $work 'v.txt'; [void](Write-FileSafe -Path $v -Text 'old' -Op 'test')
    $before = (Get-BackupFiles).Count
    $msg = ''; try { [void](Write-FileSafe -Path $v -Text 'new' -Op 'test' -Verify { param($p, $s) $false }) } catch { $msg = $_.Exception.Message }
    Assert ($msg -like 'write-verify-failed:*' -and (Read-All $v) -eq 'old') "verify failure restores: '$msg' / '$(Read-All $v)'"
    Assert ((Get-BackupFiles).Count -eq $before) 'verify failure: a backup stayed behind'
    $msg = ''; $n = Join-Path $work 'n.txt'; try { [void](Write-FileSafe -Path $n -Text 'x' -Op 'test' -Verify { $false }) } catch { $msg = $_.Exception.Message }
    Assert ($msg -like 'write-verify-failed:*' -and -not (Test-Path -LiteralPath $n)) 'verify failure on a new file leaves it behind'
    Assert (@(Get-ChildItem -LiteralPath $work -Force | Where-Object { $_.Name -like '*.tmp-*' }).Count -eq 0) 'verify failure: temp file left'

    # locked target: it throws, the target is as it was, no temp file is left
    $l = Join-Path $work 'l.txt'; [void](Write-FileSafe -Path $l -Text 'locked-old' -Op 'test')
    $lock = New-Object IO.FileStream($l, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
    $threw = $false
    try { try { [void](Write-FileSafe -Path $l -Text 'locked-new' -Op 'test') } catch { $threw = $true } } finally { $lock.Dispose() }
    Assert $threw 'locked target: no error'
    Assert ((Read-All $l) -eq 'locked-old') 'locked target: content changed'
    Assert (@(Get-ChildItem -LiteralPath $work -Force | Where-Object { $_.Name -like '*.tmp-*' }).Count -eq 0) 'locked target: temp file left'

    # txn undo: two created files (one in a new folder) and one replaced file come back to what they were
    $r1 = Join-Path $work 'r1.txt'; [void](Write-FileSafe -Path $r1 -Text 'r1-old' -Op 'test')
    $txn = New-ChatWriteTxn -Op 'txn-test'
    [void](Write-FileSafe -Path (Join-Path $work 'new1.txt') -Text 'n1' -Txn $txn)
    [void](Write-FileSafe -Path (Join-Path $work 'deep\er\new2.txt') -Text 'n2' -Txn $txn)
    [void](Write-FileSafe -Path $r1 -Text 'r1-new' -Txn $txn)
    Assert ($txn.Created.Count -eq 2 -and $txn.Backups.Count -eq 1) 'txn: bookkeeping'
    $left = @(Undo-ChatWriteTxn -Txn $txn)
    Assert ($left.Count -eq 0) "txn undo: could not restore $($left -join ', ')"
    Assert (-not (Test-Path -LiteralPath (Join-Path $work 'new1.txt')) -and -not (Test-Path -LiteralPath (Join-Path $work 'deep'))) 'txn undo: created file or folder still there'
    Assert ((Read-All $r1) -eq 'r1-old') 'txn undo: replaced file not restored'
    Assert ($txn.Done) 'txn undo: not done'

    # a completed transaction keeps its backups and what it wrote
    $txn = New-ChatWriteTxn -Op 'txn-ok'
    [void](Write-FileSafe -Path $r1 -Text 'r1-kept' -Txn $txn)
    Complete-ChatWriteTxn -Txn $txn
    Assert ((Read-All $r1) -eq 'r1-kept' -and $txn.Done -and (Get-SafeWriteOpenTxns).Count -eq 0) 'txn complete'

    # retention: 7 versions of one path leave 5; a held backup survives; a backup older than 7 days goes (fake clock)
    $r = Join-Path $work 'ret.txt'
    1..8 | ForEach-Object { [void](Write-FileSafe -Path $r -Text "v$_" -Op 'ret'); Start-Sleep -Milliseconds 15 }
    $mine = @(Get-IndexLines | ForEach-Object { $_ | ConvertFrom-Json } | Where-Object { $_.original -eq $r })
    Assert ($mine.Count -eq 5 -and (@(Get-BackupFiles | Where-Object { $_.Name -like 'ret-*' }).Count -eq 5)) "retention: $($mine.Count) backups of one path (want 5)"
    Assert ((Read-All $mine[-1].backup) -eq 'v7') 'retention: the newest backup is not the one before the last write'
    $oldest = [string]$mine[0].backup
    Invoke-SafeWriteRetention -MaxPerPath 1 -Held @($oldest)
    $mine = @(Get-IndexLines | ForEach-Object { $_ | ConvertFrom-Json } | Where-Object { $_.original -eq $r })
    Assert ($mine.Count -eq 2 -and (Test-Path -LiteralPath $oldest)) "retention: a held backup was removed or too many stayed ($($mine.Count))"
    Invoke-SafeWriteRetention -Now ([DateTime]::UtcNow.AddDays(8))
    Assert ((Get-BackupFiles).Count -eq 0 -and (Get-IndexLines).Count -eq 0) 'retention: backups older than 7 days stayed'
    # an open transaction holds its backups
    $txn = New-ChatWriteTxn -Op 'held'
    [void](Write-FileSafe -Path $r -Text 'held-1' -Txn $txn)
    Invoke-SafeWriteRetention -Now ([DateTime]::UtcNow.AddDays(30))
    Assert ((Test-Path -LiteralPath $txn.Backups[0].Backup)) 'retention removed the backup of an open transaction'
    Complete-ChatWriteTxn -Txn $txn
    Invoke-SafeWriteRetention -MaxBytes 1
    Assert ((Get-BackupFiles).Count -eq 0) 'retention: the size limit did not remove the oldest'

    # bookkeeping after the file is in place never fails the write. A fresh store for these three.
    $script:SwitcherHome = Join-Path $tmp 'home2'
    $bk = Get-SafeWriteBackupRoot; New-Item -ItemType Directory -Path $bk -Force | Out-Null
    $f = Join-Path $work 'late.txt'; [void](Write-FileSafe -Path $f -Text 'v1' -Op 'late')
    # index failure after replace: index.jsonl is a folder, so the index line cannot be written
    New-Item -ItemType Directory -Path (Join-Path $bk 'index.jsonl') | Out-Null
    Assert ((Write-FileSafe -Path $f -Text 'v2' -Op 'late') -eq 'replaced' -and (Read-All $f) -eq 'v2') 'index failure after replace: the write was reported as failed'
    $txn = New-ChatWriteTxn -Op 'late-txn'
    Assert ((Write-FileSafe -Path $f -Text 'v3' -Txn $txn) -eq 'replaced' -and $txn.Backups.Count -eq 1) 'index failure: the replaced file is not in the transaction'
    [void](Undo-ChatWriteTxn -Txn $txn)
    Assert ((Read-All $f) -eq 'v2') 'index failure: undo did not restore the file'
    Remove-Item -LiteralPath (Join-Path $bk 'index.jsonl') -Recurse -Force
    # retention failure does not fail write: an index line with a date that cannot be read makes retention throw
    [IO.File]::WriteAllText((Join-Path $bk 'index.jsonl'), '{"at":"not a date","op":"x","original":"C:\\x","backup":"' + ((Join-Path $work 'late.txt') -replace '\\', '\\') + '","sha256":"0"}' + "`n")
    Assert ((Write-FileSafe -Path $f -Text 'v4' -Op 'late') -eq 'replaced' -and (Read-All $f) -eq 'v4') 'retention failure failed the write'
    # a date that ConvertFrom-Json turns into a DateTime (the \/Date()\/ form, as pwsh 7 does for ISO dates) is read
    $old = Join-Path $work 'olddate.bak'; [IO.File]::WriteAllText($old, 'old')
    [IO.File]::WriteAllText((Join-Path $bk 'index.jsonl'), '{"at":"\/Date(1700000000000)\/","op":"x","original":"C:\\y","backup":"' + ($old -replace '\\', '\\') + '","sha256":"0"}' + "`n")
    Invoke-SafeWriteRetention
    Assert (-not (Test-Path -LiteralPath $old)) 'a DateTime in the index line was not read (old backup stayed)'
} finally { Remove-TestTempDir $tmp }
Write-Output 'PASS: safe writes - create, replace with backup, unchanged, bytes and file sources, verify failure, locked target, transaction undo and complete, retention (per path, held, age, size).'
