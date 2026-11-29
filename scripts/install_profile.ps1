param(
    [Parameter(Mandatory = $true)][string]$ProfilePath,
    [string]$Name = 'guard',
    [string]$ClashVergeDir = 'C:\Program Files\Clash Verge',
    [string]$VergeDir = (Join-Path $env:APPDATA 'io.github.clash-verge-rev.clash-verge-rev')
)
$ErrorActionPreference = 'Stop'
function Log($m) { Write-Host $m }
function Set-YamlBool([string]$text, [string]$key, [string]$value) {
    if ($text -match ('(?m)^' + [regex]::Escape($key) + ':')) {
        return ($text -replace ('(?m)^' + [regex]::Escape($key) + ':.*$'), ($key + ': ' + $value))
    }
    return ($text.TrimEnd() + "`n" + $key + ': ' + $value + "`n")
}
function Find-ExeDir([string]$exe, [string[]]$candidates) {
    $n = [IO.Path]::GetFileNameWithoutExtension($exe)
    $p = Get-Process -Name $n -ErrorAction SilentlyContinue | Where-Object { $_.Path } | Select-Object -First 1
    if ($p) { return (Split-Path -Parent $p.Path) }
    foreach ($c in $candidates) { if (Test-Path -LiteralPath (Join-Path $c $exe)) { return $c } }
    return ''
}

if (-not (Test-Path -LiteralPath $ProfilePath)) { throw "profile not found: $ProfilePath" }
$text = Get-Content -LiteralPath $ProfilePath -Raw -Encoding UTF8
if ($text -match '<[A-Z0-9_]+>' -or $text -match '<\.\.\.>') {
    throw 'profile still contains <...> placeholders; fill in every value first'
}
$defaultDir = Join-Path $env:APPDATA 'io.github.clash-verge-rev.clash-verge-rev'
if ($VergeDir -eq $defaultDir -and (Get-Process clash-verge -ErrorAction SilentlyContinue)) {
    throw 'Clash Verge is running; close it completely and run this again'
}

$profilesDir = Join-Path $VergeDir 'profiles'
New-Item -ItemType Directory -Path $profilesDir -Force | Out-Null
$stamp = (Get-Date -Format 'yyyyMMdd-HHmmss')
$dest = Join-Path $profilesDir ($Name + '.yaml')
if (Test-Path -LiteralPath $dest) {
    Copy-Item -LiteralPath $dest -Destination ($dest + '.bak-' + $stamp) -Force
}
Copy-Item -LiteralPath $ProfilePath -Destination $dest -Force
Log ('profile copied to ' + $dest)

$py = Join-Path $VergeDir 'profiles.yaml'
if (Test-Path -LiteralPath $py) {
    Copy-Item -LiteralPath $py -Destination ($py + '.bak-' + $stamp) -Force
}
$epoch = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
$block = @(
    ('- uid: ' + $Name),
    '  type: local',
    ('  name: ' + $Name),
    ('  file: ' + $Name + '.yaml'),
    ('  updated: ' + $epoch)
) -join "`n"

if (Test-Path -LiteralPath $py) {
    $t = Get-Content -LiteralPath $py -Raw -Encoding UTF8
    if ($t -match '(?m)^current:') {
        $t = $t -replace '(?m)^current:.*$', ('current: ' + $Name)
    } else {
        $t = ('current: ' + $Name + "`n") + $t
    }
    if ($t -notmatch ('(?m)^\s*-\s*uid:\s*' + [regex]::Escape($Name) + '\s*$')) {
        if ($t -match '(?m)^items:\s*$') {
            $t = $t -replace '(?m)^items:\s*$', ("items:`n" + $block)
        } else {
            $t = $t.TrimEnd() + "`nitems:`n" + $block + "`n"
        }
    }
    [IO.File]::WriteAllText($py, $t, (New-Object Text.UTF8Encoding($false)))
} else {
    $t = ('current: ' + $Name + "`nitems:`n" + $block + "`n")
    [IO.File]::WriteAllText($py, $t, (New-Object Text.UTF8Encoding($false)))
}
Log ('profiles.yaml updated; current=' + $Name)

# Make the app start with TUN on and auto-launch, and keep its DNS override off.
$vy = Join-Path $VergeDir 'verge.yaml'
if (Test-Path -LiteralPath $vy) {
    $vt = Get-Content -LiteralPath $vy -Raw -Encoding UTF8
    $vt = Set-YamlBool $vt 'enable_tun_mode' 'true'
    $vt = Set-YamlBool $vt 'enable_auto_launch' 'true'
    $vt = Set-YamlBool $vt 'enable_dns_settings' 'false'
    [IO.File]::WriteAllText($vy, $vt, (New-Object Text.UTF8Encoding($false)))
    Log 'verge.yaml: tun on, auto-launch on, DNS override off'
}

if (-not (Test-Path -LiteralPath (Join-Path $ClashVergeDir 'clash-verge.exe'))) {
    $d = Find-ExeDir 'clash-verge.exe' @(
        (Join-Path $env:ProgramFiles 'Clash Verge'),
        (Join-Path $env:LOCALAPPDATA 'Programs\Clash Verge'),
        'D:\Clash Verge'
    )
    if ($d) { $ClashVergeDir = $d }
}
$exe = Join-Path $ClashVergeDir 'clash-verge.exe'
if (Test-Path -LiteralPath $exe) {
    Set-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'Clash Verge' -Value ('"' + $exe + '"')
    Log 'auto-launch Run key set'
}

Log 'start Clash Verge, then Settings -> Service Mode (install) -> enable TUN'
