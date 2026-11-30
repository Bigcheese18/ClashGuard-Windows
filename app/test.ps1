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

# Node manager ("管理节点", --edit-profile): edits applied to the profiles generated
# above and to testdata\cn-profile.yaml (Chinese group names, unquoted, like an
# AI deploy). Each case checks the masked summary and, when available, the core.
function Invoke-Edit([string]$name, [string]$in, [string[]]$ops) {
    $opsFile = Join-Path $work "$name.ops"
    $out = Join-Path $work "$name.yaml"
    Set-Content -LiteralPath $opsFile -Value $ops -Encoding UTF8
    $psi = New-Object System.Diagnostics.ProcessStartInfo($exe, ('--edit-profile "' + $opsFile + '" "' + $in + '" "' + $out + '"'))
    $psi.UseShellExecute = $false
    $p = [System.Diagnostics.Process]::Start($psi)
    if (-not $p.WaitForExit(30000)) { $p.Kill(); return @{ Code = -1; Out = $out } }
    return @{ Code = $p.ExitCode; Out = $out }
}
$chainYaml = Join-Path $work 'chain-hy2-vless-reality.yaml'
$directYaml = Join-Path $work 'direct-domain.yaml'
$cnYaml = Join-Path $app 'testdata\cn-profile.yaml'
# A chain profile where one of the user's own rules targets the jump group: switching to direct must refuse.
$customYaml = Join-Path $work 'chain-custom-rule.yaml'
if (Test-Path $chainYaml) {
    [IO.File]::WriteAllText($customYaml, ((Get-Content $chainYaml -Raw -Encoding UTF8) -replace "(?m)^rules:\n", "rules:`n  - DOMAIN-SUFFIX,example.org,Jump`n"), (New-Object Text.UTF8Encoding($false)))
}
$edits = [ordered]@{
    'edit-add-jump-and-routes' = @($chainYaml,
        @('add-jump=trojan://pass@tj.example.com:443?sni=tj.example.com#TJ', 'add-route=198.51.100.20', 'add-route=res2.example.com', 'add-route=203.0.113.9:1080:a:b'),
        @('jumps=HY2 Tokyo\(hysteria2\),VLESS-R\(vless\),TJ\(trojan\),Dead\(dead\)$', 'routes=192\.x\.x\.5\(exit\),198\.x\.x\.20,\*\.example\.com,203\.x\.x\.9$'))
    'edit-duplicate-name-gets-suffix' = @($chainYaml, @('add-jump=hysteria2://x@other.example.com:443#VLESS-R'), @('jumps=.*,VLESS-R-2\(hysteria2\),Dead\(dead\)$'))
    'edit-remove-jump' = @($chainYaml, @('remove-jump=VLESS-R'), @('jumps=HY2 Tokyo\(hysteria2\),Dead\(dead\)$'))
    'edit-exit-keeps-old-route' = @($chainYaml, @('exit=203.0.113.50:2080:u2:p2'), @('mode=chain', 'exit=203\.x\.x\.50:2080 user=set', 'routes=192\.x\.x\.5,203\.x\.x\.50\(exit\)$'))
    'edit-direct' = @($directYaml, @('add-route=198.51.100.30', 'exit=198.51.100.31:1080'), @('mode=direct', 'user=none', 'routes=\*\.example\.com,198\.x\.x\.30,198\.x\.x\.31\(exit\)$'))
    'edit-cn-profile' = @($cnYaml,
        @('add-jump=ss://YWVzLTI1Ni1nY206c2VjcmV0@198.51.100.7:8388#SS-new', 'add-route=198.51.100.88', 'exit=203.0.113.60:9000:x:y', 'remove-jump=Gold'),
        @('mode=chain', 'jumps=[^,]+\(vless\),SS-new\(ss\),[^,]+\(dead\)$', 'routes=192\.x\.x\.77,198\.x\.x\.88,203\.x\.x\.60\(exit\)$'))
    # Switching modes keeps the exit and every residential route, and matches the other template's layout.
    'edit-chain-to-direct' = @($chainYaml, @('add-route=198.51.100.20', 'to-direct=1'),
        @('mode=direct', 'jumpGroup=$', 'jumps=$', 'routes=192\.x\.x\.5\(exit\),198\.x\.x\.20$', 'proxies=ResidentialSOCKS5$', 'groups=Overseas$'))
    'edit-direct-to-chain' = @($directYaml, @('add-route=198.51.100.30', 'to-chain=hysteria2://a@hy.example.com:443#HY2 | trojan://p@tj.example.com:443#TJ'),
        @('mode=chain', 'jumpGroup=Jump$', 'jumps=HY2\(hysteria2\),TJ\(trojan\),Dead\(dead\)$', 'routes=\*\.example\.com\(exit\),198\.x\.x\.30$',
          'proxies=HY2,TJ,ResidentialSOCKS5,Dead$', 'groups=Jump,Overseas$'))
    'edit-cn-to-direct-and-back' = @($cnYaml, @('to-direct=1', 'to-chain=ss://YWVzLTI1Ni1nY206c2VjcmV0@198.51.100.7:8388#SS-new', 'add-jump=hysteria2://x@hy2.example.com:443#H2'),
        @('mode=chain', 'jumpGroup=\u8DF3\u677F$', 'jumps=SS-new\(ss\),H2\(hysteria2\),\u6B7B\u8282\u70B9\(dead\)$', 'routes=192\.x\.x\.77\(exit\)$', 'groups=\u8DF3\u677F,\u6D77\u5916\u51FA\u53E3$'))
}
$editMustFail = [ordered]@{
    'edit-last-jump' = @($chainYaml, @('remove-jump=VLESS-R', 'remove-jump=HY2 Tokyo'))
    'edit-dead-node' = @($chainYaml, @('remove-jump=Dead'))
    'edit-exit-route' = @($chainYaml, @('remove-route=192.0.2.5'))
    'edit-lan-route' = @($chainYaml, @('add-route=192.168.1.5'))
    'edit-same-server' = @($chainYaml, @('add-jump=hysteria2://other@hy.example.com:443#Again'))
    'edit-direct-jump' = @($directYaml, @('add-jump=hysteria2://x@h.example.com:443#H'))
    'edit-direct-to-direct' = @($directYaml, @('to-direct=1'))
    'edit-chain-to-chain' = @($chainYaml, @('to-chain=hysteria2://x@h.example.com:443#H'))
    'edit-to-direct-custom-rule' = @($customYaml, @('to-direct=1'))
}
foreach ($k in $edits.Keys) {
    $c = $edits[$k]
    $r = Invoke-Edit $k $c[0] $c[1]
    if ($r.Code -ne 0) { Write-Host "FAIL $k : edit exit $($r.Code) $(Get-Content ($r.Out + '.error.txt') -Raw -Encoding UTF8 -ErrorAction SilentlyContinue)"; $fail++; continue }
    $sum = Get-Content ($r.Out + '.summary.txt') -Encoding UTF8
    $miss = @($c[2] | Where-Object { -not ($sum -match $_) })
    if ($miss.Count -gt 0) { Write-Host "FAIL $k : summary does not match $($miss -join ' | ')"; Write-Host ($sum -join "`n"); $fail++; continue }
    if ($core) {
        $t = & $core -d $home2 -f $r.Out -t 2>&1 | Out-String
        if ($t -notmatch 'test is successful') { Write-Host "FAIL $k : core rejected: $(($t -split "`n" | Select-String 'level=(error|fatal)' | Select-Object -Last 1))"; $fail++; continue }
    }
    Write-Host "PASS $k"
}
$r = Invoke-Edit 'edit-noop' $cnYaml @('check')
if ($r.Code -ne 0 -or [Convert]::ToBase64String([IO.File]::ReadAllBytes($r.Out)) -ne [Convert]::ToBase64String([IO.File]::ReadAllBytes($cnYaml))) {
    Write-Host 'FAIL edit-noop : output differs from input without any edit'; $fail++
} else { Write-Host 'PASS edit-noop (byte-identical)' }
foreach ($k in $editMustFail.Keys) {
    $c = $editMustFail[$k]
    $r = Invoke-Edit $k $c[0] $c[1]
    if ($r.Code -eq 0) { Write-Host "FAIL $k : expected an error"; $fail++ } else { Write-Host "PASS $k (rejected: $((Get-Content ($r.Out + '.error.txt') -Raw -Encoding UTF8).Trim()))" }
}

if ($fail -gt 0) { Write-Host "$fail failed"; exit 1 }
Write-Host 'all passed'
exit 0
