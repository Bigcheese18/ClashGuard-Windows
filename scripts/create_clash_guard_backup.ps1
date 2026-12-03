param(
    [string]$V2rayNDir = 'C:\Program Files\v2rayN',
    [string]$ClashVergeDir = 'C:\Program Files\Clash Verge',
    [string]$BackupRoot = (Join-Path $env:USERPROFILE ('clash-guard-backup\' + (Get-Date -Format 'yyyyMMdd-HHmmss')))
)
$ErrorActionPreference = 'Stop'

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$root = Join-Path $env:USERPROFILE 'clash-guard-backup'
$dest = $BackupRoot
$v2rayDir = $V2rayNDir
New-Item -ItemType Directory -Path $dest -Force | Out-Null
$vergeCfg = Join-Path $env:APPDATA 'io.github.clash-verge-rev.clash-verge-rev'
$v2Dest = Join-Path $dest 'v2rayN'
$vergeDest = Join-Path $dest 'clash-verge\io.github.clash-verge-rev.clash-verge-rev'
New-Item -ItemType Directory -Path $v2Dest, $vergeDest -Force | Out-Null

# v2rayN config (not the huge core binaries); v2rayN may not exist on a fresh machine.
$hasV2 = Test-Path -LiteralPath (Join-Path $v2rayDir 'v2rayN.exe')
if ($hasV2) {
    Copy-Item (Join-Path $v2rayDir 'guiConfigs') $v2Dest -Recurse -Force
    Copy-Item (Join-Path $v2rayDir 'binConfigs') $v2Dest -Recurse -Force
} else {
    Write-Output 'v2rayN not present; skipping v2rayN backup'
}

# Clash Verge config dir (includes profiles, verge.yaml, generated configs, geo data)
Get-ChildItem $vergeCfg -Force | Copy-Item -Destination $vergeDest -Recurse -Force

# Record original state for restore
$state = [ordered]@{
    timestamp     = $stamp
    v2rayDir      = $v2rayDir
    v2rayPresent  = $hasV2
    vergeCfg      = $vergeCfg
    systemProxy   = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings' |
        Select-Object ProxyEnable, ProxyServer, AutoConfigURL
    firewall      = Get-NetFirewallProfile |
        Select-Object Name, Enabled, DefaultInboundAction, DefaultOutboundAction
    chromePolicy  = Get-ItemProperty 'HKLM:\SOFTWARE\Policies\Google\Chrome' -ErrorAction SilentlyContinue |
        Select-Object WebRtcIPHandling
    edgePolicy    = Get-ItemProperty 'HKLM:\SOFTWARE\Policies\Microsoft\Edge' -ErrorAction SilentlyContinue |
        Select-Object WebRtcLocalhostIpHandling
    adapters      = Get-NetAdapter |
        Select-Object Name, InterfaceDescription, Status, ifIndex
    processes     = Get-Process -ErrorAction SilentlyContinue |
        Where-Object { $_.ProcessName -match 'v2rayN|sing-box|clash-verge|verge-mihomo' } |
        Select-Object ProcessName, Id
}
$state | ConvertTo-Json -Depth 6 | Out-File (Join-Path $dest 'state.json') -Encoding utf8

# restore.ps1: one elevated command returns to the pre-change state
$restore = @'
#Requires -RunAsAdministrator
$ErrorActionPreference = 'Continue'
$log = Join-Path $PSScriptRoot 'restore.log'
function Log($m) {
    $ts = Get-Date -Format 'yyyy-MM-dd HH:mm:ss'
    "$ts $m" | Out-File $log -Append -Encoding utf8
    Write-Host $m
}

Log 'restore start'
$state = Get-Content (Join-Path $PSScriptRoot 'state.json') -Raw | ConvertFrom-Json
$v2rayDir = $state.v2rayDir
$vergeCfg = $state.vergeCfg
$guardDir = 'C:\Program Files\ClashGuard'
$clashVergeDir = '__CLASH_VERGE_DIR__'
$hasV2 = [bool]$state.v2rayPresent
if ($null -eq $state.v2rayPresent) { $hasV2 = Test-Path -LiteralPath (Join-Path $v2rayDir 'v2rayN.exe') }

# 0. Stand down the watchdog first: flag, process, and every ClashGuard task.
if (Test-Path -LiteralPath $guardDir) {
    New-Item -ItemType File -Path (Join-Path $guardDir 'off.flag') -Force | Out-Null
}
Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" -ErrorAction SilentlyContinue |
    Where-Object { $_.CommandLine -match 'ClashGuard\\watchdog\.ps1' } |
    ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
Get-ScheduledTask -ErrorAction SilentlyContinue | Where-Object { $_.TaskName -match '^ClashGuard' } | ForEach-Object {
    Stop-ScheduledTask -TaskName $_.TaskName -ErrorAction SilentlyContinue
    Unregister-ScheduledTask -TaskName $_.TaskName -Confirm:$false -ErrorAction SilentlyContinue
}
Log 'watchdog stopped'

# 1. Stop both clients
Get-Process clash-verge, verge-mihomo -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Get-Process v2rayN, sing-box -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 2

# 1b. Remove the WFP kill switch (ClashGuard 0.5 and later). wfp.cs is taken only from the
#     admin-only guard dir: this backup folder is user-writable and this script runs elevated.
$wfpSrc = Join-Path $guardDir 'wfp.cs'
if (Test-Path -LiteralPath $wfpSrc) {
    try {
        if (-not ('ClashGuardWfp.Guard' -as [type])) { Add-Type -Path $wfpSrc }
        $n = [ClashGuardWfp.Guard]::Remove()
        Log ('WFP filters removed: ' + $n + '; now ' + [ClashGuardWfp.Guard]::Read())
    } catch { Log ('FAIL: could not remove the WFP filters: ' + $_); exit 1 }
}

# 2. Restore firewall profiles BEFORE removing guard rules, so egress is never
#    blocked by an ordering mistake. NotConfigured (Enabled=2, action=0) is GPO-only:
#    write what Windows enforces for it instead (on, inbound Block, outbound Allow).
foreach ($p in $state.firewall) {
    $en = [int]$p.Enabled; if ($en -eq 2) { $en = 1 }
    $in = [int]$p.DefaultInboundAction; if ($in -eq 0) { $in = 4 }
    $out = [int]$p.DefaultOutboundAction; if ($out -eq 0) { $out = 2 }
    Set-NetFirewallProfile -Profile $p.Name -Enabled $en -DefaultOutboundAction $out -DefaultInboundAction $in -ErrorAction SilentlyContinue
}
$probe = if ($hasV2) { 'https://www.google.com/generate_204' } else { 'https://www.baidu.com' }
$early = & "$env:SystemRoot\System32\curl.exe" --noproxy '*' -s -o NUL -w '%{http_code}' --max-time 20 $probe
Log "early_egress=$early"
$earlyOk = if ($hasV2) { $early -match '^(204|200)$' } else { $early -match '^(200|204|301|302)$' }
if (-not $earlyOk) {
    Set-NetFirewallProfile -Profile Domain, Private, Public -Enabled False -DefaultOutboundAction Allow -ErrorAction SilentlyContinue
    Log 'FAIL: egress failed after profile restore; guard rules kept'
    exit 1
}

# 2b. Re-enable the pre-existing allow rules the installer disabled.
$allowFile = Join-Path $guardDir 'firewall-allow-original.json'
if (Test-Path -LiteralPath $allowFile) {
    try {
        $raw = Get-Content -LiteralPath $allowFile -Raw -Encoding UTF8 | ConvertFrom-Json
        $names = @()
        foreach ($item in @($raw)) {
            if ($item -is [string]) { $names += $item }
            elseif ($item.value) { $names += @($item.value | Where-Object { $_ -is [string] }) }
        }
        $names = @($names | Select-Object -Unique)
        foreach ($n in $names) { if ($n) { Set-NetFirewallRule -Name $n -Enabled True -ErrorAction SilentlyContinue } }
        Log ('pre-existing allow rules re-enabled: ' + $names.Count)
    } catch { Log 'WARN: could not re-enable saved allow rules' }
}
$svcFile = Join-Path $guardDir 'firewall-services-original.json'
if (Test-Path -LiteralPath $svcFile) {
    try {
        $svcs = Get-Content -LiteralPath $svcFile -Raw -Encoding UTF8 | ConvertFrom-Json
        foreach ($s in @($svcs)) {
            if ([int]$s.Status -eq 4 -or [string]$s.Status -eq 'Running') { Start-Service -Name $s.Name -ErrorAction SilentlyContinue }
        }
        Log 'dynamic-allow services restored'
    } catch { Log 'WARN: could not restore dynamic-allow services' }
}

# 2c. Only now remove the guard rules.
Get-NetFirewallRule -Group 'ClashGuard' -ErrorAction SilentlyContinue | Remove-NetFirewallRule -ErrorAction SilentlyContinue
Get-NetFirewallRule -Group 'ClashGuardRepair' -ErrorAction SilentlyContinue | Remove-NetFirewallRule -ErrorAction SilentlyContinue
Log 'guard rules removed'

if ($hasV2) {
# 3. Remove Clash Verge service mode if it was installed
Get-Service -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -match 'clash_verge_service' } |
    ForEach-Object { Stop-Service $_.Name -Force -ErrorAction SilentlyContinue }
$uninstaller = Join-Path $clashVergeDir 'resources\clash-verge-service-uninstall.exe'
if (Test-Path -LiteralPath $uninstaller) {
    $p = Start-Process $uninstaller -ArgumentList '/S' -PassThru -ErrorAction SilentlyContinue
    if ($p) { $null = $p.WaitForExit(30000) }
}

# 3b. Disable leftover TUN adapters.
Get-NetAdapter -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -match '^(singbox_tun|Mihomo|Meta)' -or $_.InterfaceDescription -match 'wintun|sing-tun|Mihomo' } |
    ForEach-Object { Disable-NetAdapter -Name $_.Name -Confirm:$false -ErrorAction SilentlyContinue }
Start-Sleep -Seconds 2
} else {
    Log 'v2rayN not present; keeping Clash Verge service mode'
}

# 4. Restore config directories by copying over (no destructive delete).
New-Item -ItemType Directory -Path $vergeCfg -Force | Out-Null
if ($hasV2) {
    New-Item -ItemType Directory -Path (Join-Path $v2rayDir 'guiConfigs'), (Join-Path $v2rayDir 'binConfigs') -Force | Out-Null
    Copy-Item (Join-Path $PSScriptRoot 'v2rayN\guiConfigs\*') -Destination (Join-Path $v2rayDir 'guiConfigs') -Recurse -Force
    Copy-Item (Join-Path $PSScriptRoot 'v2rayN\binConfigs\*') -Destination (Join-Path $v2rayDir 'binConfigs') -Recurse -Force
}
Get-ChildItem (Join-Path $PSScriptRoot 'clash-verge\io.github.clash-verge-rev.clash-verge-rev') -Force |
    Copy-Item -Destination $vergeCfg -Recurse -Force

if ($hasV2) {
# 4b. Force v2rayN loopback-only before it starts.
$guiCfg = Join-Path $v2rayDir 'guiConfigs\guiNConfig.json'
try {
    $json = Get-Content -LiteralPath $guiCfg -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($json.Inbound -and $json.Inbound.Count -gt 0) {
        $json.Inbound[0].AllowLANConn = $false
        [System.IO.File]::WriteAllText($guiCfg, ($json | ConvertTo-Json -Depth 100), (New-Object System.Text.UTF8Encoding($false)))
        Log 'v2rayN AllowLANConn=false'
    }
} catch { Log ('WARN: guiNConfig: ' + $_) }
$binCfg = Join-Path $v2rayDir 'binConfigs\config.json'
if (Test-Path -LiteralPath $binCfg) {
    try {
        $bj = Get-Content -LiteralPath $binCfg -Raw -Encoding UTF8 | ConvertFrom-Json
        $changed = $false
        foreach ($inb in @($bj.inbounds)) { if ($null -ne $inb.listen) { $inb.listen = '127.0.0.1'; $changed = $true } }
        if ($changed) {
            [System.IO.File]::WriteAllText($binCfg, ($bj | ConvertTo-Json -Depth 100), (New-Object System.Text.UTF8Encoding($false)))
            Log 'v2rayN binConfigs listen=127.0.0.1'
        }
    } catch { Log ('WARN: binConfigs: ' + $_) }
}
}

# 5. Restore system proxy
if ($null -ne $state.systemProxy.ProxyEnable) {
    Set-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings' -Name ProxyEnable -Value $state.systemProxy.ProxyEnable
}
if ($state.systemProxy.ProxyServer) {
    Set-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings' -Name ProxyServer -Value $state.systemProxy.ProxyServer
}
netsh winhttp reset proxy | Out-Null

# 6. Restore Chrome WebRTC policy
if ($state.chromePolicy -and $state.chromePolicy.WebRtcIPHandling) {
    New-Item -Path 'HKLM:\SOFTWARE\Policies\Google\Chrome' -Force | Out-Null
    Set-ItemProperty -Path 'HKLM:\SOFTWARE\Policies\Google\Chrome' -Name WebRtcIPHandling -Value $state.chromePolicy.WebRtcIPHandling
}

if (-not $hasV2) {
    Log 'v2rayN not present; starting Clash Verge'
    Start-Process explorer.exe -ArgumentList (Join-Path $clashVergeDir 'clash-verge.exe')
    $ok = $false
    for ($i = 0; $i -lt 60; $i++) {
        Start-Sleep -Seconds 2
        $meta = Get-NetAdapter -Name 'Meta' -ErrorAction SilentlyContinue
        if (-not $meta -or $meta.Status -ne 'Up') { continue }
        $code = & "$env:SystemRoot\System32\curl.exe" --noproxy '*' -s -o NUL -w '%{http_code}' --max-time 20 https://www.google.com/generate_204
        if ($code -match '^(204|200)$') { $ok = $true; break }
    }
    if (-not $ok) { Log 'FAIL: Clash Verge did not come up with 204'; exit 1 }
    Log 'restore end'
    exit 0
}

# 7. Start v2rayN and verify 10808 is loopback-only (TCP and UDP), then egress.
$portOk = $false
for ($attempt = 1; $attempt -le 2; $attempt++) {
    Get-Process v2rayN, sing-box -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
    Start-Process (Join-Path $v2rayDir 'v2rayN.exe') -WorkingDirectory $v2rayDir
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
Log "port10808=$portOk"
if (-not $portOk) { Log 'FAIL: v2rayN 10808 not listening'; exit 1 }

$bad = @(Get-NetTCPConnection -LocalPort 10808 -State Listen -ErrorAction SilentlyContinue |
    Where-Object { $_.LocalAddress -notmatch '^127\.' -and $_.LocalAddress -ne '::1' } |
    Select-Object -ExpandProperty LocalAddress)
$badUdp = @(Get-NetUDPEndpoint -LocalPort 10808 -ErrorAction SilentlyContinue |
    Where-Object { $_.LocalAddress -notmatch '^127\.' -and $_.LocalAddress -ne '::1' } |
    Select-Object -ExpandProperty LocalAddress)
if ($bad.Count -gt 0 -or $badUdp.Count -gt 0) {
    Get-Process v2rayN, sing-box -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Log ('FAIL: 10808 not loopback-only: tcp=' + ($bad -join ',') + ' udp=' + ($badUdp -join ','))
    exit 1
}
$code = & curl.exe -x http://127.0.0.1:10808 -s -o NUL -w '%{http_code}' --max-time 25 https://claude.ai
Log "claude_http=$code"
if ($code -notmatch '^(204|200)$') {
    Set-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings' -Name ProxyEnable -Value 0
    Log 'FAIL: proxy egress failed; system proxy left OFF'
    exit 1
}
Log 'restore end'
exit 0
'@
$restore = $restore.Replace('__CLASH_VERGE_DIR__', $ClashVergeDir)
$restore | Out-File (Join-Path $dest 'restore.ps1') -Encoding utf8

# Record the hash so harden_paths.ps1 can refuse a tampered copy.
$state.restoreSha256 = (Get-FileHash -LiteralPath (Join-Path $dest 'restore.ps1') -Algorithm SHA256).Hash
$state | ConvertTo-Json -Depth 6 | Out-File (Join-Path $dest 'state.json') -Encoding utf8

# Keep a copy of this backup script inside the backup
Copy-Item $PSCommandPath (Join-Path $dest 'create_backup.ps1') -Force

Write-Output "BACKUP=$dest"
