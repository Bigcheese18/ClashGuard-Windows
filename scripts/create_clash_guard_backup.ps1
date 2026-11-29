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

# v2rayN config (not the huge core binaries)
Copy-Item (Join-Path $v2rayDir 'guiConfigs') $v2Dest -Recurse -Force
Copy-Item (Join-Path $v2rayDir 'binConfigs') $v2Dest -Recurse -Force

# Clash Verge config dir (includes profiles, verge.yaml, generated configs, geo data)
Get-ChildItem $vergeCfg -Force | Copy-Item -Destination $vergeDest -Recurse -Force

# Record original state for restore
$state = [ordered]@{
    timestamp     = $stamp
    v2rayDir      = $v2rayDir
    vergeCfg      = $vergeCfg
    systemProxy   = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings' |
        Select-Object ProxyEnable, ProxyServer, AutoConfigURL
    firewall      = Get-NetFirewallProfile |
        Select-Object Name, Enabled, DefaultInboundAction, DefaultOutboundAction
    chromePolicy  = Get-ItemProperty 'HKLM:\SOFTWARE\Policies\Google\Chrome' -ErrorAction SilentlyContinue |
        Select-Object WebRtcIPHandling
    adapters      = Get-NetAdapter |
        Select-Object Name, InterfaceDescription, Status, ifIndex
    processes     = Get-Process -ErrorAction SilentlyContinue |
        Where-Object { $_.ProcessName -match 'v2rayN|sing-box|clash-verge|verge-mihomo' } |
        Select-Object ProcessName, Id
}
$state | ConvertTo-Json -Depth 6 | Out-File (Join-Path $dest 'state.json') -Encoding utf8

# restore.ps1: one elevated command returns to the pre-change state
$restore = @'
$ErrorActionPreference = 'Continue'
$log = Join-Path $PSScriptRoot 'restore.log'
function Log($m) {
    $ts = Get-Date -Format 'yyyy-MM-dd HH:mm:ss'
    "$ts $m" | Out-File $log -Append -Encoding utf8
}

Log 'restore start'
$state = Get-Content (Join-Path $PSScriptRoot 'state.json') -Raw | ConvertFrom-Json
$v2rayDir = $state.v2rayDir
$vergeCfg = $state.vergeCfg

# 1. Stop both clients
Get-Process clash-verge, verge-mihomo -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Get-Process v2rayN, sing-box -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 2

# 2. Remove kill switch and restore original firewall state
Unregister-ScheduledTask -TaskName 'ClashGuard' -Confirm:$false -ErrorAction SilentlyContinue
Remove-NetFirewallRule -Group 'ClashGuard' -ErrorAction SilentlyContinue
foreach ($p in $state.firewall) {
    Set-NetFirewallProfile -Name $p.Name -Enabled $p.Enabled `
        -DefaultInboundAction $p.DefaultInboundAction `
        -DefaultOutboundAction $p.DefaultOutboundAction -ErrorAction SilentlyContinue
}

# 3. Remove Clash Verge service mode if it was installed
Get-Service -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -match 'clash|verge' } |
    ForEach-Object { Stop-Service $_.Name -Force -ErrorAction SilentlyContinue }
$uninstaller = '$ClashVergeDir\resources\clash-verge-service-uninstall.exe'
if (Test-Path $uninstaller) {
    $p = Start-Process $uninstaller -ArgumentList '/S' -PassThru -ErrorAction SilentlyContinue
    if ($p) { $null = $p.WaitForExit(30000) }
}

# 4. Restore config directories
Remove-Item (Join-Path $v2rayDir 'guiConfigs') -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path $v2rayDir 'binConfigs') -Recurse -Force -ErrorAction SilentlyContinue
Copy-Item (Join-Path $PSScriptRoot 'v2rayN\guiConfigs') $v2rayDir -Recurse -Force
Copy-Item (Join-Path $PSScriptRoot 'v2rayN\binConfigs') $v2rayDir -Recurse -Force

Get-ChildItem $vergeCfg -Force -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
Get-ChildItem (Join-Path $PSScriptRoot 'clash-verge\io.github.clash-verge-rev.clash-verge-rev') -Force |
    Copy-Item -Destination $vergeCfg -Recurse -Force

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

# 7. Start v2rayN and verify port 10808 + claude.ai
$portOk = $false
for ($attempt = 1; $attempt -le 2; $attempt++) {
    Get-Process v2rayN, sing-box -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
    Start-Process (Join-Path $v2rayDir 'v2rayN.exe')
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
if ($portOk) {
    $code = & curl.exe -x http://127.0.0.1:10808 -s -o NUL -w '%{http_code}' --max-time 25 https://claude.ai
    Log "claude_http=$code"
}
Log 'restore end'
'@
$restore | Out-File (Join-Path $dest 'restore.ps1') -Encoding utf8

# Keep a copy of this backup script inside the backup
Copy-Item $PSCommandPath (Join-Path $dest 'create_backup.ps1') -Force

Write-Output "BACKUP=$dest"
