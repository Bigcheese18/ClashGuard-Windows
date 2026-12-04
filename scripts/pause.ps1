#Requires -RunAsAdministrator
<#
  Pauses the ClashGuard kill switch for a while (the tray's 暂停保护), or ends a pause now.

  pause.ps1 -Minutes N   Writes when the pause ends to pause-until.txt in the admin-only guard dir,
                         stops a running watchdog and removes the WFP filters. The watchdog tasks stay
                         registered: every run sees the pause and leaves the filters off until that
                         time, then puts them back (within a minute of it), whether or not the tray
                         is running, also after a restart.
  pause.ps1 -Resume      Ends the pause now: removes pause-until.txt and runs the watchdog once.

  Only an administrator can write the guard dir, so no other program can start or stretch a pause.
#>
param(
    [int]$Minutes = 0,
    [switch]$Resume
)
$ErrorActionPreference = 'Stop'
$guard = 'C:\Program Files\ClashGuard'
$pauseFile = Join-Path $guard 'pause-until.txt'
$log = Join-Path $guard 'pause.log'
function Log($m) {
    $ts = Get-Date -Format 'yyyy-MM-dd HH:mm:ss'
    try { "$ts $m" | Out-File $log -Append -Encoding utf8 } catch { }
    Write-Host $m
}
function Fail($m) {
    Log "FAIL: $m"
    exit 1
}

if (-not (Test-Path -LiteralPath (Join-Path $guard 'off.ps1'))) { Fail 'ClashGuard is not deployed on this machine' }
if (Test-Path -LiteralPath (Join-Path $guard 'off.flag')) { Fail 'protection is turned off (off.flag): there is nothing to pause or resume' }
if (-not $Resume -and ($Minutes -lt 1 -or $Minutes -gt 1440)) { Fail ('minutes must be 1-1440, not ' + $Minutes) }

# The watchdog in the guard dir must know about pauses (an install before 0.7 has one that does
# not, and it would put the filters straight back): bring it and its wfp.cs up to this version.
foreach ($pair in @(@('killswitch_watchdog.ps1', 'watchdog.ps1'), @('wfp.cs', 'wfp.cs'))) {
    $from = Join-Path $PSScriptRoot $pair[0]
    $to = Join-Path $guard $pair[1]
    if (-not (Test-Path -LiteralPath $from)) { Fail ('missing next to this script: ' + $pair[0]) }
    if (-not (Test-Path -LiteralPath $to) -or (Get-FileHash -LiteralPath $from).Hash -ne (Get-FileHash -LiteralPath $to).Hash) {
        Copy-Item -LiteralPath $from -Destination $to -Force
        Log ('updated ' + $to)
    }
}
try { if (-not ('ClashGuardWfp.Guard' -as [type])) { Add-Type -Path (Join-Path $guard 'wfp.cs') } } catch { Fail ('cannot compile wfp.cs: ' + $_) }

if ($Resume) {
    Log 'resume start'
    Remove-Item -LiteralPath $pauseFile -Force -ErrorAction SilentlyContinue
    if (Test-Path -LiteralPath $pauseFile) { Fail 'could not remove pause-until.txt' }
    # The watchdog puts the filters back (the same code the tasks run every minute).
    & "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File (Join-Path $guard 'watchdog.ps1')
    $s = [ClashGuardWfp.Guard]::Read()
    Log ('WFP filters: ' + $s)
    if (-not $s.On) { Fail 'the filters are not back; the watchdog tries again every minute (see watchdog.log)' }
    Log 'resume OK: protection is on again'
    exit 0
}

$until = [datetime]::UtcNow.AddMinutes($Minutes)
Log ('pause start: ' + $Minutes + ' min, until ' + $until.ToLocalTime().ToString('yyyy-MM-dd HH:mm:ss'))
# 1. The end time first: a watchdog that starts from now on sees it and leaves the filters alone.
[System.IO.File]::WriteAllText($pauseFile, $until.ToString('o'), (New-Object System.Text.UTF8Encoding($false)))
# 2. One that is running already may be about to put filters back: stop it.
Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" -ErrorAction SilentlyContinue |
    Where-Object { $_.CommandLine -match 'ClashGuard\\watchdog\.ps1' } |
    ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
# 3. Remove the filters (all or none, in one transaction).
try {
    $n = [ClashGuardWfp.Guard]::Remove()
    $s = [ClashGuardWfp.Guard]::Read()
    Log ('WFP filters removed: ' + $n + '; now ' + $s)
    if (-not $s.Known -or $s.SubLayer -or $s.Filters -gt 0 -or $s.BootFilters -gt 0) { throw ('still there: ' + $s) }
} catch {
    # Not paused after all: drop the end time, so the watchdog keeps (or puts back) the filters.
    Remove-Item -LiteralPath $pauseFile -Force -ErrorAction SilentlyContinue
    Fail ('WFP filters: ' + $_)
}
Log ('pause OK: protection comes back at ' + $until.ToLocalTime().ToString('HH:mm') + ' (the watchdog runs every minute)')
exit 0
