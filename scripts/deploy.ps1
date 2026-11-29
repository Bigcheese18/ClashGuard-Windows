#Requires -RunAsAdministrator
<#
.SYNOPSIS
  ClashGuard one-shot deploy: preflight -> backup -> kill switch -> acceptance.

.DESCRIPTION
  Requires Clash Verge Rev already installed, service mode installed, TUN on,
  and a local profile with your nodes/residential filled in.

  Run from the repo root:
    powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\deploy.ps1
#>
param(
    [string]$V2rayNDir = 'C:\Program Files\v2rayN',
    [string]$ClashVergeDir = 'C:\Program Files\Clash Verge',
    [string]$BackupDir = (Join-Path $env:USERPROFILE ('clash-guard-backup\deploy-' + (Get-Date -Format 'yyyyMMdd-HHmmss')))
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$log = Join-Path $BackupDir 'deploy.log'
New-Item -ItemType Directory -Path $BackupDir -Force | Out-Null

function Log($m) {
    $line = '[' + (Get-Date -Format 'HH:mm:ss') + '] ' + $m
    $line | Out-File $log -Append -Encoding utf8
    Write-Host $line
}
function Fail($m) {
    Log ('FAIL: ' + $m)
    exit 1
}

Log 'ClashGuard deploy start'
Log ('repo=' + $root)
Log ('backup=' + $BackupDir)

# 0. cutover: make Clash Verge the only active client.
Log 'cutover: stop v2rayN/sing-box, clear system proxy, disable singbox_tun'
Get-Process v2rayN, sing-box -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
$is = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings'
Set-ItemProperty $is -Name ProxyEnable -Value 0
Set-ItemProperty $is -Name ProxyServer -Value ''
Set-ItemProperty $is -Name AutoConfigURL -Value ''
netsh winhttp reset proxy | Out-Null
Get-NetAdapter -Name 'singbox_tun' -ErrorAction SilentlyContinue | Disable-NetAdapter -Confirm:$false -ErrorAction SilentlyContinue
Start-Sleep -Seconds 2
Log 'cutover done'

# 1. preflight
$tun = Get-NetAdapter -Name 'Meta' -ErrorAction SilentlyContinue
if (-not $tun -or $tun.Status -ne 'Up') { Fail 'Meta TUN not Up. Open Clash Verge, enable TUN, then rerun.' }
$svc = Get-Service clash_verge_service -ErrorAction SilentlyContinue
if (-not $svc -or $svc.Status -ne 'Running') { Fail 'clash_verge_service not Running. Install service mode first.' }
$listen = Get-NetTCPConnection -LocalPort 7897 -State Listen -ErrorAction SilentlyContinue
if (-not $listen) { Fail '7897 not listening.' }
$code = & "$env:SystemRoot\System32\curl.exe" --noproxy '*' -s -o NUL -w '%{http_code}' --max-time 20 https://www.google.com/generate_204
if ($code -notmatch '^(204|200)$') { Fail "TUN egress test failed $code" }
Log 'preflight OK'

# 2. backup
$backup = Join-Path $root 'create_clash_guard_backup.ps1'
if (Test-Path -LiteralPath $backup) {
    Log 'running backup'
    & $backup -V2rayNDir $V2rayNDir -ClashVergeDir $ClashVergeDir -BackupRoot $BackupDir
    if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) { Fail 'backup failed' }
    Log 'backup done'
} else {
    Log 'WARN: create_clash_guard_backup.ps1 missing; skipping backup'
}

# 3. kill switch
$install = Join-Path $root 'killswitch_install.ps1'
if (-not (Test-Path -LiteralPath $install)) { Fail 'killswitch_install.ps1 missing' }
Log 'running kill switch install'
& $install -ClashVergeDir $ClashVergeDir
if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) {
    Fail 'kill switch install failed; see C:\Program Files\ClashGuard\killswitch-install.log'
}
Log 'kill switch installed'

# 4. acceptance
$acceptance = Join-Path $root 'acceptance.ps1'
$acc = 0
if (Test-Path -LiteralPath $acceptance) {
    Log 'running acceptance 1-8'
    & $acceptance -ClashVergeDir $ClashVergeDir
    $acc = $LASTEXITCODE
    Log ('acceptance exit=' + $acc + ' (0=all pass; 1=some fail/skip; see acceptance.log)')
} else {
    Log 'WARN: acceptance.ps1 missing'
}

Log 'ClashGuard deploy done'
Log 'off:    C:\Program Files\ClashGuard\off.ps1'
Log 'restore:C:\Program Files\ClashGuard\restore.ps1'
if ($acc -ne 0) { exit $acc }
exit 0
