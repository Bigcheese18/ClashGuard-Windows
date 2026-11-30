# Regression test for the share-link parser and profile builder.
# Builds ClashGuard.exe, turns each case below into a profile with --make-profile,
# then validates it with Clash Verge's own core ("verge-mihomo -t") when installed.
# All links and keys here are fake (example.com / documentation IP ranges).
#   powershell -NoProfile -ExecutionPolicy Bypass -File app\test.ps1
param([switch]$NoBuild)
$ErrorActionPreference = 'Stop'
$app = $PSScriptRoot
if (-not $NoBuild) {
    & dotnet build (Join-Path $app 'ClashGuard.csproj') -c Release -nologo -v q --disable-build-servers -p:UseSharedCompilation=false
    if ($LASTEXITCODE -ne 0) { throw 'build failed' }
}
$exe = Join-Path $app 'bin\Release\net48\ClashGuard.exe'
$work = Join-Path $app 'bin\test'
if (Test-Path $work) { Remove-Item $work -Recurse -Force }
New-Item -ItemType Directory -Force $work | Out-Null

$reality = 'zHMiucPX2IoJ1sBsU26BgttCd7fV_aVOz71OD_GNvwM'
$vmess = 'eyJ2IjoiMiIsInBzIjoiVk0tV1MiLCJhZGQiOiJ2bS5leGFtcGxlLmNvbSIsInBvcnQiOiI0NDMiLCJpZCI6IjExMTExMTExLTIyMjItMzMzMy00NDQ0LTU1NTU1NTU1NTU1NSIsImFpZCI6IjAiLCJzY3kiOiJhdXRvIiwibmV0Ijoid3MiLCJ0eXBlIjoibm9uZSIsImhvc3QiOiJ2bS5leGFtcGxlLmNvbSIsInBhdGgiOiIvdiIsInRscyI6InRscyIsInNuaSI6InZtLmV4YW1wbGUuY29tIn0='
$cases = [ordered]@{
    'chain-hy2-vless-reality' = @(
        'mode=chain',
        'jump=hysteria2://p%40ss:word@hy.example.com:443/?sni=hy.example.com&obfs=salamander&obfs-password=ob#HY2%20Tokyo',
        "jump=vless://11111111-2222-3333-4444-555555555555@203.0.113.10:443?encryption=none&flow=xtls-rprx-vision&security=reality&sni=www.microsoft.com&fp=chrome&pbk=$reality&sid=ab12&type=tcp#VLESS-R",
        'residential=192.0.2.5:1080:user1:p:ss"x')
    'chain-trojan-ws-ss-noauth' = @(
        'mode=chain',
        'jump=trojan://pass@tj.example.com:443?sni=tj.example.com&type=ws&path=%2Fws&host=cdn.example.com#TJ',
        'jump=ss://YWVzLTI1Ni1nY206c2VjcmV0@198.51.100.7:8388#SS',
        'residential=192.0.2.5:1080')
    'chain-vmess-ws-tls' = @('mode=chain', "jump=vmess://$vmess", 'residential=socks5://a:b@192.0.2.5:1080')
    'direct-domain' = @('mode=direct', 'residential=socks5://u%40x:pw@res.example.com:1080')
    'same-names-get-suffix' = @(
        'mode=chain',
        'jump=hysteria2://a@one.example.com:443#Jump',
        'jump=hysteria2://b@two.example.com:443#Jump',
        'residential=192.0.2.5:1080:u:p')
}
$mustFail = [ordered]@{
    'unsupported-scheme' = @('mode=chain', 'jump=tuic://x@h.example.com:1#t', 'residential=192.0.2.5:1080:a:b')
    'bad-uuid' = @('mode=chain', 'jump=vless://nope@h.example.com:443?security=reality&pbk=x', 'residential=192.0.2.5:1080:a:b')
    'user-without-pass' = @('mode=direct', 'residential=192.0.2.5:1080:onlyuser')
    'chain-without-jump' = @('mode=chain', 'residential=192.0.2.5:1080:a:b')
}

$core = @("$env:ProgramFiles\Clash Verge\verge-mihomo.exe", "$env:LOCALAPPDATA\Programs\Clash Verge\verge-mihomo.exe", 'D:\Clash Verge\verge-mihomo.exe') |
    Where-Object { Test-Path $_ } | Select-Object -First 1
$home2 = Join-Path $work 'core-home'
New-Item -ItemType Directory -Force $home2 | Out-Null
$verge = Join-Path $env:APPDATA 'io.github.clash-verge-rev.clash-verge-rev'
foreach ($f in 'geosite.dat', 'geoip.dat', 'Country.mmdb', 'ASN.mmdb') {
    if (Test-Path (Join-Path $verge $f)) { Copy-Item (Join-Path $verge $f) $home2 }
}
if (-not $core) { Write-Host 'verge-mihomo.exe not found: profiles are generated but not validated by the core' }

function Invoke-Case([string]$name, [string[]]$lines) {
    $in = Join-Path $work "$name.txt"
    $out = Join-Path $work "$name.yaml"
    Set-Content -LiteralPath $in -Value $lines -Encoding UTF8
    # CreateProcess directly: Start-Process (ShellExecute) sometimes stalls here.
    $psi = New-Object System.Diagnostics.ProcessStartInfo($exe, ('--make-profile "' + $in + '" "' + $out + '"'))
    $psi.UseShellExecute = $false
    $p = [System.Diagnostics.Process]::Start($psi)
    if (-not $p.WaitForExit(30000)) { $p.Kill(); return @{ Code = -1; Out = $out } }
    return @{ Code = $p.ExitCode; Out = $out }
}

$fail = 0
foreach ($k in $cases.Keys) {
    $r = Invoke-Case $k $cases[$k]
    if ($r.Code -ne 0) { Write-Host "FAIL $k : make-profile exit $($r.Code) $(Get-Content ($r.Out + '.error.txt') -Raw -Encoding UTF8 -ErrorAction SilentlyContinue)"; $fail++; continue }
    $text = Get-Content $r.Out -Raw -Encoding UTF8
    if ($text -match '<[A-Z0-9_]+>') { Write-Host "FAIL $k : placeholder left"; $fail++; continue }
    if ($k -like 'chain*' -or $k -like 'same*') {
        if ($text -notmatch 'dialer-proxy: "Jump"') { Write-Host "FAIL $k : no dialer-proxy"; $fail++; continue }
    } elseif ($text -match 'dialer-proxy') { Write-Host "FAIL $k : direct has dialer-proxy"; $fail++; continue }
    if ($k -eq 'same-names-get-suffix' -and ($text -notmatch 'name: "Jump-2"' -or $text -notmatch 'name: "Jump-3"')) {
        Write-Host "FAIL $k : reserved/duplicate names not renamed"; $fail++; continue
    }
    if ($core) {
        $t = & $core -d $home2 -f $r.Out -t 2>&1 | Out-String
        if ($t -notmatch 'test is successful') { Write-Host "FAIL $k : core rejected: $(($t -split "`n" | Select-String 'level=(error|fatal)' | Select-Object -Last 1))"; $fail++; continue }
    }
    Write-Host "PASS $k"
}
foreach ($k in $mustFail.Keys) {
    $r = Invoke-Case $k $mustFail[$k]
    if ($r.Code -eq 0) { Write-Host "FAIL $k : expected an error"; $fail++ } else { Write-Host "PASS $k (rejected: $((Get-Content ($r.Out + '.error.txt') -Raw -Encoding UTF8).Trim()))" }
}
if ($fail -gt 0) { Write-Host "$fail failed"; exit 1 }
Write-Host 'all passed'
exit 0
