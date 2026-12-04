#Requires -RunAsAdministrator
param(
    [string]$V2rayNDir = 'C:\Program Files\v2rayN',
    [string]$ClashVergeDir = 'C:\Program Files\Clash Verge',
    [string]$BackupRoot = (Join-Path $env:USERPROFILE 'clash-guard-backup\latest')
)
$ErrorActionPreference = 'Stop'
$log = 'C:\Program Files\ClashGuard\restore.log'
function Log($m) {
    $ts = Get-Date -Format 'yyyy-MM-dd HH:mm:ss'
    "$ts $m" | Out-File $log -Append -Encoding utf8
    Write-Host $m
}
function Fail($m) {
    Log "FAIL: $m"
    exit 1
}
# A value never set locally reads back as NotConfigured (Enabled=2, action=0), and
# Set-NetFirewallProfile rejects NotConfigured outside a GPO. Use what Windows
# enforces for it (firewall on, inbound Block, outbound Allow), both when setting
# and when comparing; otherwise a correct restore reads back as a mismatch.
function Resolve-FwProfile($p) {
    $en = [int]$p.Enabled; if ($en -eq 2) { $en = 1 }
    $in = [int]$p.DefaultInboundAction; if ($in -eq 0) { $in = 4 }
    $out = [int]$p.DefaultOutboundAction; if ($out -eq 0) { $out = 2 }
    [pscustomobject]@{ Name = [string]$p.Name; Enabled = $en; In = $in; Out = $out }
}
function Format-FwProfile($r) {
    $act = @{ 2 = 'Allow'; 4 = 'Block' }
    '' + [bool]$r.Enabled + '/' + $act[$r.Out] + '/' + $act[$r.In]
}
function Find-ExeDir([string]$exe, [string[]]$candidates) {
    $n = [IO.Path]::GetFileNameWithoutExtension($exe)
    $p = Get-Process -Name $n -ErrorAction SilentlyContinue | Where-Object { $_.Path } | Select-Object -First 1
    if ($p) { return (Split-Path -Parent $p.Path) }
    foreach ($c in $candidates) { if (Test-Path -LiteralPath (Join-Path $c $exe)) { return $c } }
    return ''
}
# Default 'latest' does not exist after deploy.ps1; use the first backup that
# deploy.ps1 recorded (the real pre-change state).
if (-not $PSBoundParameters.ContainsKey('BackupRoot') -and -not (Test-Path -LiteralPath $BackupRoot)) {
    $pointer = 'C:\Program Files\ClashGuard\backup-path.txt'
    if (Test-Path -LiteralPath $pointer) {
        $p = (Get-Content -LiteralPath $pointer -Raw -Encoding UTF8).Trim()
        if ($p -and (Test-Path -LiteralPath $p)) { $BackupRoot = $p }
    }
}
if (-not (Test-Path -LiteralPath (Join-Path $V2rayNDir 'v2rayN.exe'))) {
    $d = Find-ExeDir 'v2rayN.exe' @(
        (Join-Path $env:ProgramFiles 'v2rayN'),
        (Join-Path $env:ProgramFiles 'v2rayN\v2rayN-windows-64'),
        (Join-Path $env:LOCALAPPDATA 'v2rayN'),
        'D:\Software\v2rayN',
        'D:\Software\v2rayN\v2rayN-windows-64'
    )
    if ($d) { $V2rayNDir = $d }
}
if (-not (Test-Path -LiteralPath (Join-Path $ClashVergeDir 'clash-verge.exe'))) {
    $d = Find-ExeDir 'clash-verge.exe' @(
        (Join-Path $env:ProgramFiles 'Clash Verge'),
        (Join-Path $env:LOCALAPPDATA 'Programs\Clash Verge'),
        'D:\Clash Verge'
    )
    if ($d) { $ClashVergeDir = $d }
}

New-Item -ItemType Directory -Path (Split-Path $log) -Force | Out-Null
Log 'restore start'
$v2rayDir = $V2rayNDir
$v2rayGui = Join-Path $v2rayDir 'guiConfigs'
$v2rayBin = Join-Path $v2rayDir 'binConfigs'
$vergeCfg = Join-Path $env:APPDATA 'io.github.clash-verge-rev.clash-verge-rev'
$backupRoot = $BackupRoot
$backupV2Gui = Join-Path $backupRoot 'v2rayN\guiConfigs'
$backupV2Bin = Join-Path $backupRoot 'v2rayN\binConfigs'
$backupVerge = Join-Path $backupRoot 'clash-verge\io.github.clash-verge-rev.clash-verge-rev'
$guardDir = 'C:\Program Files\ClashGuard'
$origFile = Join-Path $guardDir 'firewall-original.json'
$allowFile = Join-Path $guardDir 'firewall-allow-original.json'
$hasV2 = Test-Path -LiteralPath (Join-Path $v2rayDir 'v2rayN.exe')

# Preflight: never change state before checking the backup and the binaries.
$required = @(
    (Join-Path $backupVerge 'verge.yaml')
)
if ($hasV2) {
    $required += @(
        (Join-Path $backupV2Gui 'guiNConfig.json'),
        (Join-Path $backupV2Gui 'guiNDB.db'),
        (Join-Path $backupV2Bin 'config.json')
    )
}
foreach ($f in $required) {
    if (-not (Test-Path -LiteralPath $f)) { Fail "missing backup file: $f" }
}
Log 'preflight OK'

# 1. Stand down the watchdog (flag + process + tasks), but keep the allow rules
#    until the firewall profiles are restored and egress is verified.
New-Item -ItemType File -Path (Join-Path $guardDir 'off.flag') -Force | Out-Null
Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" -ErrorAction SilentlyContinue |
    Where-Object { $_.CommandLine -match 'ClashGuard\\watchdog\.ps1' } |
    ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
Get-ScheduledTask -ErrorAction SilentlyContinue | Where-Object { $_.TaskName -match '^ClashGuard' } | ForEach-Object {
    Stop-ScheduledTask -TaskName $_.TaskName -ErrorAction SilentlyContinue
    Unregister-ScheduledTask -TaskName $_.TaskName -Confirm:$false -ErrorAction SilentlyContinue
}
Log 'watchdog stopped'

# 2. Stop both clients.
Get-Process clash-verge, verge-mihomo -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Get-Process v2rayN, sing-box -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 3

# 3. Remove the WFP kill switch (ClashGuard 0.5 and later). wfp.cs is taken only from the
#    admin-only guard dir: this script runs elevated.
$wfpSrc = Join-Path $guardDir 'wfp.cs'
if (Test-Path -LiteralPath $wfpSrc) {
    try {
        if (-not ('ClashGuardWfp.Guard' -as [type])) { Add-Type -Path $wfpSrc }
        $n = [ClashGuardWfp.Guard]::Remove()
        $ws = [ClashGuardWfp.Guard]::Read()
        Log ('WFP filters removed: ' + $n + '; now ' + $ws)
    } catch { Fail ('could not remove the WFP filters: ' + $_) }
    if (-not $ws.Known -or $ws.SubLayer -or $ws.Filters -gt 0 -or $ws.BootFilters -gt 0) { Fail ('WFP filters still present: ' + $ws) }
}

# 3a. The old Windows Firewall kill switch (ClashGuard 0.4 and earlier), if this machine still
#     has it: restore the firewall from the recorded snapshot (or the known baseline). A WFP
#     install never changed Windows Firewall, so it is left alone.
$legacy = (Test-Path -LiteralPath $origFile) -or (Test-Path -LiteralPath $allowFile) -or
    (@(Get-NetFirewallRule -Group 'ClashGuard' -ErrorAction SilentlyContinue).Count -gt 0)
if ($legacy) {
    $orig = $null
    if (Test-Path -LiteralPath $origFile) {
        try { $orig = Get-Content -LiteralPath $origFile -Raw -Encoding UTF8 | ConvertFrom-Json } catch { $orig = $null }
    }
    if ($orig) {
        $want = @($orig | ForEach-Object { Resolve-FwProfile $_ })
        foreach ($w in $want) {
            Set-NetFirewallProfile -Profile $w.Name -Enabled $w.Enabled -DefaultOutboundAction $w.Out -DefaultInboundAction $w.In -ErrorAction Stop
        }
    } else {
        Set-NetFirewallProfile -Profile Domain, Private, Public -Enabled False -DefaultOutboundAction Allow -ErrorAction Stop
    }
    $allowNames = @()
    if (Test-Path -LiteralPath $allowFile) {
        try { $allowNames = @(Get-Content -LiteralPath $allowFile -Raw -Encoding UTF8 | ConvertFrom-Json) } catch { $allowNames = @() }
    }
    foreach ($n in $allowNames) { if ($n) { Set-NetFirewallRule -Name $n -Enabled True -ErrorAction SilentlyContinue } }
    $svcFile = Join-Path $guardDir 'firewall-services-original.json'
    if (Test-Path -LiteralPath $svcFile) {
        try {
            # Assign first: in PS 5.1, @(... | ConvertFrom-Json) wraps the whole array as ONE item.
            $svcs = Get-Content -LiteralPath $svcFile -Raw -Encoding UTF8 | ConvertFrom-Json
            foreach ($s in @($svcs)) {
                if (([int]$s.Status -eq 4 -or [string]$s.Status -eq 'Running') -and (Get-Service -Name $s.Name -ErrorAction SilentlyContinue)) {
                    Start-Service -Name $s.Name -ErrorAction SilentlyContinue
                }
            }
            Log 'dynamic-allow services restored'
        } catch { Log 'WARN: could not restore dynamic-allow services' }
    }
    foreach ($p in Get-NetFirewallProfile) {
        if ($orig) {
            $w = $want | Where-Object { $_.Name -eq $p.Name }
            if ($w) {
                $a = Resolve-FwProfile $p
                if ($a.Enabled -ne $w.Enabled -or $a.Out -ne $w.Out -or $a.In -ne $w.In) {
                    Fail ("firewall profile " + $p.Name + " did not restore: is " + (Format-FwProfile $a) + ", want " + (Format-FwProfile $w) + " (Enabled/Outbound/Inbound)")
                }
            }
        } elseif ([string]$p.Enabled -ne 'False' -or [string]$p.DefaultOutboundAction -ne 'Allow') {
            Fail ("firewall profile " + $p.Name + " baseline not applied")
        }
    }
    Log 'firewall restored'

    # 3b. Verify egress while the guard rules are still present (they are inert once Allow).
    $probe = if ($hasV2) { 'https://www.google.com/generate_204' } else { 'https://www.baidu.com' }
    $early = & "$env:SystemRoot\System32\curl.exe" --noproxy '*' -s -o NUL -w '%{http_code}' --max-time 20 $probe
    Log "early_egress=$early"
    $earlyOk = if ($hasV2) { $early -match '^(204|200)$' } else { $early -match '^(200|204|301|302)$' }
    if (-not $earlyOk) {
        Set-NetFirewallProfile -Profile Domain, Private, Public -Enabled False -DefaultOutboundAction Allow -ErrorAction SilentlyContinue
        Log 'FAIL: egress failed; opening baseline and keeping guard rules'
        exit 1
    }
} else {
    Log 'Windows Firewall left alone (no old firewall kill switch here)'
}

# 3c. Only now remove the guard rules and helper scripts.
Get-NetFirewallRule -Group 'ClashGuard' -ErrorAction SilentlyContinue | Remove-NetFirewallRule -ErrorAction SilentlyContinue
foreach ($f in 'off.ps1', 'watchdog.ps1', 'install.ps1', 'wfp.cs', 'direct-apps.txt', 'pause-until.txt') {
    $p = Join-Path $guardDir $f
    if (Test-Path -LiteralPath $p) { Remove-Item -LiteralPath $p -Force -ErrorAction SilentlyContinue }
}
Log 'guard rules/helpers removed'

if ($hasV2) {
# 4. Stop/uninstall the Clash Verge service mode.
$svc = Get-Service -Name 'clash_verge_service' -ErrorAction SilentlyContinue
if ($svc) {
    Stop-Service -Name $svc.Name -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
    Log "stopped service $($svc.Name)"
}
$uninstaller = Join-Path $ClashVergeDir 'resources\clash-verge-service-uninstall.exe'
if (Test-Path -LiteralPath $uninstaller) {
    $p = Start-Process -FilePath $uninstaller -ArgumentList '/S' -PassThru -ErrorAction SilentlyContinue
    if ($p) { $null = $p.WaitForExit(30000) }
    Log 'service uninstaller invoked'
} else {
    Log 'WARN: service uninstaller not found'
}

# 5. Disable leftover TUN adapters.
Get-NetAdapter -ErrorAction SilentlyContinue |
    Where-Object {
        $_.Name -match '^(singbox_tun|Mihomo|Meta)' -or
        $_.InterfaceDescription -match 'wintun|sing-tun|Mihomo'
    } |
    ForEach-Object {
        Log "disable adapter $($_.Name)"
        Disable-NetAdapter -Name $_.Name -Confirm:$false -ErrorAction SilentlyContinue
    }
Start-Sleep -Seconds 2
} else {
    Log 'v2rayN not present; keeping Clash Verge service mode'
}

# 6. Restore configs by copying over the live dirs (no destructive delete).
New-Item -ItemType Directory -Path $vergeCfg -Force | Out-Null
if ($hasV2) {
    New-Item -ItemType Directory -Path $v2rayGui, $v2rayBin -Force | Out-Null
    Copy-Item -Path (Join-Path $backupV2Gui '*') -Destination $v2rayGui -Recurse -Force -ErrorAction Stop
    Copy-Item -Path (Join-Path $backupV2Bin '*') -Destination $v2rayBin -Recurse -Force -ErrorAction Stop
}
Get-ChildItem -Path $backupVerge -Force | Copy-Item -Destination $vergeCfg -Recurse -Force -ErrorAction Stop
Log 'configs restored'

if ($hasV2) {
# 7. Force v2rayN loopback-only before it starts.
$guiCfg = Join-Path $v2rayGui 'guiNConfig.json'
try {
    $json = Get-Content -LiteralPath $guiCfg -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($json.Inbound -and $json.Inbound.Count -gt 0) {
        $json.Inbound[0].AllowLANConn = $false
        $text = $json | ConvertTo-Json -Depth 100
        [System.IO.File]::WriteAllText($guiCfg, $text, (New-Object System.Text.UTF8Encoding($false)))
        Log 'v2rayN guiNConfig AllowLANConn=false'
    }
} catch {
    Fail "could not edit guiNConfig: $($_.Exception.Message)"
}
$binCfg = Join-Path $v2rayBin 'config.json'
if (Test-Path -LiteralPath $binCfg) {
    try {
        $bj = Get-Content -LiteralPath $binCfg -Raw -Encoding UTF8 | ConvertFrom-Json
        $changed = $false
        foreach ($inb in @($bj.inbounds)) {
            if ($null -ne $inb.listen) { $inb.listen = '127.0.0.1'; $changed = $true }
        }
        if ($changed) {
            $text = $bj | ConvertTo-Json -Depth 100
            [System.IO.File]::WriteAllText($binCfg, $text, (New-Object System.Text.UTF8Encoding($false)))
            Log 'v2rayN binConfigs inbounds listen=127.0.0.1'
        } else {
            Log 'WARN: no inbound listen found in binConfigs'
        }
    } catch {
        Fail "could not edit binConfigs config.json: $($_.Exception.Message)"
    }
}
}

# 8. Keep the Chrome and Edge WebRTC policies (no UDP outside the proxy).
New-Item -Path 'HKLM:\SOFTWARE\Policies\Google\Chrome' -Force | Out-Null
Set-ItemProperty -Path 'HKLM:\SOFTWARE\Policies\Google\Chrome' -Name 'WebRtcIPHandling' -Value 'disable_non_proxied_udp'
New-Item -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Edge' -Force | Out-Null
Set-ItemProperty -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Edge' -Name 'WebRtcLocalhostIpHandling' -Value 'disable_non_proxied_udp' -Type String

# 9. System proxy OFF and clear stale values before starting v2rayN.
$is = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings'
Set-ItemProperty -Path $is -Name ProxyEnable -Value 0
Set-ItemProperty -Path $is -Name ProxyServer -Value ''
Set-ItemProperty -Path $is -Name AutoConfigURL -Value ''
netsh winhttp reset proxy | Out-Null

if (-not $hasV2) {
    Log 'v2rayN not present; starting Clash Verge'
    Start-Process explorer.exe -ArgumentList (Join-Path $ClashVergeDir 'clash-verge.exe')
    $ok = $false
    for ($i = 0; $i -lt 60; $i++) {
        Start-Sleep -Seconds 2
        $meta = Get-NetAdapter -Name 'Meta' -ErrorAction SilentlyContinue
        if (-not $meta -or $meta.Status -ne 'Up') { continue }
        $code = & "$env:SystemRoot\System32\curl.exe" --noproxy '*' -s -o NUL -w '%{http_code}' --max-time 20 https://www.google.com/generate_204
        if ($code -match '^(204|200)$') { $ok = $true; break }
    }
    if (-not $ok) { Fail 'Clash Verge did not come up with 204' }
    Log 'restore OK'
    exit 0
}

# 10. Start v2rayN and wait for 10808.
$portOk = $false
for ($attempt = 1; $attempt -le 2; $attempt++) {
    Get-Process v2rayN, sing-box -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
    Start-Process -FilePath (Join-Path $v2rayDir 'v2rayN.exe') -WorkingDirectory $v2rayDir
    for ($i = 0; $i -lt 45; $i++) {
        Start-Sleep -Seconds 2
        try {
            $c = New-Object Net.Sockets.TcpClient
            $c.Connect('127.0.0.1', 10808)
            $c.Close()
            $portOk = $true
            break
        } catch { }
    }
    if ($portOk) { break }
    Log "port 10808 not ready on attempt $attempt"
}
if (-not $portOk) {
    Set-ItemProperty -Path $is -Name ProxyEnable -Value 0
    Fail 'v2rayN 10808 not listening; system proxy left OFF'
}

# 11. Fail unless 10808 is loopback-only.
$listen = Get-NetTCPConnection -LocalPort 10808 -State Listen -ErrorAction SilentlyContinue
if (-not $listen) {
    Set-ItemProperty -Path $is -Name ProxyEnable -Value 0
    Fail '10808 not listening'
}
$addrs = ($listen.LocalAddress | Sort-Object -Unique) -join ','
Log "10808 listen=$addrs"
$bad = @($listen.LocalAddress | Where-Object { $_ -notmatch '^127\.' -and $_ -ne '::1' })
if ($bad.Count -gt 0) {
    Get-Process v2rayN, sing-box -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Set-ItemProperty -Path $is -Name ProxyEnable -Value 0
    Fail ("10808 not loopback-only: " + ($bad -join ',') + "; v2rayN stopped, system proxy left OFF")
}

# 12. Set the system proxy and test through it.
Set-ItemProperty -Path $is -Name ProxyEnable -Value 1
Set-ItemProperty -Path $is -Name ProxyServer -Value '127.0.0.1:10808'
$code = & curl.exe -x http://127.0.0.1:10808 -s -o NUL -w '%{http_code}' --max-time 25 https://www.google.com/generate_204
Log "google_http=$code"
if ($code -notmatch '^(204|200)$') {
    Set-ItemProperty -Path $is -Name ProxyEnable -Value 0
    Fail "proxy test failed code=$code; system proxy left OFF"
}

Log 'restore OK'
exit 0
