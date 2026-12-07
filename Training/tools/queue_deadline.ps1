<#
Hard stop for a time-boxed training block (2026-12-06, TONG's 9-hour block). train_queue.ps1 only checks runs/queue.stop
between jobs and RESUMES a killed run, so at the deadline this script: creates runs/queue.stop, ends the queue launcher
first, then the training / watcher python processes it started. The run in progress keeps its checkpoints (every 50-100
its); the next queue start resumes nothing on its own (its line stays un-marked: re-run or mark it by hand).
Launch detached through WMI (see train_queue.ps1), e.g.
  ... -File tools\queue_deadline.ps1 -Deadline "2026-12-07 06:30:00"
#>
param([Parameter(Mandatory)] [string] $Deadline)
$ErrorActionPreference = 'Continue'
Set-Location (Split-Path -Parent $PSScriptRoot)
$t = [datetime]::Parse($Deadline)
while ((Get-Date) -lt $t) { Start-Sleep 30 }
New-Item -ItemType File -Force runs\queue.stop | Out-Null
Add-Content runs\queue.log ("[{0}] DEADLINE {1} reached - queue.stop written, stopping the queue and its runs" -f (Get-Date -Format 'MM-dd HH:mm:ss'), $Deadline)
$procs = Get-CimInstance Win32_Process
$procs | Where-Object { $_.CommandLine -match 'train_queue\.ps1' } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
Start-Sleep 2
Get-CimInstance Win32_Process | Where-Object { $_.CommandLine -match 'PoOlympic-|watch_gate\.py|tools/warm_start\.py|tools/plain_init\.py' -and $_.Name -notmatch 'powershell|cmd|Unity' } |
    ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
