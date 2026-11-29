param(
    [Parameter(Mandatory = $true)][string]$ProfilePath,
    [string]$Name = 'guard',
    [string]$VergeDir = (Join-Path $env:APPDATA 'io.github.clash-verge-rev.clash-verge-rev')
)
$ErrorActionPreference = 'Stop'
function Log($m) { Write-Host $m }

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
Log 'start Clash Verge, then Settings -> Service Mode (install) -> enable TUN'
