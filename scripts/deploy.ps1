#Requires -RunAsAdministrator
<#
.SYNOPSIS
  ClashGuard one-shot deploy: preflight -> backup -> kill switch -> acceptance.

.DESCRIPTION
  Requires Clash Verge Rev already installed, service mode installed, TUN on,
  and a local profile with your nodes/residential filled in.

  Run from the repo root (-Mode chain|direct|jump is the connection mode the user chose):
    powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\deploy.ps1 -Mode chain
#>
param(
    # The connection mode the user chose: chain (jump -> residential), direct
    # (residential only) or jump (jump only, no residential yet). Passed to
    # acceptance test 2; auto accepts any.
    [ValidateSet('auto', 'chain', 'direct', 'jump')][string]$Mode = 'auto',
    [string]$V2rayNDir = 'C:\Program Files\v2rayN',
    [string]$ClashVergeDir = 'C:\Program Files\Clash Verge',
    # The signed-in user's AppData\Roaming (the tray passes it: an elevated run may see an
    # administrator's): Firefox profiles are found there.
    [string]$UserAppData = $env:APPDATA,
    # The signed-in user's SID (the tray passes it, for the same reason): that user keeps write
    # access to the program folder (harden_appdir.ps1). Default: the account running this.
    [string]$UserSid = '',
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

Log 'ClashGuard deploy start'
Log ('repo=' + $root)
Log ('backup=' + $BackupDir)
Log ('v2rayN=' + $V2rayNDir + ' clashVerge=' + $ClashVergeDir)

# 0a. The program folder: this script and the kill switch's scripts (copied from here to run as
#     SYSTEM) come from it, so only administrators, SYSTEM and the user may change it. Leaves
#     anything but a ClashGuard release folder alone (the repo itself, for one).
$harden = Join-Path $root 'harden_appdir.ps1'
if (Test-Path -LiteralPath $harden) {
    & $harden -Dir (Split-Path -Parent $root) -UserSid $UserSid -LogFile $log
    $hc = $LASTEXITCODE
    if ($hc -eq 1) { Log 'WARN: program folder permissions not changed (see the lines above); protection continues' }
    elseif ($hc -eq 2) { Log 'program folder left as it is (not a ClashGuard release folder)' }
} else {
    Log 'WARN: harden_appdir.ps1 missing; program folder permissions not checked'
}

# 0. cutover: make Clash Verge the only active client. If TUN is down or the
#    restored config.yaml would override the profile (IPv6/mips/no strict-route),
#    run the full cutover so Clash Verge is restarted with hardened settings.
$cutover = Join-Path $root 'cutover.ps1'
$cfgPath = Join-Path $env:APPDATA 'io.github.clash-verge-rev.clash-verge-rev\config.yaml'
$cfgBad = $true
if (Test-Path -LiteralPath $cfgPath) {
    $ct = Get-Content -LiteralPath $cfgPath -Raw -Encoding UTF8
    $cfgBad = ($ct -match '(?m)^ipv6:\s*true') -or ($ct -match '(?m)^\s*stack:\s*mips') -or ($ct -match '(?m)^\s*strict-route:\s*false')
}
$vyPath = Join-Path $env:APPDATA 'io.github.clash-verge-rev.clash-verge-rev\verge.yaml'
if (Test-Path -LiteralPath $vyPath) {
    $vy = Get-Content -LiteralPath $vyPath -Raw -Encoding UTF8
    if ($vy -match 'enable_auto_launch:\s*false' -or $vy -match 'enable_dns_settings:\s*true' -or $vy -notmatch 'enable_tun_mode:\s*true') { $cfgBad = $true }
}
$tunNow = Get-NetAdapter -Name 'Meta' -ErrorAction SilentlyContinue
$guardActive = @(Get-ScheduledTask -ErrorAction SilentlyContinue | Where-Object { $_.TaskName -match '^ClashGuard' }).Count -gt 0
$needCutover = ((-not $tunNow) -or ($tunNow.Status -ne 'Up') -or $cfgBad) -and (-not $guardActive)
if ($needCutover -and (Test-Path -LiteralPath $cutover)) {
    Log 'cutover: start Clash Verge with hardened config'
    & $cutover -V2rayNDir $V2rayNDir -ClashVergeDir $ClashVergeDir
    if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) { Fail 'cutover failed; see C:\Program Files\ClashGuard\cutover.log' }
    Log 'cutover done'
} else {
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
}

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
    # Remember the FIRST backup (the real pre-change state) for restore.ps1.
    # Never overwrite it: a re-deploy backs up an already-guarded machine.
    $guardDir = 'C:\Program Files\ClashGuard'
    $pointer = Join-Path $guardDir 'backup-path.txt'
    New-Item -ItemType Directory -Path $guardDir -Force | Out-Null
    if (-not (Test-Path -LiteralPath $pointer)) {
        Set-Content -LiteralPath $pointer -Value $BackupDir -Encoding UTF8
        Log ('restore backup recorded: ' + $pointer)
    } else {
        Log ('restore backup kept: ' + (Get-Content -LiteralPath $pointer -Raw).Trim())
    }
} else {
    Log 'WARN: create_clash_guard_backup.ps1 missing; skipping backup'
}

# 2b. Browser WebRTC: Chrome and Edge never send UDP outside the proxy, Firefox uses relay
#     servers only (the backup above already recorded the previous policies). Takes effect
#     after each browser restarts.
$browsers = Join-Path $root 'browsers.ps1'
if (Test-Path -LiteralPath $browsers) {
    . $browsers
    foreach ($line in (Set-BrowserWebRtc $UserAppData)) { Log $line }
} else {
    Log 'WARN: browsers.ps1 missing; browser WebRTC settings not changed'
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

# 3b. Desktop shortcut "ClashGuard <restore network>" that runs off.ps1 as admin.
#     Explorer starts it, so it works even if the tray app is gone or boxed in by
#     antivirus. The name is built from char codes: this file is not UTF-8 BOM.
#     WScript.Shell saves through the system's non-Unicode code page, which may have no Chinese
#     characters (it then saves "ClashGuard ????.lnk" and fails). So it saves under an ASCII
#     path in the guard dir, and a copy (which takes the Desktop's permissions) gets the name.
try {
    $desk = [Environment]::GetFolderPath('Desktop')
    $lnk = Join-Path $desk ('ClashGuard ' + (-join [char[]](0x6062, 0x590D, 0x7F51, 0x7EDC)) + '.lnk')
    $tmp = 'C:\Program Files\ClashGuard\restore-network.tmp.lnk'
    $ws = New-Object -ComObject WScript.Shell
    $sc = $ws.CreateShortcut($tmp)
    $sc.TargetPath = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $sc.Arguments = '-NoProfile -ExecutionPolicy Bypass -NoExit -File "C:\Program Files\ClashGuard\off.ps1"'
    $sc.WorkingDirectory = 'C:\Program Files\ClashGuard'
    $sc.Description = 'ClashGuard: turn the kill switch off and restore the network'
    $sc.Save()
    # Byte 0x15 bit 0x20 = SLDF_RUNAS_USER (Run as administrator).
    $bytes = [IO.File]::ReadAllBytes($tmp)
    $bytes[0x15] = $bytes[0x15] -bor 0x20
    [IO.File]::WriteAllBytes($lnk, $bytes)
    Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue
    Log ('emergency shortcut: ' + $lnk)
} catch {
    Log ('WARN: emergency shortcut not created: ' + $_)
}

# 4. acceptance
$acceptance = Join-Path $root 'acceptance.ps1'
$acc = 0
if (Test-Path -LiteralPath $acceptance) {
    Log 'running acceptance 1-8, 12'
    & $acceptance -Mode $Mode -ClashVergeDir $ClashVergeDir
    $acc = $LASTEXITCODE
    Log ('acceptance exit=' + $acc + ' (0=all pass; 1=some fail; skipped 9-11 are not failures; see acceptance.log)')
} else {
    Log 'WARN: acceptance.ps1 missing'
}

Log 'ClashGuard deploy done'
Log 'off:    C:\Program Files\ClashGuard\off.ps1'
Log 'restore:C:\Program Files\ClashGuard\restore.ps1'
if ($acc -ne 0) { exit $acc }
exit 0
