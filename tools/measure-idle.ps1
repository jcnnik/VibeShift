<#
.SYNOPSIS
    Measures what the vibranceGUI agent costs while nothing happens.

.DESCRIPTION
    Starts the given program, or uses the agent that is already running, waits until it has settled, and compares two
    points in time. Leave the PC alone in the meantime: every change of the foreground window is work for the agent.

    A budget of 0 is not checked. The exit code is 1 if a budget is exceeded.

.EXAMPLE
    .\measure-idle.ps1
    The agent that runs right now, for one minute.

.EXAMPLE
    .\measure-idle.ps1 -Path .\vibranceGUI.Agent.exe -Arguments '--fake-display','--data','C:\Temp\agent','--pipe','idle-test'
    A fresh one with a display that only exists in memory.
#>
[CmdletBinding()]
param(
    [string] $Path,
    [string[]] $Arguments = @(),
    [int] $Seconds = 60,
    [int] $SettleSeconds = 10,
    [double] $MaxPrivateMB = 0,
    [double] $MaxCpuMilliseconds = 0,
    [string] $ReportFile
)

$ErrorActionPreference = 'Stop'

function Get-Sample([int] $Id) {
    $process = Get-Process -Id $Id
    # Raw counters are totals since the thread was started. They are missing if the counters of Windows are damaged.
    $switches = $null
    try {
        $threads = @(Get-CimInstance -ClassName Win32_PerfRawData_PerfProc_Thread -Filter "IDProcess = $Id" -Property ContextSwitchesPersec)
        if ($threads.Count -gt 0) { $switches = ($threads | Measure-Object -Property ContextSwitchesPersec -Sum).Sum }
    }
    catch { Write-Verbose "No context switches: $_" }
    [pscustomobject]@{
        Cpu        = $process.TotalProcessorTime.TotalMilliseconds
        PrivateMB  = [math]::Round($process.PrivateMemorySize64 / 1MB, 2)
        WorkingMB  = [math]::Round($process.WorkingSet64 / 1MB, 2)
        Threads    = $process.Threads.Count
        Handles    = $process.HandleCount
        Switches   = $switches
    }
}

$started = $null
if ($Path) {
    $options = @{ FilePath = (Resolve-Path $Path).Path; PassThru = $true }
    if ($Arguments.Count -gt 0) { $options.ArgumentList = $Arguments }
    $started = Start-Process @options
    $id = $started.Id
}
else {
    $running = @(Get-Process -Name 'vibranceGUI.Agent' -ErrorAction SilentlyContinue)
    if ($running.Count -ne 1) { throw "Expected one running agent, found $($running.Count). Use -Path to start one." }
    $id = $running[0].Id
}

try {
    Start-Sleep -Seconds $SettleSeconds
    $before = Get-Sample $id
    Start-Sleep -Seconds $Seconds
    $after = Get-Sample $id
}
finally {
    if ($started -and -not $started.HasExited) { Stop-Process -Id $id -Force }
}

$result = [ordered]@{
    'Seconds measured'      = $Seconds
    'CPU time (ms)'         = [math]::Round($after.Cpu - $before.Cpu, 1)
    'Context switches'      = if ($null -ne $before.Switches -and $null -ne $after.Switches) { $after.Switches - $before.Switches } else { 'not available' }
    'Private memory (MB)'   = $after.PrivateMB
    'Working set (MB)'      = $after.WorkingMB
    'Threads'               = $after.Threads
    'Handles'               = $after.Handles
    'Windows'               = [Environment]::OSVersion.Version.ToString()
}
[pscustomobject] $result | Format-List | Out-Host
if ($ReportFile) { $result | ConvertTo-Json | Set-Content -Path $ReportFile -Encoding utf8 }
if ($env:GITHUB_STEP_SUMMARY) {
    $rows = $result.GetEnumerator() | ForEach-Object { "| $($_.Key) | $($_.Value) |" }
    (@('### Idle agent', '', '| | |', '|---|---|') + $rows) | Add-Content -Path $env:GITHUB_STEP_SUMMARY -Encoding utf8
}

$failed = $false
if ($MaxPrivateMB -gt 0 -and $after.PrivateMB -gt $MaxPrivateMB) {
    Write-Host "Too much memory: $($after.PrivateMB) MB, the budget is $MaxPrivateMB MB."
    $failed = $true
}
if ($MaxCpuMilliseconds -gt 0 -and $result['CPU time (ms)'] -gt $MaxCpuMilliseconds) {
    Write-Host "Too much CPU time: $($result['CPU time (ms)']) ms, the budget is $MaxCpuMilliseconds ms."
    $failed = $true
}
if ($failed) { exit 1 }
