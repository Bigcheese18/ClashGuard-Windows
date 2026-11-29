#Requires -RunAsAdministrator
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
Log 'preflight OK'

$blockApplied = $false
$profilesWereBlocked = @(Get-NetFirewallProfile | Where-Object { [string]$_.Enabled -eq 'True' -and [string]$_.DefaultOutboundAction -eq 'Block' }).Count -gt 0
$allowNames = @()
try {
    # Copy helper scripts into the admin-only guard dir before changing the firewall.
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'killswitch_watchdog.ps1') -Destination (Join-Path $guard 'watchdog.ps1') -Force
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'killswitch_off.ps1') -Destination (Join-Path $guard 'off.ps1') -Force
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'acceptance.ps1') -Destination (Join-Path $guard 'acceptance.ps1') -Force
    if (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'restore.ps1')) {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'restore.ps1') -Destination (Join-Path $guard 'restore.ps1') -Force
    }
    Log 'helper scripts copied'

    # Snapshot only if absent: a re-install must never poison the original state.
    $origFile = Join-Path $guard 'firewall-original.json'
    if (-not (Test-Path -LiteralPath $origFile)) {
        $guardTasks = @(Get-ScheduledTask -ErrorAction SilentlyContinue | Where-Object { $_.TaskName -match '^ClashGuard' })
        if ($profilesWereBlocked -or $guardTasks.Count -gt 0) {
            throw 'firewall-original.json missing while a previous ClashGuard install is active; run restore/off first'
        }
        $origProfiles = Get-NetFirewallProfile | Select-Object Name, Enabled, DefaultInboundAction, DefaultOutboundAction
        $origProfiles | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath $origFile -Encoding utf8
        Log 'original firewall state recorded'
    } else {
        Log 'existing original firewall state kept'
    }

    # Merge saved + currently enabled outbound Allow rules from the ActiveStore.
    $allowFile = Join-Path $guard 'firewall-allow-original.json'
    $saved = @()
    if (Test-Path -LiteralPath $allowFile) {
        try {
            $raw = Get-Content -LiteralPath $allowFile -Raw -Encoding UTF8 | ConvertFrom-Json
            foreach ($item in @($raw)) {
                if ($item -is [string]) { $saved += $item }
                elseif ($item.value) { $saved += @($item.value | Where-Object { $_ -is [string] }) }
            }
        } catch { $saved = @() }
    }
    $current = @(Get-NetFirewallRule -Direction Outbound -Action Allow -Enabled True -PolicyStore ActiveStore -ErrorAction SilentlyContinue |
        Where-Object { $_.Group -ne 'ClashGuard' -and $_.Group -ne 'ClashGuardRepair' } |
        Select-Object -ExpandProperty Name)
    $allowNames = @(@($saved) + @($current) | Where-Object { $_ -is [string] } | Select-Object -Unique)
    $allowNames | ConvertTo-Json | Set-Content -LiteralPath $allowFile -Encoding utf8
    Log ('saved/merged pre-existing outbound allow rules: ' + $allowNames.Count)

    # Stop services that own dynamic ActiveStore allow rules (ICS/SSDP/UPnP).
    $svcFile = Join-Path $guard 'firewall-services-original.json'
    if (-not (Test-Path -LiteralPath $svcFile)) {
        $svcs = @(Get-Service SharedAccess, SSDPSRV, upnphost, fdPHost -ErrorAction SilentlyContinue | Select-Object Name, Status, StartType)
        $svcs | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath $svcFile -Encoding utf8
    }
    foreach ($s in Get-Service SharedAccess, SSDPSRV, upnphost, fdPHost -ErrorAction SilentlyContinue) {
        if ($s.Status -eq 'Running') { Stop-Service -Name $s.Name -Force -ErrorAction SilentlyContinue }
    }
    Log 'dynamic-allow services stopped'

    # Capture old guard rule names; add the new rules BEFORE deleting the old ones.
    $oldRules = @(Get-NetFirewallRule -Group 'ClashGuard' -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Name)
    $paths = @(
        $core,
        'C:\ProgramData\clash-verge-service\cores\verge-mihomo-alpha.exe',
        'C:\ProgramData\clash-verge-service\bin\clash-verge-service.exe',
        (Join-Path $ClashVergeDir 'verge-mihomo.exe'),
        (Join-Path $ClashVergeDir 'verge-mihomo-alpha.exe'),
        (Join-Path $ClashVergeDir 'resources\clash-verge-service.exe'),
        (Join-Path $ClashVergeDir 'clash-verge.exe')
    )
    foreach ($p in $paths) {
        if (Test-Path -LiteralPath $p) {
            $dn = 'ClashGuard Core ' + (Split-Path (Split-Path $p -Parent) -Leaf) + ' ' + (Split-Path $p -Leaf)
            New-NetFirewallRule -DisplayName $dn -Group 'ClashGuard' -Direction Outbound -Action Allow -Program $p -Profile Any | Out-Null
        }
    }
    New-NetFirewallRule -DisplayName 'ClashGuard TUN Meta' -Group 'ClashGuard' -Direction Outbound -Action Allow -InterfaceAlias 'Meta' -Profile Any | Out-Null
    New-NetFirewallRule -DisplayName 'ClashGuard Loopback' -Group 'ClashGuard' -Direction Outbound -Action Allow -RemoteAddress '127.0.0.0/8' -Profile Any | Out-Null
    New-NetFirewallRule -DisplayName 'ClashGuard LAN' -Group 'ClashGuard' -Direction Outbound -Action Allow -RemoteAddress '10.0.0.0/8', '172.16.0.0/12', '192.168.0.0/16', '169.254.0.0/16', '100.64.0.0/10' -Profile Any | Out-Null
    New-NetFirewallRule -DisplayName 'ClashGuard DHCP' -Group 'ClashGuard' -Direction Outbound -Action Allow -Program "$env:SystemRoot\System32\svchost.exe" -Protocol UDP -LocalPort 68 -RemotePort 67 -Profile Any | Out-Null
    foreach ($n in $oldRules) { Remove-NetFirewallRule -Name $n -ErrorAction SilentlyContinue }
    Log 'allow rules added; old guard rules removed'

    foreach ($n in $allowNames) {
        if ($n) {
            Set-NetFirewallRule -Name $n -Enabled False -ErrorAction SilentlyContinue
            Set-NetFirewallRule -Name $n -Enabled False -PolicyStore ActiveStore -ErrorAction SilentlyContinue
        }
    }
    $leaks = @(Get-NetFirewallRule -Direction Outbound -Action Allow -Enabled True -PolicyStore ActiveStore -ErrorAction SilentlyContinue |
        Where-Object { $_.Group -ne 'ClashGuard' -and $_.Group -ne 'ClashGuardRepair' })
    if ($leaks.Count -gt 0) { throw ("pre-existing outbound allow rules still enabled: " + (($leaks | Select-Object -ExpandProperty DisplayName) -join '; ')) }
    Log 'pre-existing outbound allow rules disabled'

    # Fail closed only after every allow rule is in place.
    $blockApplied = $true
    Set-NetFirewallProfile -Profile Domain, Private, Public -Enabled True -DefaultOutboundAction Block -DefaultInboundAction Block -ErrorAction Stop
    Log 'default block applied'

    # Post-block egress and state assertions.
    $c1 = & "$env:SystemRoot\System32\curl.exe" --noproxy '*' -s -o NUL -w '%{http_code}' --max-time 25 https://www.google.com/generate_204
    if ($c1 -notmatch '^(204|200)$') { throw "post-block TUN egress failed $c1" }
    $c2 = & "$env:SystemRoot\System32\curl.exe" -x http://127.0.0.1:7897 -s -o NUL -w '%{http_code}' --max-time 25 https://www.google.com/generate_204
    if ($c2 -notmatch '^(204|200)$') { throw "post-block 7897 egress failed $c2" }
    $rules = @(Get-NetFirewallRule -Group 'ClashGuard' -ErrorAction SilentlyContinue)
    if ($rules.Count -lt 5) { throw 'ClashGuard rules missing after install' }
    $profiles = @(Get-NetFirewallProfile)
    if (@($profiles | Where-Object { [string]$_.Enabled -ne 'True' -or [string]$_.DefaultOutboundAction -ne 'Block' }).Count -gt 0) {
        throw 'firewall profiles not fail-closed'
    }
    Log 'post-block egress OK'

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
    Log 'killswitch install OK'
} catch {
    Log ("FAIL: " + $_)
    if ($blockApplied) {
        if (Test-Path -LiteralPath (Join-Path $guard 'off.ps1')) {
            & (Join-Path $guard 'off.ps1') *>> $log
        } else {
            Set-NetFirewallProfile -Profile Domain, Private, Public -Enabled False -DefaultOutboundAction Allow -ErrorAction SilentlyContinue
        }
    } else {
        # No block was applied: only undo our partial changes, leave the firewall alone.
        Get-ScheduledTask -ErrorAction SilentlyContinue | Where-Object { $_.TaskName -match '^ClashGuard' } | ForEach-Object {
            Stop-ScheduledTask -TaskName $_.TaskName -ErrorAction SilentlyContinue
            Unregister-ScheduledTask -TaskName $_.TaskName -Confirm:$false -ErrorAction SilentlyContinue
        }
        Get-NetFirewallRule -Group 'ClashGuard' -ErrorAction SilentlyContinue | Remove-NetFirewallRule -ErrorAction SilentlyContinue
        foreach ($n in $allowNames) { if ($n) { Set-NetFirewallRule -Name $n -Enabled True -ErrorAction SilentlyContinue } }
        $svcFile = Join-Path $guard 'firewall-services-original.json'
        if (Test-Path -LiteralPath $svcFile) {
            $svcs = @(Get-Content -LiteralPath $svcFile -Raw -Encoding UTF8 | ConvertFrom-Json)
            foreach ($s in $svcs) { if (([int]$s.Status -eq 4 -or [string]$s.Status -eq 'Running')) { Start-Service -Name $s.Name -ErrorAction SilentlyContinue } }
        }
    }
    exit 1
}
exit 0
