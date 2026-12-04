#Requires -RunAsAdministrator
<#
  ClashGuard kill switch: WFP filters in ClashGuard's own sublayer (see wfp.cs).
  Only traffic from the TUN, the Clash core and its service, loopback, DHCP and the local
  network gets out; everything else is refused, including DNS to the router. Windows
  Firewall is not touched: its rules and its on/off switch cannot get around these filters.

  An upgrade from the Windows Firewall kill switch (ClashGuard 0.4 and earlier) first puts
  the WFP filters in place, then puts Windows Firewall back the way it was before ClashGuard.
#>
param(
    [string]$ClashVergeDir = 'C:\Program Files\Clash Verge'
)
$ErrorActionPreference = 'Stop'
$log = 'C:\Program Files\ClashGuard\killswitch-install.log'
New-Item -ItemType Directory -Path (Split-Path $log) -Force | Out-Null
function Log($m) {
    $ts = Get-Date -Format 'yyyy-MM-dd HH:mm:ss'
    "$ts $m" | Out-File $log -Append -Encoding utf8
    Write-Host $m
}
function Fail($m) {
    Log "FAIL: $m"
    exit 1
}

Log 'killswitch install start'
$guard = 'C:\Program Files\ClashGuard'
$core = 'C:\ProgramData\clash-verge-service\cores\verge-mihomo.exe'
$tun = Get-NetAdapter -Name 'Meta' -ErrorAction SilentlyContinue
if (-not $tun -or $tun.Status -ne 'Up') { Fail 'Meta TUN not Up' }
$route = Get-NetRoute -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue | Where-Object { $_.InterfaceAlias -eq 'Meta' }
if (-not $route) { Fail 'default route not via Meta' }
$svc = Get-Service clash_verge_service -ErrorAction SilentlyContinue
if (-not $svc -or $svc.Status -ne 'Running') { Fail 'clash_verge_service not Running' }
if (-not (Test-Path -LiteralPath $core)) { Fail 'service core missing' }
$listen = Get-NetTCPConnection -LocalPort 7897 -State Listen -ErrorAction SilentlyContinue
if (-not $listen) { Fail '7897 not listening' }
$code = & "$env:SystemRoot\System32\curl.exe" --noproxy '*' -s -o NUL -w '%{http_code}' --max-time 20 https://www.google.com/generate_204
if ($code -notmatch '^(204|200)$') { Fail "TUN egress test failed $code" }
$src = Join-Path $PSScriptRoot 'wfp.cs'
if (-not (Test-Path -LiteralPath $src)) { Fail ('wfp.cs missing: ' + $src) }
try { if (-not ('ClashGuardWfp.Guard' -as [type])) { Add-Type -Path $src } } catch { Fail ('cannot compile wfp.cs: ' + $_) }
Log 'preflight OK'

# The programs that may go out directly: the Clash core and its service (same list as the
# old firewall rules). Only the files that exist are used.
$paths = @(
    $core,
    'C:\ProgramData\clash-verge-service\cores\verge-mihomo-alpha.exe',
    'C:\ProgramData\clash-verge-service\bin\clash-verge-service.exe',
    (Join-Path $ClashVergeDir 'verge-mihomo.exe'),
    (Join-Path $ClashVergeDir 'verge-mihomo-alpha.exe'),
    (Join-Path $ClashVergeDir 'resources\clash-verge-service.exe'),
    (Join-Path $ClashVergeDir 'clash-verge.exe')
)
# Programs the user lets go out directly with the real IP (the tray's 直连程序), one full
# path per line. Kept in the admin-only guard dir: other programs cannot add themselves.
$directFile = Join-Path $guard 'direct-apps.txt'
$direct = @()
if (Test-Path -LiteralPath $directFile) {
    $direct = @(Get-Content -LiteralPath $directFile -Encoding UTF8 -ErrorAction SilentlyContinue | ForEach-Object { $_.Trim() } | Where-Object { $_ })
}
$origFile = Join-Path $guard 'firewall-original.json'
$allowFile = Join-Path $guard 'firewall-allow-original.json'
$legacy = (Test-Path -LiteralPath $origFile) -or (Test-Path -LiteralPath $allowFile) -or
    (@(Get-NetFirewallRule -Group 'ClashGuard' -ErrorAction SilentlyContinue).Count -gt 0)
if ($legacy) { Log 'old Windows Firewall kill switch found: it is replaced once the WFP filters hold' }

$applied = $false
try {
    $plan = [ClashGuardWfp.Guard]::MakePlan([string[]]$paths, 'Meta', [string[]]$direct)
    if ($plan.CorePaths.Count -eq 0) { throw 'no Clash core program found to permit' }
    Log ('plan: ' + $plan)
    foreach ($p in $plan.CorePaths) { Log ('  permit ' + $p) }
    foreach ($p in $plan.DirectPaths) { Log ('  permit (direct, set by the user) ' + $p) }
    if ($direct.Count -gt $plan.DirectPaths.Count) { Log ('  WARN: ' + ($direct.Count - $plan.DirectPaths.Count) + ' direct program(s) not found on disk, left out') }

    # One transaction: the filters are all there or none are.
    $applied = $true
    [ClashGuardWfp.Guard]::Apply($plan)
    $diff = [ClashGuardWfp.Guard]::Verify($plan)
    if ($diff) { throw ('filters not as planned: ' + $diff) }
    Log ('WFP filters in place: ' + [ClashGuardWfp.Guard]::Read())

    # The proxy still works, and a connection that gets around the TUN is refused by a filter.
    $c1 = & "$env:SystemRoot\System32\curl.exe" --noproxy '*' -s -o NUL -w '%{http_code}' --max-time 25 https://www.google.com/generate_204
    if ($c1 -notmatch '^(204|200)$') { throw "post-block TUN egress failed $c1" }
    $c2 = & "$env:SystemRoot\System32\curl.exe" -x http://127.0.0.1:7897 -s -o NUL -w '%{http_code}' --max-time 25 https://www.google.com/generate_204
    if ($c2 -notmatch '^(204|200)$') { throw "post-block 7897 egress failed $c2" }
    $b = [ClashGuardWfp.Guard]::ProbeBypass(5000)
    Log ('bypass probe: ' + $b)
    if (-not $b.StartsWith('blocked')) { throw ('a connection around the TUN was not blocked: ' + $b) }
    Log 'post-block egress OK'

    # Helper scripts into the admin-only guard dir. off.ps1 needs wfp.cs next to it.
    Copy-Item -LiteralPath $src -Destination (Join-Path $guard 'wfp.cs') -Force
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'killswitch_watchdog.ps1') -Destination (Join-Path $guard 'watchdog.ps1') -Force
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'killswitch_off.ps1') -Destination (Join-Path $guard 'off.ps1') -Force
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'acceptance.ps1') -Destination (Join-Path $guard 'acceptance.ps1') -Force
    if (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'restore.ps1')) {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'restore.ps1') -Destination (Join-Path $guard 'restore.ps1') -Force
    }
    Log 'helper scripts copied'

    if ($legacy) {
        # The WFP filters hold, so Windows Firewall can go back to how it was before ClashGuard:
        # profiles, the outbound Allow rules and services the old kill switch turned off.
        & (Join-Path $guard 'off.ps1') -LegacyFirewallOnly
        if ($LASTEXITCODE -ne 0) { throw 'restoring the old Windows Firewall settings failed; see killswitch-off.log' }
        $b2 = [ClashGuardWfp.Guard]::ProbeBypass(5000)
        Log ('bypass probe with Windows Firewall restored: ' + $b2)
        if (-not $b2.StartsWith('blocked')) { throw ('a connection around the TUN was not blocked: ' + $b2) }
        Log 'old Windows Firewall kill switch replaced'
    }

    # Watchdog tasks: startup + every minute; a second independent repair task.
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -ExecutionTimeLimit (New-TimeSpan -Minutes 5) -MultipleInstances IgnoreNew
    $action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument '-NoProfile -ExecutionPolicy Bypass -File "C:\Program Files\ClashGuard\watchdog.ps1"'
    $trigger1 = New-ScheduledTaskTrigger -AtStartup
    $trigger2 = New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(1) -RepetitionInterval (New-TimeSpan -Minutes 1)
    $trigger3 = New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(5) -RepetitionInterval (New-TimeSpan -Minutes 5)
    $principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
    Register-ScheduledTask -TaskName 'ClashGuard' -Action $action -Trigger @($trigger1, $trigger2) -Principal $principal -Settings $settings -Description 'ClashGuard kill switch watchdog' -Force | Out-Null
    Register-ScheduledTask -TaskName 'ClashGuardRepair' -Action $action -Trigger @($trigger1, $trigger3) -Principal $principal -Settings $settings -Description 'ClashGuard independent repair task' -Force | Out-Null
    Log 'watchdog tasks registered'

    Remove-Item -LiteralPath (Join-Path $guard 'off.flag') -Force -ErrorAction SilentlyContinue
    # Turned on again: a pause from before is over.
    Remove-Item -LiteralPath (Join-Path $guard 'pause-until.txt') -Force -ErrorAction SilentlyContinue
    Log 'killswitch install OK'
} catch {
    Log ("FAIL: " + $_)
    if ($applied) {
        # Never leave a half-made kill switch: take it all off (the network stays usable).
        # This version's off script also undoes the old Windows Firewall kill switch.
        & (Join-Path $PSScriptRoot 'killswitch_off.ps1') *>> $log
    }
    exit 1
}
exit 0
