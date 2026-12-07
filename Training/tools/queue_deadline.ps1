<#
Hard stop for a time-boxed training block (2026-12-06, TONG's 9-hour block). train_queue.ps1 only checks runs/queue.stop
between jobs and RESUMES a killed run, so at the deadline this script: creates runs/queue.stop, ends the queue launcher
first, then the training / watcher python processes it started. The run in progress keeps its checkpoints (every 50-100
its); the next queue start resumes nothing on its own (its line stays un-marked: re-run or mark it by hand).
Then (2026-12-07) it gates the stopped run's NEWEST checkpoint with that job's watch args: TONG's get-up passed 10/10 at
it 800, a checkpoint the watcher never reached before the 06:37 stop and that was found only by hand afterwards.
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

# ---- gate the stopped run's newest checkpoint (the watcher only gates the --its list it was given)
$start = Select-String -Path runs\queue.log -Pattern '\] START (\S+): (\S+) \(body (\S+), init (\S+)' | Select-Object -Last 1
if ($start) {
    $name, $body, $init = $start.Matches[0].Groups[1].Value, $start.Matches[0].Groups[3].Value, $start.Matches[0].Groups[4].Value
    $exp = if ($init -like 'scratch:*') { $init.Substring(8) } else { $init.Split('/')[0] }
    # the job's line (un-marked while it runs, '#done ...' if it ended just before the deadline); short lines skipped
    $job = Get-Content runs\queue.txt -Encoding UTF8 | Where-Object { $f = $_.Split('|'); $f.Count -ge 6 -and $f[2].Trim() -eq $name } | Select-Object -Last 1
    $gates = if ($job -and $job.Split('|')[5] -match '--gates\s+(\S+)') { $Matches[1] } else { $null }
    $rundir = Get-ChildItem "runs\$exp" -Directory -Filter "*_$name" -ErrorAction SilentlyContinue | Sort-Object LastWriteTime | Select-Object -Last 1
    $ck = if ($rundir) { Get-ChildItem $rundir.FullName -Filter 'model_*.pt' | ForEach-Object { [int]($_.BaseName -replace 'model_', '') } | Sort-Object | Select-Object -Last 1 } else { $null }
    if ($gates -and $null -ne $ck -and $ck -gt 0) {
        Add-Content runs\queue.log ("[{0}] DEADLINE gate: {1} newest checkpoint model_{2}.pt (--gates {3})" -f (Get-Date -Format 'MM-dd HH:mm:ss'), $name, $ck, $gates)
        $env:POOLYMPIC_BODY = $body
        $uv = (Get-Command uv).Source
        Start-Process $uv -ArgumentList @('run', 'python', 'tools/watch_gate.py', $rundir.FullName, $name, '--gates', $gates, '--its', "$ck") -WindowStyle Hidden -Wait `
            -RedirectStandardOutput "runs\${name}_deadline_watch.log" -RedirectStandardError "runs\${name}_deadline_watch.err.log"
        Add-Content runs\queue.log ("[{0}] DEADLINE gate done: see parity/watch_{1}.jsonl" -f (Get-Date -Format 'MM-dd HH:mm:ss'), $name)
    }
}
