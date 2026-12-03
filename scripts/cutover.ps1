#Requires -RunAsAdministrator
param(
    [string]$V2rayNDir = 'C:\Program Files\v2rayN',
    [string]$ClashVergeDir = 'C:\Program Files\Clash Verge'
)
$ErrorActionPreference = 'Stop'
$log = 'C:\Program Files\ClashGuard\cutover.log'
New-Item -ItemType Directory -Path (Split-Path $log) -Force | Out-Null
function Log($m) {
    $ts = Get-Date -Format 'yyyy-MM-dd HH:mm:ss'
    "$ts $m" | Out-File $log -Append -Encoding utf8
    Write-Host $m
}
function Fail($m) {
    Log "FAIL: $m"
    throw $m
}
function Find-ExeDir([string]$exe, [string[]]$candidates) {
    $n = [IO.Path]::GetFileNameWithoutExtension($exe)
    $p = Get-Process -Name $n -ErrorAction SilentlyContinue | Where-Object { $_.Path } | Select-Object -First 1
    if ($p) { return (Split-Path -Parent $p.Path) }
    foreach ($c in $candidates) { if (Test-Path -LiteralPath (Join-Path $c $exe)) { return $c } }
    return ''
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
function Test-Port($port) {
    try {
        $c = New-Object Net.Sockets.TcpClient
        $c.Connect('127.0.0.1', $port)
        $c.Close()
        return $true
    } catch { return $false }
}
function RestoreV2rayN {
    $v2exe = Join-Path $v2rayDir 'v2rayN.exe'
    if (-not (Test-Path -LiteralPath $v2exe)) {
        Log 'RESTORE: v2rayN not present; starting Clash Verge'
        Start-Process explorer.exe -ArgumentList (Join-Path $ClashVergeDir 'clash-verge.exe')
        $ok = $false
        for ($i = 0; $i -lt 60; $i++) {
            Start-Sleep -Seconds 2
            $meta = Get-NetAdapter -Name 'Meta' -ErrorAction SilentlyContinue
            if (-not $meta -or $meta.Status -ne 'Up') { continue }
            $code = & "$env:SystemRoot\System32\curl.exe" --noproxy '*' -s -o NUL -w '%{http_code}' --max-time 20 https://www.google.com/generate_204
            if ($code -match '^(204|200)$') { $ok = $true; break }
        }
        if (-not $ok) { Log 'RESTORE: Clash Verge did not come up with 204' }
        return
    }
    Log 'RESTORE v2rayN'
    Get-Service clash_verge_service -ErrorAction SilentlyContinue | Stop-Service -Force -ErrorAction SilentlyContinue
    Get-Process clash-verge, verge-mihomo -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
    Get-NetAdapter -Name 'Meta' -ErrorAction SilentlyContinue | Disable-NetAdapter -Confirm:$false -ErrorAction SilentlyContinue
    $svc = Get-Service clash_verge_service -ErrorAction SilentlyContinue
    if ($svc -and $svc.Status -ne 'Stopped') { Log 'RESTORE: WARN service not stopped' }
    $meta = Get-NetAdapter -Name 'Meta' -ErrorAction SilentlyContinue
    if ($meta -and $meta.Status -eq 'Up') { Log 'RESTORE: WARN Meta still up' }
    $vp = Join-Path $env:APPDATA 'io.github.clash-verge-rev.clash-verge-rev\verge.yaml'
    if (Test-Path -LiteralPath $vp) {
        $vt = [System.IO.File]::ReadAllText($vp, [System.Text.Encoding]::UTF8)
        $vt = $vt -replace 'enable_tun_mode:\s*true', 'enable_tun_mode: false'
        [System.IO.File]::WriteAllText($vp, $vt, (New-Object System.Text.UTF8Encoding($false)))
    }
    $is = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings'
    Set-ItemProperty $is -Name ProxyEnable -Value 0
    Set-ItemProperty $is -Name ProxyServer -Value ''
    Set-ItemProperty $is -Name AutoConfigURL -Value ''
    netsh winhttp reset proxy | Out-Null
    Start-Process -FilePath $v2exe -WorkingDirectory $v2rayDir
    $portOk = $false
    for ($i = 0; $i -lt 45; $i++) {
        Start-Sleep -Seconds 2
        if (Test-Port 10808) { $portOk = $true; break }
    }
    if (-not $portOk) {
        Set-ItemProperty $is -Name ProxyEnable -Value 0
        Log 'RESTORE: 10808 not listening; system proxy left OFF'
        return
    }
    $listen = Get-NetTCPConnection -LocalPort 10808 -State Listen -ErrorAction SilentlyContinue
    $bad = @($listen.LocalAddress | Where-Object { $_ -notmatch '^127\.' -and $_ -ne '::1' })
    $badUdp = @(Get-NetUDPEndpoint -LocalPort 10808 -ErrorAction SilentlyContinue | Where-Object { $_.LocalAddress -notmatch '^127\.' -and $_.LocalAddress -ne '::1' } | Select-Object -ExpandProperty LocalAddress)
    if ($bad.Count -gt 0 -or $badUdp.Count -gt 0) {
        Get-Process v2rayN, sing-box -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
        Set-ItemProperty $is -Name ProxyEnable -Value 0
        Log ("RESTORE: 10808 not loopback-only (tcp=" + ($bad -join ',') + " udp=" + ($badUdp -join ',') + "); v2rayN stopped, proxy left OFF")
        return
    }
    $code = & "$env:SystemRoot\System32\curl.exe" -x http://127.0.0.1:10808 -s -o NUL -w '%{http_code}' --max-time 25 https://www.google.com/generate_204
    if ($code -notmatch '^(204|200)$') {
        Set-ItemProperty $is -Name ProxyEnable -Value 0
        Log "RESTORE: proxy test failed code=$code; system proxy left OFF"
        return
    }
    Set-ItemProperty $is -Name ProxyServer -Value '127.0.0.1:10808'
    Set-ItemProperty $is -Name ProxyEnable -Value 1
    Log 'RESTORE done'
}

Log 'cutover start'
$verge = Join-Path $env:APPDATA 'io.github.clash-verge-rev.clash-verge-rev'
$profile = Join-Path $verge 'profiles\guard.yaml'
$v2rayDir = $V2rayNDir

# Preflight: service and profile must already be ready; do not stop v2rayN otherwise.
$svc = Get-Service clash_verge_service -ErrorAction SilentlyContinue
if (-not $svc -or $svc.Status -ne 'Running') { Fail 'service clash_verge_service not Running; install via Clash Verge Settings -> Service Mode first' }
if (-not (Test-Path 'C:\ProgramData\clash-verge-service\cores\verge-mihomo.exe')) { Fail 'staged service core missing' }
if (-not (Test-Path $profile)) { Fail 'profile guard.yaml missing' }
$profilesYaml = Get-Content (Join-Path $verge 'profiles.yaml') -Raw
if ($profilesYaml -notmatch 'current:\s*guard') { Fail 'current profile is not guard' }
if (Get-ScheduledTask -ErrorAction SilentlyContinue | Where-Object { $_.TaskName -match '^ClashGuard' }) { Fail 'ClashGuard task exists; run off.ps1 first' }
if (Get-NetFirewallRule -Group 'ClashGuard' -ErrorAction SilentlyContinue) { Fail 'ClashGuard firewall rules exist; run off.ps1 first' }
$rp1 = Join-Path $verge 'ruleset\loyalsoldier-direct.yaml'
$rp2 = Join-Path $verge 'ruleset\loyalsoldier-cncidr.yaml'
# Only required when the profile uses the Loyalsoldier rule providers; Mihomo
# downloads them the first time Clash Verge starts with this profile.
$profText = Get-Content $profile -Raw -Encoding UTF8
if ($profText -match 'loyalsoldier-direct') {
    if (-not (Test-Path $rp1) -or (Get-Item $rp1).Length -lt 100) { Fail 'rule provider direct missing/empty; start Clash Verge once with the guard profile so it downloads ruleset\loyalsoldier-direct.yaml' }
}
if ($profText -match 'loyalsoldier-cncidr') {
    if (-not (Test-Path $rp2) -or (Get-Item $rp2).Length -lt 100) { Fail 'rule provider cncidr missing/empty; start Clash Verge once with the guard profile so it downloads ruleset\loyalsoldier-cncidr.yaml' }
}
if (-not (Test-Path (Join-Path $v2rayDir 'v2rayN.exe'))) { Log 'v2rayN not present; cutover will use Clash Verge only' }

# Record original proxy and clear it BEFORE stopping v2rayN.
$is = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings'
$orig = Get-ItemProperty $is
Log ('original proxy=' + $orig.ProxyEnable + '/' + $orig.ProxyServer)
Set-ItemProperty $is -Name ProxyEnable -Value 0
Set-ItemProperty $is -Name ProxyServer -Value ''
Set-ItemProperty $is -Name AutoConfigURL -Value ''
netsh winhttp reset proxy | Out-Null

# Stop Clash Verge (sidecar or service core) and v2rayN, then wait until no TUN carries a
# default route: v2rayN's singbox_tun and Clash Verge's own Meta. The network adapter left
# can have any name (WLAN, Ethernet in any language, PPPoE...).
function Get-TunIndexes {
    @(Get-NetAdapter -IncludeHidden -ErrorAction SilentlyContinue | Where-Object {
        ($_.Name -eq 'Meta') -or ($_.Name -eq 'singbox_tun') -or
        ($_.InterfaceDescription -match 'Meta Tunnel|Mihomo|sing-box|singbox')
    } | ForEach-Object { $_.ifIndex })
}
function Get-DefaultRoutes([bool]$tun) {
    $idx = Get-TunIndexes
    @(Get-NetRoute -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue | Where-Object { ($idx -contains $_.InterfaceIndex) -eq $tun })
}
Get-Process clash-verge, verge-mihomo, verge-mihomo-alpha -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 3
Get-Process v2rayN, sing-box -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
for ($i = 0; $i -lt 30; $i++) {
    Start-Sleep -Seconds 1
    if (@(Get-DefaultRoutes $true).Count -eq 0) { break }
    # The Clash Verge service may have started its core again: Clash Verge restarts it below.
    Get-Process verge-mihomo, verge-mihomo-alpha, sing-box -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
}
$stale = Get-NetAdapter -Name 'singbox_tun' -ErrorAction SilentlyContinue
if ($stale) {
    Disable-NetAdapter -Name 'singbox_tun' -Confirm:$false -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
}
$metaLeft = $false
$left = @(Get-DefaultRoutes $true)
if ($left.Count -gt 0) {
    $other = @($left | Where-Object { $_.InterfaceAlias -ne 'Meta' })
    if ($other.Count -gt 0) { RestoreV2rayN; Fail ('default route still via ' + (($other | ForEach-Object { $_.InterfaceAlias }) -join ',')) }
    # Only Clash Verge's own TUN is left; Clash Verge restarts it with the hardened config below.
    $metaLeft = $true
    Log 'Clash Verge TUN Meta still has a default route after 30 s; it is restarted below'
}
$net = @(Get-DefaultRoutes $false)
if ($net.Count -eq 0) { RestoreV2rayN; Fail 'no default route through a network adapter; is the network connected?' }
Log ('clients stopped; default route via ' + ((@($net | ForEach-Object { $_.InterfaceAlias }) | Select-Object -Unique) -join ','))

# Enable TUN, fix the Clash Verge control-plane config, and start Clash Verge
# non-elevated (explorer) so it does not become an admin task.
$vp = Join-Path $verge 'verge.yaml'
$vtext = [System.IO.File]::ReadAllText($vp, [System.Text.Encoding]::UTF8)
$vtext = $vtext -replace 'enable_tun_mode:\s*false', 'enable_tun_mode: true'
$vtext = $vtext -replace 'enable_auto_launch:\s*false', 'enable_auto_launch: true'
$vtext = $vtext -replace 'enable_dns_settings:\s*true', 'enable_dns_settings: false'
if ($vtext -notmatch '(?m)^enable_tun_mode:') { $vtext = $vtext.TrimEnd() + "`nenable_tun_mode: true`n" }
if ($vtext -notmatch '(?m)^enable_auto_launch:') { $vtext = $vtext.TrimEnd() + "`nenable_auto_launch: true`n" }
if ($vtext -notmatch '(?m)^enable_dns_settings:') { $vtext = $vtext.TrimEnd() + "`nenable_dns_settings: false`n" }
[System.IO.File]::WriteAllText($vp, $vtext, (New-Object System.Text.UTF8Encoding($false)))
$cvExe = Join-Path $ClashVergeDir 'clash-verge.exe'
if (Test-Path -LiteralPath $cvExe) {
    Set-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'Clash Verge' -Value ('"' + $cvExe + '"')
    Log 'auto-launch Run key set'
}

# config.yaml/dns_config.yaml are restored from the user's backup and override the
# profile; without this the TUN runs with IPv6, mips stack and no strict route.
foreach ($name in 'config.yaml', 'dns_config.yaml') {
    $cp = Join-Path $verge $name
    if (-not (Test-Path -LiteralPath $cp)) { continue }
    $ct = [System.IO.File]::ReadAllText($cp, [System.Text.Encoding]::UTF8)
    $ct = $ct -replace '(?m)^ipv6:\s*true', 'ipv6: false'
    $ct = $ct -replace '(?m)^(\s*)stack:\s*mips\s*$', '${1}stack: mixed'
    $ct = $ct -replace '(?m)^(\s*)strict-route:\s*false', '${1}strict-route: true'
    $ct = $ct -replace '(?m)^(\s*)dns-mode:\s*\S+', '${1}dns-mode: hijack'
    [System.IO.File]::WriteAllText($cp, $ct, (New-Object System.Text.UTF8Encoding($false)))
}
$cfgText = Get-Content -LiteralPath (Join-Path $verge 'config.yaml') -Raw -Encoding UTF8 -ErrorAction SilentlyContinue
if ($cfgText -match '(?m)^ipv6:\s*true' -or $cfgText -match '(?m)^\s*stack:\s*mips' -or $cfgText -match '(?m)^\s*strict-route:\s*false') {
    RestoreV2rayN
    Fail 'Clash Verge config.yaml still overrides TUN hardening'
}
Log 'verge config hardened'
Start-Process explorer.exe -ArgumentList (Join-Path $ClashVergeDir 'clash-verge.exe')

$tunOk = $false
for ($i = 0; $i -lt 60; $i++) {
    Start-Sleep -Seconds 2
    $tun = Get-NetAdapter -Name 'Meta' -ErrorAction SilentlyContinue
    if ($tun -and $tun.Status -eq 'Up') { $tunOk = $true; break }
}
if (-not $tunOk) { RestoreV2rayN; Fail 'TUN Meta not Up' }
# A TUN that never went away is up at once: give Clash Verge time to restart its core.
if ($metaLeft) { Start-Sleep -Seconds 15 }

$defaults = Get-NetRoute -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue | Where-Object { $_.InterfaceAlias -eq 'Meta' }
if (-not $defaults) { RestoreV2rayN; Fail 'default route not via Meta' }

# The core may still be selecting a node right after it starts: try a few times.
for ($i = 0; $i -lt 3; $i++) {
    if ($i -gt 0) { Start-Sleep -Seconds 5 }
    $code = & "$env:SystemRoot\System32\curl.exe" --noproxy '*' -s -o NUL -w '%{http_code}' --max-time 25 https://www.google.com/generate_204
    Log "noproxy_http=$code"
    if ($code -match '^(204|200)$') { break }
}
if ($code -notmatch '^(204|200)$') { RestoreV2rayN; Fail "TUN egress test failed code=$code" }

Log 'CUTOVER OK'
exit 0
