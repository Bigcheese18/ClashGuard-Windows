#Requires -RunAsAdministrator
<#
  Sets the programs that may go out directly, around the proxy and with the real IP (the
  tray's 直连程序 card): ToDesk, Steam and the like, which stop working while the kill switch
  blocks them. -ListFile names a UTF-8 file with one full .exe path per line (empty: none).

  The list goes to C:\Program Files\ClashGuard\direct-apps.txt (admin-only, so no other
  program can add itself). While the kill switch is on, the WFP filters are put in place with
  the new list in one transaction; the watchdog keeps them that way. While it is off, the
  list is only saved and used when it is turned on again.
#>
param(
    [Parameter(Mandatory = $true)][string]$ListFile,
    [string]$ClashVergeDir = 'C:\Program Files\Clash Verge'
)
$ErrorActionPreference = 'Stop'
$guard = 'C:\Program Files\ClashGuard'
$log = Join-Path $guard 'direct-apps.log'
New-Item -ItemType Directory -Path $guard -Force | Out-Null
function Log($m) {
    $ts = Get-Date -Format 'yyyy-MM-dd HH:mm:ss'
    "$ts $m" | Out-File $log -Append -Encoding utf8
    Write-Host $m
}
function Fail($m) {
    Log "FAIL: $m"
    exit 1
}
function Find-ExeDir([string]$exe, [string[]]$candidates) {
    $n = [IO.Path]::GetFileNameWithoutExtension($exe)
    $p = Get-Process -Name $n -ErrorAction SilentlyContinue | Where-Object { $_.Path } | Select-Object -First 1
    if ($p) { return (Split-Path -Parent $p.Path) }
    foreach ($c in $candidates) { if (Test-Path -LiteralPath (Join-Path $c $exe)) { return $c } }
    return ''
}

Log 'direct programs: start'
if (-not (Test-Path -LiteralPath $ListFile)) { Fail ('list file missing: ' + $ListFile) }
$wanted = @(Get-Content -LiteralPath $ListFile -Encoding UTF8 | ForEach-Object { $_.Trim() } | Where-Object { $_ })

# Only programs: an existing .exe outside Windows' own folder (letting svchost.exe or
# powershell.exe out would let nearly everything out), and never the same one twice.
$windows = [IO.Path]::GetFullPath($env:SystemRoot).TrimEnd('\') + '\'
$list = New-Object System.Collections.Generic.List[string]
foreach ($w in $wanted) {
    try { $full = [IO.Path]::GetFullPath($w) } catch { Fail ('not a valid path: ' + $w) }
    if (-not $full.EndsWith('.exe', [StringComparison]::OrdinalIgnoreCase)) { Fail ('not a program (.exe): ' + $full) }
    if ($full.StartsWith($windows, [StringComparison]::OrdinalIgnoreCase)) { Fail ('a Windows program cannot be set to go direct: ' + $full) }
    if (-not (Test-Path -LiteralPath $full -PathType Leaf)) { Fail ('file not found: ' + $full) }
    $dup = $false
    foreach ($e in $list) { if ([string]::Equals($e, $full, [StringComparison]::OrdinalIgnoreCase)) { $dup = $true } }
    if (-not $dup) { $list.Add($full) }
}
$file = Join-Path $guard 'direct-apps.txt'
[IO.File]::WriteAllText($file, (($list | ForEach-Object { $_ + "`r`n" }) -join ''), (New-Object System.Text.UTF8Encoding($false)))
Log ('list saved: ' + $list.Count + ' program(s)')
foreach ($p in $list) { Log ('  direct ' + $p) }

if (Test-Path -LiteralPath (Join-Path $guard 'off.flag')) {
    Log 'kill switch is off: the list is used when it is turned on again'
    Log 'direct programs: OK'
    exit 0
}

$src = Join-Path $PSScriptRoot 'wfp.cs'
if (-not (Test-Path -LiteralPath $src)) { Fail ('wfp.cs missing: ' + $src) }
try { if (-not ('ClashGuardWfp.Guard' -as [type])) { Add-Type -Path $src } } catch { Fail ('cannot compile wfp.cs: ' + $_) }
$before = [ClashGuardWfp.Guard]::Read()
if (-not $before.On) {
    Log ('kill switch not in place (' + $before + '): the list is used when it is turned on')
    Log 'direct programs: OK'
    exit 0
}

try {
    # The watchdog must know the list before the filters change, or it would take them back
    # out: this version of wfp.cs and the watchdog go into the guard dir first.
    Copy-Item -LiteralPath $src -Destination (Join-Path $guard 'wfp.cs') -Force
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'killswitch_watchdog.ps1') -Destination (Join-Path $guard 'watchdog.ps1') -Force

    if (-not (Test-Path -LiteralPath (Join-Path $ClashVergeDir 'clash-verge.exe'))) {
        $d = Find-ExeDir 'clash-verge.exe' @(
            (Join-Path $env:ProgramFiles 'Clash Verge'),
            (Join-Path $env:LOCALAPPDATA 'Programs\Clash Verge'),
            'D:\Clash Verge'
        )
        if ($d) { $ClashVergeDir = $d }
    }
    # The same core programs as killswitch_install.ps1 and the watchdog.
    $paths = @(
        'C:\ProgramData\clash-verge-service\cores\verge-mihomo.exe',
        'C:\ProgramData\clash-verge-service\cores\verge-mihomo-alpha.exe',
        'C:\ProgramData\clash-verge-service\bin\clash-verge-service.exe',
        (Join-Path $ClashVergeDir 'verge-mihomo.exe'),
        (Join-Path $ClashVergeDir 'verge-mihomo-alpha.exe'),
        (Join-Path $ClashVergeDir 'resources\clash-verge-service.exe'),
        (Join-Path $ClashVergeDir 'clash-verge.exe')
    )
    $plan = [ClashGuardWfp.Guard]::MakePlan([string[]]$paths, 'Meta', [string[]]$list.ToArray())
    if ($plan.CorePaths.Count -eq 0) { throw 'no Clash core program found to permit' }
    Log ('plan: ' + $plan)

    # One transaction: the old filters stay until the new ones are all in.
    [ClashGuardWfp.Guard]::Apply($plan)
    $diff = [ClashGuardWfp.Guard]::Verify($plan)
    if ($diff) { throw ('filters not as planned: ' + $diff) }
    Log ('WFP filters in place: ' + [ClashGuardWfp.Guard]::Read())

    # Everything else is still blocked around the TUN.
    $b = [ClashGuardWfp.Guard]::ProbeBypass(5000)
    Log ('bypass probe: ' + $b)
    if (-not $b.StartsWith('blocked')) { throw ('a connection around the TUN was not blocked: ' + $b) }
    Log 'direct programs: OK'
} catch {
    Log ('FAIL: ' + $_)
    Log ('now: ' + [ClashGuardWfp.Guard]::Read())
    exit 1
}
exit 0
