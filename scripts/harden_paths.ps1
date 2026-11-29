#Requires -RunAsAdministrator
param(
    [string]$ClashVergeDir = 'C:\Program Files\Clash Verge',
    [string]$V2rayNDir = 'C:\Program Files\v2rayN',
    [string]$BackupRoot = (Join-Path $env:USERPROFILE 'clash-guard-backup\latest')
)
$ErrorActionPreference = 'Continue'
$log = Join-Path $PSScriptRoot 'harden_paths.log'
function Log($m) {
    $ts = Get-Date -Format 'yyyy-MM-dd HH:mm:ss'
    "$ts $m" | Out-File $log -Append -Encoding utf8
    Write-Host $m
}

Log 'harden_paths start (non-interactive)'
$user = "$env:USERDOMAIN\$env:USERNAME"
$targets = @($ClashVergeDir, $V2rayNDir)

foreach ($t in $targets) {
    if (-not (Test-Path -LiteralPath $t)) { Log "MISSING: $t"; continue }
    Log "target: $t"

    # 1) Grant access FIRST, so a later failure can never lock the user out.
    $out = & cmd.exe /c "icacls `"$t`" /grant `"BUILTIN\Users:(OI)(CI)RX`" `"BUILTIN\Administrators:(OI)(CI)F`" `"NT AUTHORITY\SYSTEM:(OI)(CI)F`" /C" 2>&1
    $out | ForEach-Object { Log "  $_" }
    Log "  grant_exit=$LASTEXITCODE"

    # 2) Remove inherited ACEs; the explicit grant above remains.
    $out = & cmd.exe /c "icacls `"$t`" /inheritance:r" 2>&1
    $out | ForEach-Object { Log "  $_" }
    Log "  inheritance_exit=$LASTEXITCODE"

    # 3) Remove the excess ACEs (non-interactive; /C keeps going on per-file errors).
    $out = & cmd.exe /c "icacls `"$t`" /remove:g `"Authenticated Users`" `"$user`" /T /C" 2>&1
    $out | ForEach-Object { Log "  $_" }
    Log "  remove_exit=$LASTEXITCODE"

    # 4) Verify the user still has RX.
    $acl = Get-Acl -LiteralPath $t
    $hasUsers = $acl.Access | Where-Object {
        $_.IdentityReference -match 'BUILTIN\\Users' -and
        ([string]$_.FileSystemRights) -match 'ReadAndExecute'
    }
    if (-not $hasUsers) { Log "FAIL: $t missing Users RX"; exit 1 }
    Log "  ACL OK: $t"
}

# v2rayN needs user-writable config/log dirs, but not the exe/bin dirs.
foreach ($sub in 'guiConfigs', 'binConfigs', 'guiLogs', 'guiTemps') {
    $p = Join-Path $V2rayNDir $sub
    if (Test-Path -LiteralPath $p) {
        $out = & cmd.exe /c "icacls `"$p`" /grant `"${user}:(OI)(CI)M`" /T /C" 2>&1
        $out | ForEach-Object { Log "  $_" }
        Log "  user-modify $p exit=$LASTEXITCODE"
    }
}

# Admin-only guard dir + restore copy.
$guard = 'C:\Program Files\ClashGuard'
New-Item -ItemType Directory -Path $guard -Force | Out-Null
$out = & cmd.exe /c "icacls `"$guard`" /inheritance:r /grant `"BUILTIN\Administrators:(OI)(CI)F`" `"NT AUTHORITY\SYSTEM:(OI)(CI)F`" `"BUILTIN\Users:(OI)(CI)RX`" /C" 2>&1
$out | ForEach-Object { Log "  $_" }
Log "  guard_acl_exit=$LASTEXITCODE"

# The backup lives in a user-writable folder: only copy restore.ps1 after the
# SHA256 recorded at backup time matches, otherwise a user-level process could
# plant code that later runs elevated.
$src = Join-Path $BackupRoot 'restore.ps1'
$stateFile = Join-Path $BackupRoot 'state.json'
if (-not (Test-Path -LiteralPath $src)) { Log 'FAIL: restore source missing'; exit 1 }
if (-not (Test-Path -LiteralPath $stateFile)) { Log 'FAIL: state.json missing'; exit 1 }
$state = $null
try { $state = Get-Content -LiteralPath $stateFile -Raw -Encoding UTF8 | ConvertFrom-Json } catch { $state = $null }
if (-not $state -or -not $state.restoreSha256) { Log 'FAIL: state.json has no restoreSha256'; exit 1 }
$actual = (Get-FileHash -LiteralPath $src -Algorithm SHA256).Hash
if ($actual -ne $state.restoreSha256) {
    Log ("FAIL: restore.ps1 hash mismatch (expected " + $state.restoreSha256 + ", got " + $actual + ")")
    exit 1
}
$dst = Join-Path $guard 'restore.ps1'
Copy-Item -LiteralPath $src -Destination $dst -Force
Log "copied restore to $dst (sha256 verified)"

# Guard dir must be owned by Administrators/SYSTEM and grant no user write.
$gacl = Get-Acl -LiteralPath $guard
if ($gacl.Owner -notmatch 'BUILTIN\\Administrators|NT AUTHORITY\\SYSTEM') { Log ("FAIL: guard owner is " + $gacl.Owner); exit 1 }
$userWrite = @($gacl.Access | Where-Object {
    ([string]$_.FileSystemRights -match 'Write|Modify|FullControl') -and
    ($_.IdentityReference -match 'BUILTIN\\Users|Authenticated Users|' + [regex]::Escape($user))
})
if ($userWrite.Count -gt 0) {
    Log ("FAIL: guard grants user write to " + (($userWrite | ForEach-Object { $_.IdentityReference }) -join ','))
    exit 1
}
Log 'guard ACL verified (no user write)'

foreach ($f in @(
    (Join-Path $ClashVergeDir 'clash-verge.exe'),
    (Join-Path $ClashVergeDir 'verge-mihomo.exe'),
    (Join-Path $ClashVergeDir 'resources\clash-verge-service-install.exe'),
    (Join-Path $V2rayNDir 'v2rayN.exe'),
    $dst
)) {
    if (-not (Test-Path -LiteralPath $f)) { Log "FAIL: missing $f"; exit 1 }
    Log "exists: $f"
}

Log 'harden_paths OK'
exit 0
