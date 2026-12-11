<#
 Spike S21 (Task 0 of the Antigravity multi-account plan). FOR THE OWNER TO RUN: it needs real sign-ins with a test account.

 Risk to accept first: if Antigravity ignores the isolated environment, a sign-in here overwrites the computer's own
 Antigravity sign-in (Credential Manager entry gemini:antigravity), and the Default profile has to sign in again.

 Two throwaway homes under %TEMP%\agy-s21 (A and B) are used. The script reads no token bytes and no Credential Manager
 secret: only file names, sizes and the LastWritten time of the entry. It stops only the processes it started (and their
 children, or ones whose command line names %TEMP%\agy-s21), then deletes %TEMP%\agy-s21.

 Usage: S21-AgyIsolation.ps1 -Branch Cli    (row 1: agy login in A; rows 2-4 in the app)
        S21-AgyIsolation.ps1 -Branch Gui    (A signs in inside the app; rows 2-4)
 Record PASS or FAIL per row in docs\specs\261111-1200-multi-harness-spike-results.md as "S21": no emails, no token bytes.
#>
param(
    [Parameter(Mandatory)][ValidateSet('Cli', 'Gui')][string]$Branch,
    [string]$AppFolder = (Join-Path $env:LOCALAPPDATA 'Programs\Antigravity')
)
$ErrorActionPreference = 'Stop'

Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
public static class S21Cred {
  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
  struct CREDENTIAL { public int Flags; public int Type; public string TargetName; public string Comment;
    public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten; public int CredentialBlobSize; public IntPtr CredentialBlob;
    public int Persist; public int AttributeCount; public IntPtr Attributes; public string TargetAlias; public string UserName; }
  [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CredReadW(string t, int type, int f, out IntPtr p);
  [DllImport("advapi32.dll")] static extern void CredFree(IntPtr p);
  // the raw FILETIME: a write within the same second still shows. The secret is never looked at.
  public static string Stamp(string target) {
    IntPtr p; if (!CredReadW(target, 1, 0, out p)) return "absent";
    try { var c = (CREDENTIAL)Marshal.PtrToStructure(p, typeof(CREDENTIAL));
      return (((long)c.LastWritten.dwHighDateTime << 32) | (uint)c.LastWritten.dwLowDateTime).ToString(); } finally { CredFree(p); }
  }
}
'@

$root = Join-Path $env:TEMP 'agy-s21'
$app = Join-Path $AppFolder 'Antigravity.exe'
$server = Join-Path $AppFolder 'resources\bin\language_server.exe'
$cli = (Get-Command agy.exe -ErrorAction SilentlyContinue).Source
$started = @()

if (-not (Test-Path $app)) { throw "Antigravity.exe was not found at $app (use -AppFolder)." }
if ($Branch -eq 'Cli' -and -not $cli) { throw 'agy.exe was not found on PATH: use -Branch Gui.' }
if (Test-Path $root) { throw "$root already exists. Close what an earlier run left open and delete it first." }

foreach ($file in @($app, $server, $cli) | Where-Object { $_ -and (Test-Path $_) }) {
    '{0}  version={1}  sha256={2}' -f $file, (Get-Item $file).VersionInfo.ProductVersion, (Get-FileHash $file -Algorithm SHA256).Hash
}
$before = [S21Cred]::Stamp('gemini:antigravity')
"gemini:antigravity LastWritten (FILETIME) before: $before"
if ((Read-Host 'Type YES to accept the risk above and go on') -cne 'YES') { return }

# the child's environment only: this console's own is not changed
function Start-Isolated([string]$Exe, [string]$Arguments, [string]$Slot) {
    $info = New-Object Diagnostics.ProcessStartInfo $Exe, $Arguments
    $info.UseShellExecute = $false
    $userHome = Join-Path $root "$Slot\home"
    $info.EnvironmentVariables['USERPROFILE'] = $userHome
    $info.EnvironmentVariables['HOME'] = $userHome
    $info.EnvironmentVariables['AGY_CLI_FORCE_FILE_TOKEN_STORAGE'] = '1'
    foreach ($name in 'ANTIGRAVITY_GEMINI_DIR', 'ANTIGRAVITY_APP_DATA_DIR', 'JETSKI_OAUTH_TOKEN') { $info.EnvironmentVariables.Remove($name) }
    [Diagnostics.Process]::Start($info)
}

function Start-App([string]$Slot) {
    Start-Isolated $app ('--user-data-dir="{0}"' -f (Join-Path $root "$Slot\electron")) $Slot
}

function Show-State([string]$Row) {
    ''
    "== after $Row"
    foreach ($slot in 'A', 'B') {
        $userHome = Join-Path $root "$slot\home"
        $token = Get-Item (Join-Path $userHome '.gemini\jetski-standalone-oauth-token') -Force -ErrorAction SilentlyContinue
        '{0}: token file {1}' -f $slot, $(if ($token) { "present, $($token.Length) bytes" } else { 'absent' })
        Get-ChildItem $userHome -Recurse -File -Force -ErrorAction SilentlyContinue | Select-Object -First 40 |
            ForEach-Object { '   {0}' -f $_.FullName.Substring($userHome.Length + 1) }
    }
    $now = [S21Cred]::Stamp('gemini:antigravity')
    'gemini:antigravity: {0} ({1})' -f $(if ($now -eq $before) { 'unchanged' } else { 'CHANGED' }), $now
    # the command line of the main processes: S21 needs to know whether Default ever has --user-data-dir (names only)
    Get-CimInstance Win32_Process -Filter "Name='Antigravity.exe'" | Where-Object { $_.CommandLine -notmatch '--type=' } |
        ForEach-Object { '   main process {0}: {1}' -f $_.ProcessId, $(if ($_.CommandLine -match '--user-data-dir') { 'has --user-data-dir' } else { 'no --user-data-dir' }) }
}

# the processes this script started, their descendants, and any process that names the temp folder: never by name
function Stop-Started {
    $all = Get-CimInstance Win32_Process
    $ids = New-Object 'System.Collections.Generic.HashSet[int]'
    foreach ($p in $started) { if (-not $p.HasExited) { [void]$ids.Add($p.Id) } }
    foreach ($p in $all) { if ($p.ProcessId -ne $PID -and $p.CommandLine -and $p.CommandLine.Contains($root)) { [void]$ids.Add([int]$p.ProcessId) } }
    do {
        $more = $false
        foreach ($p in $all) { if ($ids.Contains([int]$p.ParentProcessId) -and $ids.Add([int]$p.ProcessId)) { $more = $true } }
    } while ($more)
    foreach ($id in $ids) { Stop-Process -Id $id -Force -ErrorAction SilentlyContinue }
}

try {
    foreach ($slot in 'A', 'B') {
        New-Item -ItemType Directory -Force (Join-Path $root "$slot\home"), (Join-Path $root "$slot\electron") | Out-Null
    }
    if ($Branch -eq 'Cli') {
        'Row 1: sign in with the TEST account in the CLI, then leave the CLI.'
        $login = Start-Isolated $cli 'login' 'A'
        $started += $login
        $login.WaitForExit()
        Show-State 'row 1 (CLI login in A)'
    }
    $started += Start-App 'A'
    if ($Branch -eq 'Cli') { 'Row 2: the app for A is starting. It should ask for no sign-in and show the test account.' }
    else { 'Row 2: the app for A is starting. Sign in with the TEST account.' }
    [void](Read-Host 'Press Enter when you have seen which account it shows')
    Show-State 'row 2 (app in A)'

    $started += Start-App 'B'
    'Rows 3 and 4: sign in inside the app for B (a second test account if you have one). Keep A open: each window must show its own account.'
    [void](Read-Host 'Press Enter when you have checked both windows')
    Show-State 'rows 3 and 4 (A and B open)'
}
finally {
    Stop-Started
    Start-Sleep -Seconds 2
    # rmdir removes a junction without following it
    if (Test-Path $root) { cmd.exe /c rmdir /s /q "$root" }
    if (Test-Path $root) { Write-Warning "$root could not be removed completely; delete it by hand." }
}
'Row 5: quit your own Antigravity completely, start it as usual, and check it still shows your account.'
