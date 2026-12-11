<#
 Spike S21 (Task 0 of the Antigravity multi-account plan). FOR THE OWNER TO RUN: it needs real sign-ins with a test account.

 Risk to accept first: if Antigravity ignores the isolated environment, a sign-in here overwrites the computer's own
 Antigravity sign-in (Credential Manager entry gemini:antigravity), and the Default profile has to sign in again.

 Two throwaway homes under %TEMP%\agy-s21 (slots A and B). No token bytes and no credential secret are read: only file
 names, sizes, and the LastWritten time of the credential entry. The real ~\.gemini is not looked at. Do not copy emails
 into any record. Windows PowerShell 5.1.

   Prepare  -Slot A         make the slot, print versions and hashes, remember the credential time (first run only)
   Launch   -Slot A -Branch Cli|Gui   start agy login (its own window) or Antigravity with the isolated environment
   Report   -Slot A         what the slot holds now, whether the credential entry changed, and the app's main processes
   Cleanup                  stop what Launch started (by PID) and delete %TEMP%\agy-s21
 Add -WhatIf to Prepare, Launch or Cleanup to see what it would do.

 Record PASS or FAIL per row in docs\specs\261111-1200-multi-harness-spike-results.md as "S21".
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][ValidateSet('Prepare', 'Launch', 'Report', 'Cleanup')][string]$Step,
    [ValidateSet('A', 'B')][string]$Slot,
    [ValidateSet('Cli', 'Gui')][string]$Branch,
    [string]$AppFolder = (Join-Path $env:LOCALAPPDATA 'Programs\Antigravity')
)
$ErrorActionPreference = 'Stop'
# loaded here, or -WhatIf prints a line for each alias the module adds on first use
$dryRun = $WhatIfPreference
$WhatIfPreference = $false
Import-Module CimCmdlets
$WhatIfPreference = $dryRun

Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
public static class S21Cred {
  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
  struct CREDENTIAL { public int Flags; public int Type; public string TargetName; public string Comment;
    public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten; public int CredentialBlobSize; public IntPtr CredentialBlob;
    public int Persist; public int AttributeCount; public IntPtr Attributes; public string TargetAlias; public string UserName; }
  [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CredEnumerateW(string filter, int flags, out int count, out IntPtr list);
  [DllImport("advapi32.dll")] static extern void CredFree(IntPtr p);
  // "absent", or the raw FILETIME so that a write within the same second still shows. The secret is never looked at.
  public static string Stamp(string target) {
    int count; IntPtr list; if (!CredEnumerateW(target, 0, out count, out list)) {
      int error = Marshal.GetLastWin32Error(); if (error == 1168) return "absent"; throw new System.ComponentModel.Win32Exception(error); }
    try { for (int i = 0; i < count; i++) {
        var c = (CREDENTIAL)Marshal.PtrToStructure(Marshal.ReadIntPtr(list, i * IntPtr.Size), typeof(CREDENTIAL));
        if (c.TargetName == target) return "present " + (((long)c.LastWritten.dwHighDateTime << 32) | (uint)c.LastWritten.dwLowDateTime); }
      return "absent"; } finally { CredFree(list); }
  }
}
'@

$root = Join-Path $env:TEMP 'agy-s21'
$beforeFile = Join-Path $root 'cred-before.txt'
$app = Join-Path $AppFolder 'Antigravity.exe'
$server = Join-Path $AppFolder 'resources\bin\language_server.exe'

if ($Step -ne 'Cleanup' -and -not $Slot) { throw "-Step $Step needs -Slot A or B." }
if ($Step -eq 'Launch' -and -not $Branch) { throw '-Step Launch needs -Branch Cli or Gui.' }
if ($Slot) {
    $slotHome = Join-Path $root "$Slot\home"
    $electron = Join-Path $root "$Slot\electron"
    $pidFile = Join-Path $root "$Slot\pid.txt"
}

function Find-Cli {
    $places = @((Join-Path $env:LOCALAPPDATA 'agy\bin\agy.exe'), (Join-Path $env:USERPROFILE '.local\bin\agy.exe'),
        (Join-Path $AppFolder 'resources\bin\agy.exe'))
    $onPath = (Get-Command agy.exe -ErrorAction SilentlyContinue).Source
    Write-Host "agy.exe looked for on PATH and at: $($places -join '; ')"
    if ($onPath) { return $onPath }
    $places | Where-Object { Test-Path $_ } | Select-Object -First 1
}

function Show-Versions {
    foreach ($file in @($app, $server, (Find-Cli))) {
        if ($file -and (Test-Path $file)) {
            '{0}  version={1}  sha256={2}' -f $file, (Get-Item $file).VersionInfo.ProductVersion, (Get-FileHash $file -Algorithm SHA256).Hash
        } else { "not found: $file" }
    }
}

# the main processes only: what a real launch looks like (with or without --user-data-dir)
function Show-MainProcesses {
    '== Antigravity main processes'
    Get-CimInstance Win32_Process -Filter "Name='Antigravity.exe'" | Where-Object { $_.CommandLine -notmatch '--type=' } |
        ForEach-Object { '   {0}: {1}' -f $_.ProcessId, $_.CommandLine }
}

# the child's environment: set here for the moment of the start, then put back
function Start-Isolated([string]$Exe, [string]$Arguments) {
    $changed = @{ USERPROFILE = $slotHome; HOME = $slotHome; AGY_CLI_FORCE_FILE_TOKEN_STORAGE = '1'
        ANTIGRAVITY_GEMINI_DIR = $null; ANTIGRAVITY_APP_DATA_DIR = $null; JETSKI_OAUTH_TOKEN = $null }
    $old = @{}
    foreach ($name in $changed.Keys) { $old[$name] = [Environment]::GetEnvironmentVariable($name) }
    try {
        foreach ($name in $changed.Keys) { [Environment]::SetEnvironmentVariable($name, $changed[$name]) }
        Start-Process -FilePath $Exe -ArgumentList $Arguments -PassThru
    } finally {
        foreach ($name in $old.Keys) { [Environment]::SetEnvironmentVariable($name, $old[$name]) }
    }
}

switch ($Step) {
    'Prepare' {
        Show-Versions
        New-Item -ItemType Directory -Force $slotHome, $electron | Out-Null
        $now = [S21Cred]::Stamp('gemini:antigravity')
        # not overwritten: preparing slot B after a sign-in in A must not move the starting point
        if (Test-Path $beforeFile) { "credential before (kept): $(Get-Content $beforeFile)" }
        else { Set-Content $beforeFile $now; "credential before: $now" }
    }
    'Launch' {
        if (-not (Test-Path $slotHome) -and -not $WhatIfPreference) { throw "Run -Step Prepare -Slot $Slot first." }
        if ($Branch -eq 'Cli') {
            $exe = Find-Cli
            if (-not $exe) { throw 'agy.exe was not found: use -Branch Gui.' }
            $arguments = 'login'
        } else {
            $exe = $app
            if (-not (Test-Path $exe)) { throw "Antigravity.exe was not found at $exe (use -AppFolder)." }
            $arguments = '--user-data-dir="{0}"' -f $electron
        }
        "USERPROFILE=$slotHome HOME=$slotHome AGY_CLI_FORCE_FILE_TOKEN_STORAGE=1 (removed: ANTIGRAVITY_GEMINI_DIR ANTIGRAVITY_APP_DATA_DIR JETSKI_OAUTH_TOKEN)"
        "command: `"$exe`" $arguments"
        if ($PSCmdlet.ShouldProcess($exe, "start with the isolated environment of slot $Slot")) {
            $process = Start-Isolated $exe $arguments
            # the start time goes with the PID, so that a reused PID is never stopped
            Add-Content $pidFile ('{0} {1}' -f $process.Id, $process.StartTime.ToUniversalTime().Ticks)
            "started PID $($process.Id)"
        }
    }
    'Report' {
        $token = Get-Item (Join-Path $slotHome '.gemini\jetski-standalone-oauth-token') -Force -ErrorAction SilentlyContinue
        'token file: {0}' -f $(if ($token) { "present, $($token.Length) bytes" } else { 'absent' })
        '== files under the slot home (path, bytes)'
        Get-ChildItem $slotHome -Recurse -File -Force -ErrorAction SilentlyContinue |
            ForEach-Object { '   {0}  {1}' -f $_.FullName.Substring($slotHome.Length + 1), $_.Length }
        $now = [S21Cred]::Stamp('gemini:antigravity')
        if (Test-Path $beforeFile) {
            $before = Get-Content $beforeFile
            'gemini:antigravity: {0} (before: {1}, now: {2})' -f $(if ($now -eq $before) { 'UNCHANGED' } else { 'CHANGED' }), $before, $now
        } else { "gemini:antigravity: no starting point (run Prepare first); now: $now" }
        Show-MainProcesses
    }
    'Cleanup' {
        $all = @(Get-CimInstance Win32_Process)
        $ids = New-Object 'System.Collections.Generic.HashSet[int]'
        foreach ($file in Get-ChildItem (Join-Path $root '*\pid.txt') -ErrorAction SilentlyContinue) {
            foreach ($line in Get-Content $file.FullName) {
                $id, $ticks = $line -split ' '
                $same = Get-Process -Id $id -ErrorAction SilentlyContinue
                if ($same -and $same.StartTime.ToUniversalTime().Ticks -ne [long]$ticks) { continue }  # another process now
                # a child is younger than the process that was started, whether that one is still there or not
                $family = New-Object 'System.Collections.Generic.HashSet[int]'
                [void]$family.Add([int]$id)
                do {
                    $more = $false
                    foreach ($p in $all) {
                        if ($family.Contains([int]$p.ParentProcessId) -and $p.CreationDate.ToUniversalTime().Ticks -ge [long]$ticks -and
                            $family.Add([int]$p.ProcessId)) { $more = $true }
                    }
                } while ($more)
                if (-not $same) { [void]$family.Remove([int]$id) }
                $ids.UnionWith($family)
            }
        }
        foreach ($id in $ids) {
            if ($PSCmdlet.ShouldProcess("PID $id", 'stop')) { Stop-Process -Id $id -Force -ErrorAction SilentlyContinue }
        }
        if ((Test-Path $root) -and $PSCmdlet.ShouldProcess($root, 'delete')) {
            Start-Sleep -Seconds 2
            # rmdir removes a junction without following it
            cmd.exe /c rmdir /s /q "$root"
            if (Test-Path $root) { Write-Warning "$root could not be removed completely: close what still uses it and delete it." }
        }
        # not stopped: only what was started by PID is. Close these by hand if they are left.
        Get-CimInstance Win32_Process | Where-Object { $_.ProcessId -ne $PID -and $_.CommandLine -and $_.CommandLine.Contains($root) } |
            ForEach-Object { Write-Warning "still running with $root in its command line: PID $($_.ProcessId) $($_.Name)" }
        'Last check (row 5): quit your own Antigravity completely, start it as usual, and see that it still shows your account.'
    }
}
