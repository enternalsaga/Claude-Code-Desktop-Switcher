# Ui.McpBridge.ps1 - MCP bridge dialog and its background work. ASCII only.

function Get-McpBackgroundFunctionNames {
    return @('Protect-TranscriptText', 'Get-SecretPatterns', 'Invoke-SecretScan', 'Write-HarnessLog', 'Get-McpServerName', 'Get-McpServerPath',
        'Get-McpServerSpec', 'Get-McpRegisterNote', 'Protect-McpErrorText', 'Write-McpLog', 'Format-McpProcessArguments', 'Invoke-McpDefaultRun',
        'Test-McpNode', 'ConvertTo-McpClaudeJson', 'Test-McpOutputMatchesPath', 'Resolve-McpCliState', 'Register-McpClaude', 'Unregister-McpClaude',
        'Get-McpClaudeState', 'Invoke-WithCodexEnv', 'Get-CodexProfiles', 'Get-CodexProfilesRoot', 'Get-CodexRunningMap', 'Get-CodexLabels',
        'Find-CodexInstall', 'Register-McpCodex', 'Unregister-McpCodex', 'Get-McpCodexState', 'Get-McpAgyDefaultConfigPath', 'Read-McpAgyConfig',
        'Write-McpJsonAtomic', 'Register-McpAgy', 'Unregister-McpAgy', 'Get-McpAgyState', 'Test-McpAgyRunning', 'Test-ProfileIdle',
        'Find-AgyMainProcessId', 'Get-AntigravityProfiles', 'Get-AgyHooks', 'Get-AgyAppDefinitions', 'Find-AntigravityInstall',
        'Test-McpCodexPathSafe', 'Get-McpDialogRows', 'Invoke-McpTargetAction', 'Get-MirrorField', 'New-MirrorRunspace',
        'Invoke-McpStepWithTimeout', 'Get-McpBackgroundFunctionNames')
}

function Invoke-McpStepWithTimeout {
    param([Parameter(Mandatory)][scriptblock]$Script, [hashtable]$Arguments = @{}, [string[]]$FunctionNames = @(), [int]$TimeoutMs = 60000)
    $rs = New-MirrorRunspace -FunctionNames $FunctionNames; $ps = [powershell]::Create(); $ps.Runspace = $rs
    [void]$ps.AddScript($Script.ToString()).AddArgument($Arguments); $handle = $ps.BeginInvoke()
    if (-not $handle.AsyncWaitHandle.WaitOne($TimeoutMs)) {
        try { $ps.Stop() } catch { }; try { $ps.Dispose() } catch { }; try { $rs.Dispose() } catch { }
        return @{ TimedOut = $true; Result = $null; Error = 'Timed out' }
    }
    try { return @{ TimedOut = $false; Result = (@($ps.EndInvoke($handle) | Select-Object -Last 1)); Error = $null } }
    catch { if ($_.Exception.Message -like 'timeout:*') { return @{ TimedOut = $true; Result = $null; Error = 'Timed out' } }; return @{ TimedOut = $false; Result = $null; Error = $_.Exception.Message } }
    finally { try { $ps.Dispose() } catch { }; try { $rs.Dispose() } catch { } }
}

function Start-McpDialogJob {
    param([Parameter(Mandatory)][ValidateSet('probe', 'register', 'remove')][string]$Mode, [array]$Targets = @(), $Spec = $null, [string]$ServerPath = '', [int]$TimeoutMs = 60000)
    $rs = New-MirrorRunspace -FunctionNames (Get-McpBackgroundFunctionNames); $ps = [powershell]::Create(); $ps.Runspace = $rs
    $script = {
        param($Mode, $Targets, $Spec, $ServerPath, $TimeoutMs)
        $fn = Get-McpBackgroundFunctionNames
        if ($Mode -eq 'probe') {
            $nc = Test-McpNode; $states = New-Object Collections.Generic.List[object]
            $cr = Invoke-McpStepWithTimeout -Script { param($a) Get-McpClaudeState -ServerPath $a.S } -Arguments @{ S = $ServerPath } -FunctionNames $fn -TimeoutMs $TimeoutMs
            $states.Add(@{ Key = 'claude'; Harness = 'claude'; Name = 'Claude Code'; TargetDesc = '~/.claude.json (via claude mcp)'; Profile = $null; State = $(if ($cr.TimedOut) { 'timeout' } elseif ($cr.Error) { 'no-cli' } else { [string]$cr.Result }); Reason = $(if ($cr.TimedOut) { 'Timed out' } elseif ($cr.Error) { $cr.Error } else { '' }) })
            foreach ($p in @(Get-CodexProfiles)) {
                $xr = Invoke-McpStepWithTimeout -Script { param($a) Get-McpCodexState -Profile $a.P -ServerPath $a.S } -Arguments @{ P = $p; S = $ServerPath } -FunctionNames $fn -TimeoutMs $TimeoutMs
                $states.Add(@{ Key = "codex:$($p.Id)"; Harness = 'codex'; Name = "Codex / $($p.Name)"; TargetDesc = "$($p.Name) config.toml (via codex mcp)"; Profile = $p; State = $(if ($xr.TimedOut) { 'timeout' } elseif ($xr.Error) { 'no-cli' } else { [string]$xr.Result }); Reason = $(if ($xr.TimedOut) { 'Timed out' } elseif ($xr.Error) { $xr.Error } else { '' }) })
            }
            $states.Add(@{ Key = 'antigravity'; Harness = 'antigravity'; Name = 'Antigravity'; TargetDesc = (Get-McpAgyDefaultConfigPath); Profile = $null; State = (Get-McpAgyState -ServerPath $ServerPath); Reason = '' })
            return @{ NodeCheck = $nc; Rows = @(Get-McpDialogRows -States $states.ToArray() -NodeCheck $nc -ServerPath $ServerPath) }
        }
        $outcomes = @{}
        foreach ($row in @($Targets)) {
            $st = Invoke-McpStepWithTimeout -Script { param($a) Invoke-McpTargetAction -Row $a.R -Action $a.A -Spec $a.S } -Arguments @{ R = $row; A = $Mode; S = $Spec } -FunctionNames $fn -TimeoutMs $TimeoutMs
            $outcomes[$row.Key] = $(if ($st.TimedOut) { @{ State = 'timeout'; Reason = 'Timed out'; RestartNeeded = $false } } elseif ($st.Error) { @{ State = 'error'; Reason = $st.Error; RestartNeeded = $false } } else { @{ State = 'ok'; Reason = ''; RestartNeeded = [bool](Get-MirrorField $st.Result 'RestartNeeded' $false) } })
        }
        return @{ Outcomes = $outcomes }
    }
    [void]$ps.AddScript($script.ToString()).AddArgument($Mode).AddArgument($Targets).AddArgument($Spec).AddArgument($ServerPath).AddArgument($TimeoutMs)
    return [pscustomobject]@{ Mode = $Mode; PowerShell = $ps; Runspace = $rs; Handle = $ps.BeginInvoke() }
}

function Get-McpPostActionStatus {
    param([string]$Action = '', $Outcomes = $null)
    if ($Outcomes -and @($Outcomes.Values | Where-Object { $_.RestartNeeded }).Count) { return 'Antigravity needs a restart to pick this up.' }
    if ($Action -eq 'register' -and $Outcomes -and $Outcomes.ContainsKey('antigravity') -and $Outcomes['antigravity'].State -eq 'ok') { return (Get-McpRegisterNote -Target 'antigravity') }
    return 'Ready.'
}

function New-McpBridgeForm {
    param($Owner = $null, [scriptblock]$ProbeRunner = $null)
    $s = Get-MainUiStyle; $dlg = New-Object System.Windows.Forms.Form
    $dlg.Text = 'MCP bridge (harness-transcripts)'; $dlg.Size = New-Object System.Drawing.Size(780, 420)
    $dlg.StartPosition = 'CenterParent'; $dlg.FormBorderStyle = 'FixedDialog'; $dlg.MaximizeBox = $false; $dlg.MinimizeBox = $false; $dlg.BackColor = $s.Bg
    $list = New-Object System.Windows.Forms.ListView; $list.View = 'Details'; $list.CheckBoxes = $true; $list.FullRowSelect = $true; $list.ShowItemToolTips = $true
    $list.Location = New-Object System.Drawing.Point(12, 12); $list.Size = New-Object System.Drawing.Size(740, 270)
    foreach ($c in @(@('Target', 140), @('State', 80), @('Changes', 180), @('Note', 230), @('Reason', 110))) { [void]$list.Columns.Add($c[0], $c[1]) }
    $status = New-Object System.Windows.Forms.Label; $status.Location = New-Object System.Drawing.Point(12, 290); $status.Size = New-Object System.Drawing.Size(740, 24); $status.ForeColor = $s.Muted; $status.Text = 'Working...'
    $btnReg = New-MainButton -Text 'Register selected' -X 12 -Width 140; $btnReg.Location = New-Object System.Drawing.Point(12, 326); $btnReg.Enabled = $false
    $btnRem = New-MainButton -Text 'Remove selected' -X 162 -Width 140; $btnRem.Location = New-Object System.Drawing.Point(162, 326); $btnRem.Enabled = $false
    $btnClose = New-MainButton -Text 'Close' -X 642 -Width 110; $btnClose.Location = New-Object System.Drawing.Point(642, 326); $btnClose.DialogResult = 'Cancel'
    foreach ($c in $list, $status, $btnReg, $btnRem, $btnClose) { $dlg.Controls.Add($c) }; $dlg.CancelButton = $btnClose
    $ctx = @{ Form = $dlg; List = $list; Status = $status; RegisterButton = $btnReg; RemoveButton = $btnRem; Job = $null; Rows = @(); Spec = $null; ServerPath = (Get-McpServerPath); Timer = $null; LastOutcomes = $null; LastAction = '' }
    $fill = {
        param($rows, $outcomes)
        $list.BeginUpdate(); $list.Items.Clear()
        foreach ($r in @($rows)) {
            if ($outcomes -and $outcomes.ContainsKey($r.Key) -and $outcomes[$r.Key].State -eq 'timeout') { $r.State = 'timeout'; $r.Reason = 'Timed out' }
            elseif ($outcomes -and $outcomes.ContainsKey($r.Key) -and $outcomes[$r.Key].Reason) { $r.Reason = $outcomes[$r.Key].Reason }
            elseif ($outcomes -and $outcomes.ContainsKey($r.Key) -and $outcomes[$r.Key].RestartNeeded) { $r.Reason = 'Antigravity needs a restart to pick this up.' }
            $it = New-Object System.Windows.Forms.ListViewItem([string]$r.Name); $it.Tag = $r; $it.Checked = [bool]$r.Checked; $it.ToolTipText = [string]$r.Note
            foreach ($v in $r.State, $r.Changes, $r.Note, $r.Reason) { [void]$it.SubItems.Add([string]$v) }; [void]$list.Items.Add($it)
        }
        $list.EndUpdate(); $btnReg.Enabled = [bool](@($rows | Where-Object { $_.CanRegister }).Count); $btnRem.Enabled = [bool](@($rows | Where-Object { $_.CanRemove }).Count)
    }.GetNewClosure()
    $startProbe = {
        if ($ProbeRunner) { $ctx.Rows = @(& $ProbeRunner $ctx.ServerPath); & $fill $ctx.Rows $ctx.LastOutcomes; $status.Text = (Get-McpPostActionStatus -Action $ctx.LastAction -Outcomes $ctx.LastOutcomes); return }
        $status.Text = 'Working...'; $btnReg.Enabled = $false; $btnRem.Enabled = $false; $ctx.Job = Start-McpDialogJob -Mode 'probe' -ServerPath ([string]$ctx.ServerPath)
    }.GetNewClosure()
    $timer = New-Object System.Windows.Forms.Timer; $timer.Interval = 200; $ctx.Timer = $timer
    $timer.Add_Tick({ if (-not $ctx.Job -or -not $ctx.Job.Handle.IsCompleted) { return }; $j = $ctx.Job; $ctx.Job = $null; try { $res = @($j.PowerShell.EndInvoke($j.Handle)) | Select-Object -Last 1; if ($j.Mode -eq 'probe') { $ctx.Rows = @($res.Rows); if ($res.NodeCheck -and $res.NodeCheck.Ok -and $ctx.ServerPath) { $ctx.Spec = Get-McpServerSpec -ServerPath $ctx.ServerPath -NodePath 'node' }; $out = $ctx.LastOutcomes; $act = $ctx.LastAction; $ctx.LastOutcomes = $null; $ctx.LastAction = ''; & $fill $ctx.Rows $out; $status.Text = Get-McpPostActionStatus -Action $act -Outcomes $out } else { $ctx.LastOutcomes = $res.Outcomes; & $startProbe } } catch { $status.Text = $_.Exception.Message } finally { try { $j.PowerShell.Dispose() } catch { }; try { $j.Runspace.Dispose() } catch { } } }.GetNewClosure())
    $runAction = { param($mode); $picked = @($list.Items | Where-Object { $_.Checked } | ForEach-Object { $_.Tag } | Where-Object { if ($mode -eq 'register') { $_.CanRegister } else { $_.CanRemove } }); if (-not $picked.Count -or ($mode -eq 'register' -and -not $ctx.Spec)) { return }; $specArg = $(if ($ctx.Spec) { $ctx.Spec } else { @{ command = 'node'; args = @() } }); $ctx.LastOutcomes = $null; $ctx.LastAction = $mode; $status.Text = 'Working...'; $btnReg.Enabled = $false; $btnRem.Enabled = $false; $ctx.Job = Start-McpDialogJob -Mode $mode -Targets $picked -Spec $specArg -ServerPath ([string]$ctx.ServerPath) }.GetNewClosure()
    $btnReg.Add_Click({ & $runAction 'register' }.GetNewClosure()); $btnRem.Add_Click({ & $runAction 'remove' }.GetNewClosure())
    $dlg.Add_Shown({ $timer.Start(); & $startProbe }.GetNewClosure())
    $dlg.Add_FormClosed({ $timer.Stop(); $timer.Dispose(); if ($ctx.Job) { try { $ctx.Job.PowerShell.Stop(); $ctx.Job.PowerShell.Dispose(); $ctx.Job.Runspace.Dispose() } catch { } } }.GetNewClosure())
    return [pscustomobject]$ctx
}

function Show-McpBridgeDialog { param($Owner = $null) $f = New-McpBridgeForm -Owner $Owner; try { [void]$f.Form.ShowDialog($Owner) } finally { $f.Form.Dispose() } }
