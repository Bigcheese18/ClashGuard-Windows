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
function Test-Port($port) {
    try {
        $c = New-Object Net.Sockets.TcpClient
        $c.Connect('127.0.0.1', $port)
        $c.Close()
        return $true
    } catch { return $false }
}
function RestoreV2rayN {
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
    Start-Process -FilePath '$V2rayNDir\v2rayN.exe' -WorkingDirectory '$V2rayNDir'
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
    if ($bad.Count -gt 0) {
        Get-Process v2rayN, sing-box -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
        Set-ItemProperty $is -Name ProxyEnable -Value 0
        Log ("RESTORE: 10808 not loopback-only (" + ($bad -join ',') + "); v2rayN stopped, proxy left OFF")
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
if (-not (Test-Path $rp1) -or (Get-Item $rp1).Length -lt 100) { Fail 'rule provider direct missing/empty' }
if (-not (Test-Path $rp2) -or (Get-Item $rp2).Length -lt 100) { Fail 'rule provider cncidr missing/empty' }
if (-not (Test-Path (Join-Path $v2rayDir 'v2rayN.exe'))) { Fail 'v2rayN.exe missing' }

# Record original proxy and clear it BEFORE stopping v2rayN.
$is = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings'
$orig = Get-ItemProperty $is
Log ('original proxy=' + $orig.ProxyEnable + '/' + $orig.ProxyServer)
Set-ItemProperty $is -Name ProxyEnable -Value 0
Set-ItemProperty $is -Name ProxyServer -Value ''
Set-ItemProperty $is -Name AutoConfigURL -Value ''
netsh winhttp reset proxy | Out-Null

# Stop Clash Verge (it may be running sidecar) and v2rayN, wait for the old TUN to disappear.
Get-Process clash-verge, verge-mihomo -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 3
Get-Process v2rayN -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
for ($i = 0; $i -lt 60; $i++) {
    Start-Sleep -Seconds 1
    if (-not (Get-NetAdapter -Name 'singbox_tun' -ErrorAction SilentlyContinue)) { break }
}
$stale = Get-NetAdapter -Name 'singbox_tun' -ErrorAction SilentlyContinue
if ($stale) {
    Disable-NetAdapter -Name 'singbox_tun' -Confirm:$false -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
}
$defaults = Get-NetRoute -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue
$nonWlan = $defaults | Where-Object { $_.InterfaceAlias -ne 'WLAN' }
if ($nonWlan) { RestoreV2rayN; Fail ('default route still via ' + ($nonWlan.InterfaceAlias -join ',')) }
Log 'v2rayN stopped; default route only WLAN'

# Enable TUN and start Clash Verge non-elevated (explorer) so it does not become an admin task.
$vp = Join-Path $verge 'verge.yaml'
$vtext = [System.IO.File]::ReadAllText($vp, [System.Text.Encoding]::UTF8)
$vtext = $vtext -replace 'enable_tun_mode: false', 'enable_tun_mode: true'
[System.IO.File]::WriteAllText($vp, $vtext, (New-Object System.Text.UTF8Encoding($false)))
Start-Process explorer.exe -ArgumentList '$ClashVergeDir\clash-verge.exe'

$tunOk = $false
for ($i = 0; $i -lt 60; $i++) {
    Start-Sleep -Seconds 2
    $tun = Get-NetAdapter -Name 'Meta' -ErrorAction SilentlyContinue
    if ($tun -and $tun.Status -eq 'Up') { $tunOk = $true; break }
}
if (-not $tunOk) { RestoreV2rayN; Fail 'TUN Meta not Up' }

$defaults = Get-NetRoute -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue | Where-Object { $_.InterfaceAlias -eq 'Meta' }
if (-not $defaults) { RestoreV2rayN; Fail 'default route not via Meta' }

$code = & "$env:SystemRoot\System32\curl.exe" --noproxy '*' -s -o NUL -w '%{http_code}' --max-time 25 https://www.google.com/generate_204
Log "noproxy_http=$code"
if ($code -notmatch '^(204|200)$') { RestoreV2rayN; Fail "TUN egress test failed code=$code" }

Log 'CUTOVER OK'
exit 0
