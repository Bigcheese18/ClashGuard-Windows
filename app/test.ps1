# Regression test for the share-link parser and profile builder.
# Builds ClashGuard.exe, turns each case below into a profile with --make-profile,
# then validates it with Clash Verge's own core ("verge-mihomo -t") when installed.
# All links and keys here are fake (example.com / documentation IP ranges).
#   powershell -NoProfile -ExecutionPolicy Bypass -File app\test.ps1
#   ... -Core <mihomo.exe>   validate with this core instead of the installed Clash Verge one
#                            (CI); the run fails if it is missing. Missing geodata is downloaded by the core.
param([switch]$NoBuild, [string]$Core)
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
    # v2rayN share links: Base64 user:pass with a remark, and the whole user:pass@host:port in Base64.
    'direct-socks-share-link' = @('mode=direct', 'residential=socks://dXNlcjE6cEBzcw==@192.0.2.5:1080#Res%20A')
    'direct-socks-share-link-b64' = @('mode=direct', 'residential=socks://dTI6cHdAMTkyLjAuMi42OjEwODE=#Res')
    # 只用跳板: no residential yet; Overseas holds the Jump group.
    'jump-only' = @(
        'mode=jump',
        'jump=hysteria2://p%40ss:word@hy.example.com:443/?sni=hy.example.com&obfs=salamander&obfs-password=ob#HY2%20Tokyo',
        "jump=vless://11111111-2222-3333-4444-555555555555@203.0.113.10:443?encryption=none&flow=xtls-rprx-vision&security=reality&sni=www.microsoft.com&fp=chrome&pbk=$reality&sid=ab12&type=tcp#VLESS-R")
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
    'jump-without-jump' = @('mode=jump')
    'jump-with-residential' = @('mode=jump', 'jump=hysteria2://a@one.example.com:443#H', 'residential=192.0.2.5:1080:a:b')
    'direct-without-residential' = @('mode=direct')
}

if ($Core) {
    if (-not (Test-Path -LiteralPath $Core)) { throw "core not found: $Core" }
    $core = $Core
} else {
    $core = @("$env:ProgramFiles\Clash Verge\verge-mihomo.exe", "$env:LOCALAPPDATA\Programs\Clash Verge\verge-mihomo.exe", 'D:\Clash Verge\verge-mihomo.exe') |
        Where-Object { Test-Path $_ } | Select-Object -First 1
}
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
    if ($k -eq 'jump-only' -and ($text -match 'ResidentialSOCKS5' -or
        $text -notmatch '(?m)^  - name: "Overseas"\r?\n    type: select\r?\n    proxies:\r?\n      - "Jump"\r?\n(?!      - )' -or
        $text -match 'IP-CIDR,[^,]+/32,Jump' -or $text -notmatch '\(jump-only\)')) {
        Write-Host "FAIL $k : residential left, or Overseas is not just the Jump group"; $fail++; continue
    }
    if ($k -eq 'direct-socks-share-link' -and ($text -notmatch 'username: "user1"' -or $text -notmatch 'password: "p@ss"' -or $text -notmatch 'port: 1080')) {
        Write-Host "FAIL $k : the Base64 user:pass or the port behind the remark was not read"; $fail++; continue
    }
    if ($k -eq 'direct-socks-share-link-b64' -and ($text -notmatch 'username: "u2"' -or $text -notmatch 'server: "192\.0\.2\.6"' -or $text -notmatch 'port: 1081')) {
        Write-Host "FAIL $k : the Base64 link was not read"; $fail++; continue
    }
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
# A chain profile whose exit group picks a residential by itself (url-test): adding a second exit must refuse.
$urlTestYaml = Join-Path $work 'chain-urltest-exit.yaml'
if (Test-Path $chainYaml) {
    $t = (Get-Content $chainYaml -Raw -Encoding UTF8) -replace '(name: "?Overseas"?\r?\n\s+type: )select', '$1url-test'
    if ($t -notmatch 'type: url-test') { throw 'could not build the url-test fixture' }
    [IO.File]::WriteAllText($urlTestYaml, $t, (New-Object Text.UTF8Encoding($false)))
}
# A profile made before the templates had UDP rules: the generated chain profile without them.
$noUdpYaml = Join-Path $work 'chain-no-udp-rules.yaml'
if (Test-Path $chainYaml) {
    $t = (Get-Content $chainYaml -Raw -Encoding UTF8) -replace '(?m)^  - (AND,\(\(NETWORK,UDP\),\((DST-PORT,123|GEOSITE,geolocation-!cn)\)\),(DIRECT|REJECT)|NETWORK,UDP,REJECT)\r?\n', ''
    if ($t -match 'NETWORK,UDP') { throw 'could not build the no-UDP-rules fixture' }
    [IO.File]::WriteAllText($noUdpYaml, $t, (New-Object Text.UTF8Encoding($false)))
}
# The layout an earlier dev build wrote for "use a jump directly": jump nodes listed in the exit group one by one.
# Deployed with 只用跳板 (no residential), and the same without the dead node: not a ClashGuard profile then.
$jumpYaml = Join-Path $work 'jump-only.yaml'
$noDeadYaml = Join-Path $work 'jump-only-no-dead.yaml'
if (Test-Path $jumpYaml) {
    $t = (Get-Content $jumpYaml -Raw -Encoding UTF8) -replace '(?m)^      - "Dead"\r?\n', ''
    if ($t -match '      - "Dead"') { throw 'could not build the no-dead-node fixture' }
    [IO.File]::WriteAllText($noDeadYaml, $t, (New-Object Text.UTF8Encoding($false)))
}
$legacyYaml = Join-Path $work 'chain-legacy-jump-members.yaml'
if (Test-Path $chainYaml) {
    $t = (Get-Content $chainYaml -Raw -Encoding UTF8) -replace '(      - "ResidentialSOCKS5"\r?\n)', ('$1' + "      - `"HY2 Tokyo`"`n      - `"VLESS-R`"`n")
    if ($t -notmatch '- "ResidentialSOCKS5"\r?\n\s+- "HY2 Tokyo"\r?\n\s+- "VLESS-R"') { throw 'could not build the legacy fixture' }
    [IO.File]::WriteAllText($legacyYaml, $t, (New-Object Text.UTF8Encoding($false)))
}
$edits = [ordered]@{
    'edit-add-jump-and-routes' = @($chainYaml,
        @('add-jump=trojan://pass@tj.example.com:443?sni=tj.example.com#TJ', 'add-route=198.51.100.20', 'add-route=res2.example.com', 'add-route=203.0.113.9:1080:a:b'),
        @('jumps=HY2 Tokyo\(hysteria2\),VLESS-R\(vless\),TJ\(trojan\),Dead\(dead\)$', 'routes=192\.x\.x\.5\(exit\),198\.x\.x\.20,\*\.example\.com,203\.x\.x\.9$'))
    'edit-duplicate-name-gets-suffix' = @($chainYaml, @('add-jump=hysteria2://x@other.example.com:443#VLESS-R'), @('jumps=.*,VLESS-R-2\(hysteria2\),Dead\(dead\)$'))
    # Another account (password) on a jump's server is a jump of its own; the same account is refused below.
    'edit-same-server-other-account' = @($chainYaml, @('add-jump=hysteria2://other@hy.example.com:443#Again'), @('jumps=.*,Again\(hysteria2\),Dead\(dead\)$', 'changes=1$'))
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
    # Several residential exits in one select group (one in use at a time), all through the same jump.
    'edit-add-exit' = @($chainYaml, @('add-exit=203.0.113.70:2080:u3:p3', 'add-exit=192.0.2.5:1080:other-user:pw'),
        @('mode=chain', 'exits=ResidentialSOCKS5\(192\.x\.x\.5:1080\),ResidentialSOCKS5-2\(203\.x\.x\.70:2080\),ResidentialSOCKS5-3\(192\.x\.x\.5:1080\)$',
          'routes=192\.x\.x\.5\(exit\),203\.x\.x\.70\(exit\)$', 'proxies=HY2 Tokyo,VLESS-R,ResidentialSOCKS5,ResidentialSOCKS5-2,ResidentialSOCKS5-3,Dead$'))
    'edit-remove-exit-keeps-route' = @($chainYaml, @('add-exit=203.0.113.70:2080:u3:p3', 'remove-exit=ResidentialSOCKS5'),
        @('exitName=ResidentialSOCKS5-2$', 'exits=ResidentialSOCKS5-2\(203\.x\.x\.70:2080\)$', 'routes=192\.x\.x\.5,203\.x\.x\.70\(exit\)$', 'proxies=HY2 Tokyo,VLESS-R,ResidentialSOCKS5-2,Dead$'))
    'edit-replace-exit-by-name' = @($chainYaml, @('add-exit=203.0.113.70:2080:u3:p3', 'replace-exit=ResidentialSOCKS5-2 | 203.0.113.71:3080:u4:p4'),
        @('exits=ResidentialSOCKS5\(192\.x\.x\.5:1080\),ResidentialSOCKS5-2\(203\.x\.x\.71:3080\)$', 'routes=192\.x\.x\.5\(exit\),203\.x\.x\.70,203\.x\.x\.71\(exit\)$'))
    'edit-direct-add-exit' = @($directYaml, @('add-exit=198.51.100.40:1080'),
        @('mode=direct', 'exits=ResidentialSOCKS5\(\*\.example\.com:1080\),ResidentialSOCKS5-2\(198\.x\.x\.40:1080\)$', 'routes=\*\.example\.com\(exit\),198\.x\.x\.40\(exit\)$'))
    # Mode switches carry every exit: direct drops all their dialers, chain gives all of them one.
    'edit-multi-exit-direct-and-back' = @($chainYaml, @('add-exit=203.0.113.70:2080:u3:p3', 'to-direct=1', 'to-chain=hysteria2://a@hy.example.com:443#HY2'),
        @('mode=chain', 'jumps=HY2\(hysteria2\),Dead\(dead\)$', 'routes=192\.x\.x\.5\(exit\),203\.x\.x\.70\(exit\)$',
          'proxies=HY2,ResidentialSOCKS5,ResidentialSOCKS5-2,Dead$', 'groups=Jump,Overseas$'))
    'edit-cn-add-exit' = @($cnYaml, @('add-exit=203.0.113.80:7000:a:b'),
        @('mode=chain', 'exits=[^(,]+\(192\.x\.x\.77:8476\),[^(,]+-2\(203\.x\.x\.80:7000\)$', 'routes=192\.x\.x\.77\(exit\),203\.x\.x\.80\(exit\)$'))
    # Only the jump: the jump group itself is a member of the exit group (this machine -> jump -> site, no residential).
    'edit-jump-only' = @($chainYaml, @('jump-only=1'),
        @('mode=chain', 'exits=ResidentialSOCKS5\(192\.x\.x\.5:1080\)$', 'exitMembers=ResidentialSOCKS5,Jump jumpOnly=yes$',
          'jumps=HY2 Tokyo\(hysteria2\),VLESS-R\(vless\),Dead\(dead\)$', 'routes=192\.x\.x\.5\(exit\)$', 'groups=Jump,Overseas$'))
    'edit-jump-only-then-add-exit' = @($chainYaml, @('jump-only=1', 'add-exit=203.0.113.70:2080:u3:p3'),
        @('exitMembers=ResidentialSOCKS5,ResidentialSOCKS5-2,Jump jumpOnly=yes$'))
    'edit-jump-only-add-remove-jump' = @($chainYaml, @('jump-only=1', 'add-jump=trojan://pass@tj.example.com:443?sni=tj.example.com#TJ', 'remove-jump=HY2 Tokyo'),
        @('exitMembers=ResidentialSOCKS5,Jump jumpOnly=yes$', 'jumps=VLESS-R\(vless\),TJ\(trojan\),Dead\(dead\)$'))
    'edit-jump-only-to-direct' = @($chainYaml, @('jump-only=1', 'to-direct=1'),
        @('mode=direct', 'exitMembers=ResidentialSOCKS5 jumpOnly=no$', 'groups=Overseas$'))
    'edit-jump-only-off' = @($chainYaml, @('jump-only=1', 'jump-only=0'), @('exitMembers=ResidentialSOCKS5 jumpOnly=no$'))
    'edit-remove-exit-jump-group' = @($chainYaml, @('jump-only=1', 'remove-exit=Jump'), @('exitMembers=ResidentialSOCKS5 jumpOnly=no$'))
    'edit-cn-jump-only' = @($cnYaml, @('jump-only=1'),
        @('mode=chain', 'exits=[^(,]+\(192\.x\.x\.77:8476\)$', 'exitMembers=[^,]+,[^,]+ jumpOnly=yes$', 'routes=192\.x\.x\.77\(exit\)$'))
    # Deployed with 只用跳板: read without a residential, then a residential added (through the jump, used after the save).
    'edit-jumpdeploy-read' = @($jumpYaml, @('check'),
        @('mode=jump', 'exits=$', 'exitMembers=Jump jumpOnly=yes$', 'jumpGroup=Jump$', 'jumps=HY2 Tokyo\(hysteria2\),VLESS-R\(vless\),Dead\(dead\)$',
          'routes=$', 'groups=Jump,Overseas$', 'udpGuard=ok$', 'changes=0$'))
    'edit-jumpdeploy-add-exit' = @($jumpYaml, @('add-exit=192.0.2.5:1080:user1:pw'),
        @('mode=chain', 'exitName=ResidentialSOCKS5$', 'exits=ResidentialSOCKS5\(192\.x\.x\.5:1080\)$', 'exitMembers=ResidentialSOCKS5,Jump jumpOnly=yes$',
          'routes=192\.x\.x\.5\(exit\)$', 'proxies=HY2 Tokyo,VLESS-R,ResidentialSOCKS5,Dead$'))
    'edit-jumpdeploy-add-two-exits' = @($jumpYaml, @('add-exit=192.0.2.5:1080:user1:pw', 'add-exit=203.0.113.70:2080'),
        @('exits=ResidentialSOCKS5\(192\.x\.x\.5:1080\),ResidentialSOCKS5-2\(203\.x\.x\.70:2080\)$', 'exitMembers=ResidentialSOCKS5,ResidentialSOCKS5-2,Jump jumpOnly=yes$'))
    'edit-jumpdeploy-add-remove-exit' = @($jumpYaml, @('add-exit=192.0.2.5:1080:user1:pw', 'remove-exit=ResidentialSOCKS5'),
        @('mode=jump', 'exitMembers=Jump jumpOnly=yes$', 'routes=192\.x\.x\.5$', 'proxies=HY2 Tokyo,VLESS-R,Dead$'))
    'edit-jumpdeploy-add-exit-to-direct' = @($jumpYaml, @('add-exit=192.0.2.5:1080:user1:pw', 'to-direct=1'),
        @('mode=direct', 'exitMembers=ResidentialSOCKS5 jumpOnly=no$', 'proxies=ResidentialSOCKS5$', 'groups=Overseas$'))
    'edit-jumpdeploy-add-exit-only-off' = @($jumpYaml, @('add-exit=192.0.2.5:1080:user1:pw', 'jump-only=0'),
        @('mode=chain', 'exitMembers=ResidentialSOCKS5 jumpOnly=no$'))
    'edit-jumpdeploy-jumps-routes' = @($jumpYaml, @('add-jump=trojan://pass@tj.example.com:443?sni=tj.example.com#TJ', 'remove-jump=HY2 Tokyo', 'add-route=203.0.113.9'),
        @('mode=jump', 'jumps=VLESS-R\(vless\),TJ\(trojan\),Dead\(dead\)$', 'routes=203\.x\.x\.9$'))
    'edit-cn-jumpdeploy-via-remove-exit' = @($cnYaml, @('jump-only=1', ('remove-exit=' + [regex]::Unescape('\u4F4F\u5B85SOCKS5')), 'add-exit=203.0.113.80:7000:a:b'),
        @('mode=chain', 'exits=\u4F4F\u5B85\(203\.x\.x\.80:7000\)$', 'exitMembers=\u4F4F\u5B85,\u8DF3\u677F jumpOnly=yes$', 'routes=192\.x\.x\.77,203\.x\.x\.80\(exit\)$'))
    'edit-jump-only-remove-last-exit' = @($chainYaml, @('jump-only=1', 'remove-exit=ResidentialSOCKS5'), @('mode=jump', 'exitMembers=Jump jumpOnly=yes$'))
    # The earlier dev build's layout: still read, converted by jump-only=1, cleaned up by to-direct.
    'edit-legacy-read' = @($legacyYaml, @('check'), @('exitMembers=ResidentialSOCKS5,HY2 Tokyo,VLESS-R jumpOnly=no legacy=HY2 Tokyo,VLESS-R$'))
    'edit-legacy-convert' = @($legacyYaml, @('jump-only=1'), @('exitMembers=ResidentialSOCKS5,Jump jumpOnly=yes$', 'changes=2$'))
    'edit-legacy-remove-jump' = @($legacyYaml, @('remove-jump=HY2 Tokyo'),
        @('exitMembers=ResidentialSOCKS5,VLESS-R jumpOnly=no legacy=VLESS-R$', 'jumps=VLESS-R\(vless\),Dead\(dead\)$'))
    'edit-legacy-to-direct' = @($legacyYaml, @('to-direct=1'), @('mode=direct', 'exitMembers=ResidentialSOCKS5 jumpOnly=no$'))
    # UDP rules: the templates have them; older profiles get them from the node manager.
    'edit-template-has-udp-rules' = @($chainYaml, @('check'), @('udpGuard=ok$'))
    'edit-direct-template-has-udp-rules' = @($directYaml, @('check'), @('udpGuard=ok$'))
    'edit-cn-udp-missing' = @($cnYaml, @('check'), @('udpGuard=missing$', 'changes=0$'))
    'edit-cn-udp-guard' = @($cnYaml, @('udp-guard=1'), @('udpGuard=ok$', 'changes=1$'))
    'edit-udp-guard-then-to-direct' = @($noUdpYaml, @('udp-guard=1', 'to-direct=1'), @('mode=direct', 'udpGuard=ok$', 'changes=2$'))
}
$editMustFail = [ordered]@{
    'edit-last-jump' = @($chainYaml, @('remove-jump=VLESS-R', 'remove-jump=HY2 Tokyo'))
    'edit-dead-node' = @($chainYaml, @('remove-jump=Dead'))
    'edit-exit-route' = @($chainYaml, @('remove-route=192.0.2.5'))
    'edit-lan-route' = @($chainYaml, @('add-route=192.168.1.5'))
    'edit-same-account' = @($chainYaml, @('add-jump=hysteria2://p%40ss:word@hy.example.com:443#Again'))
    'edit-same-account-vless' = @($chainYaml, @('add-jump=vless://11111111-2222-3333-4444-555555555555@203.0.113.10:443?encryption=none&security=tls&sni=a.example.com#Again'))
    'edit-direct-jump' = @($directYaml, @('add-jump=hysteria2://x@h.example.com:443#H'))
    'edit-direct-to-direct' = @($directYaml, @('to-direct=1'))
    'edit-chain-to-chain' = @($chainYaml, @('to-chain=hysteria2://x@h.example.com:443#H'))
    'edit-to-direct-custom-rule' = @($customYaml, @('to-direct=1'))
    'edit-remove-last-exit' = @($chainYaml, @('remove-exit=ResidentialSOCKS5'))
    'edit-add-same-exit' = @($chainYaml, @('add-exit=192.0.2.5:1080:user1:another-password'))
    'edit-add-exit-url-test' = @($urlTestYaml, @('add-exit=203.0.113.70:2080:u3:p3'))
    'edit-exit-route-of-second' = @($chainYaml, @('add-exit=203.0.113.70:2080:u3:p3', 'remove-route=203.0.113.70'))
    'edit-jump-only-twice' = @($chainYaml, @('jump-only=1', 'jump-only=1'))
    'edit-jump-only-direct' = @($directYaml, @('jump-only=1'))
    'edit-jump-only-url-test' = @($urlTestYaml, @('jump-only=1'))
    'edit-jump-only-off-none' = @($chainYaml, @('jump-only=0'))
    'edit-replace-jump-group' = @($chainYaml, @('jump-only=1', 'replace-exit=Jump | 203.0.113.71:3080:u4:p4'))
    'edit-udp-guard-twice' = @($chainYaml, @('udp-guard=1'))
    'edit-jumpdeploy-only-off' = @($jumpYaml, @('jump-only=0'))
    'edit-jumpdeploy-to-direct' = @($jumpYaml, @('to-direct=1'))
    'edit-jumpdeploy-replace-exit' = @($jumpYaml, @('exit=192.0.2.5:1080:a:b'))
    'edit-jumpdeploy-last-jump' = @($jumpYaml, @('remove-jump=HY2 Tokyo', 'remove-jump=VLESS-R'))
    'edit-group-without-dead-node' = @($noDeadYaml, @('check'))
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
$r = Invoke-Edit 'edit-jump-only-undo' $cnYaml @('jump-only=1', 'jump-only=0')
if ($r.Code -ne 0 -or [Convert]::ToBase64String([IO.File]::ReadAllBytes($r.Out)) -ne [Convert]::ToBase64String([IO.File]::ReadAllBytes($cnYaml))) {
    Write-Host 'FAIL edit-jump-only-undo : adding only-the-jump and taking it out changed the file'; $fail++
} else { Write-Host 'PASS edit-jump-only-undo (byte-identical)' }
# Adding the UDP rules to a profile without them gives exactly what the template generates.
$r = Invoke-Edit 'edit-udp-guard-matches-template' $noUdpYaml @('udp-guard=1')
if ($r.Code -ne 0 -or [Convert]::ToBase64String([IO.File]::ReadAllBytes($r.Out)) -ne [Convert]::ToBase64String([IO.File]::ReadAllBytes($chainYaml))) {
    Write-Host 'FAIL edit-udp-guard-matches-template : the added UDP rules differ from the template''s'; $fail++
} else { Write-Host 'PASS edit-udp-guard-matches-template (byte-identical to the generated profile)' }
# A profile without a geolocation-!cn rule: NTP, then the UDP REJECT, right above MATCH.
$r = Invoke-Edit 'edit-cn-udp-guard-order' $cnYaml @('udp-guard=1')
if ($r.Code -ne 0 -or (Get-Content $r.Out -Raw -Encoding UTF8) -notmatch '(?m)^  - AND,\(\(NETWORK,UDP\),\(DST-PORT,123\)\),DIRECT\r?\n  - NETWORK,UDP,REJECT\r?\n  - MATCH,') {
    Write-Host 'FAIL edit-cn-udp-guard-order : NTP and the UDP REJECT are not right above MATCH'; $fail++
} else { Write-Host 'PASS edit-cn-udp-guard-order' }
foreach ($k in $editMustFail.Keys) {
    $c = $editMustFail[$k]
    $r = Invoke-Edit $k $c[0] $c[1]
    if ($r.Code -eq 0) { Write-Host "FAIL $k : expected an error"; $fail++ } else { Write-Host "PASS $k (rejected: $((Get-Content ($r.Out + '.error.txt') -Raw -Encoding UTF8).Trim()))" }
}

# 「用这个」 drops Clash Verge's own record of the exit group's node from profiles.yaml
# (it would select the old one again on its next start). Only the current item changes.
$sel = Join-Path $work 'profiles-selected.yaml'
$fixture = Join-Path $app 'testdata\profiles-selected.yaml'
Copy-Item $fixture $sel
function Invoke-Forget([string]$group) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo($exe, ('--forget-selected "' + $sel + '" "' + $group + '"'))
    $psi.UseShellExecute = $false
    $p = [System.Diagnostics.Process]::Start($psi)
    if (-not $p.WaitForExit(30000)) { $p.Kill() }
    return (Get-Content ($sel + '.result.txt') -Raw -Encoding UTF8).Trim()
}
$steps = @(
    @('Overseas', '^before=Residential A removed=True after=\(none\) unknown=False$'),
    @('Overseas', '^before=\(none\) removed=False after=\(none\) unknown=False$'),
    @('Jump', '^before=HY2 Tokyo removed=True after=\(none\) unknown=False$'))
$selOk = $true
foreach ($s in $steps) {
    $res = Invoke-Forget $s[0]
    if ($res -notmatch $s[1]) { Write-Host "FAIL forget-selected $($s[0]) : $res"; $selOk = $false; break }
}
if ($selOk) {
    $want = ((Get-Content $fixture -Raw -Encoding UTF8) -replace "`r`n", "`n") -replace
        "  file: guard.yaml`n  selected:`n  - name: Jump`n    now: HY2 Tokyo`n  - name: Overseas`n    now: `"Residential A`"`n", "  file: guard.yaml`n"
    $got = (Get-Content $sel -Raw -Encoding UTF8) -replace "`r`n", "`n"
    if ($got -ne $want -or $want -eq ((Get-Content $fixture -Raw -Encoding UTF8) -replace "`r`n", "`n")) { Write-Host 'FAIL forget-selected : file is not the fixture minus the current item''s selected block'; $selOk = $false }
}
if ($selOk) { Write-Host 'PASS forget-selected (only the current item''s records removed)' } else { $fail++ }

# Exit IP change alert: the first IP is only recorded, a new one needs a second sighting,
# an odd answer that goes back is no change, and a switch in the node manager is no alert.
$watchIn = Join-Path $work 'exit-watch.txt'
$watchOut = Join-Path $work 'exit-watch.out.txt'
Set-Content -LiteralPath $watchIn -Encoding UTF8 -Value @(
    '203.0.113.1 US 0', '203.0.113.1 US 0', '203.0.113.2 US 0', '203.0.113.1 US 0', '203.0.113.2 US 0',
    '203.0.113.2 US 0', '203.0.113.3 JP 1', '203.0.113.4 JP 0', '203.0.113.5 JP 0', '203.0.113.5 JP 0')
$psi = New-Object System.Diagnostics.ProcessStartInfo($exe, ('--exit-watch "' + $watchIn + '" "' + $watchOut + '"'))
$psi.UseShellExecute = $false
$p = [System.Diagnostics.Process]::Start($psi)
if (-not $p.WaitForExit(30000)) { $p.Kill() }
$want = 'Recorded|None|Unconfirmed|Reverted|Unconfirmed|Changed 203.0.113.1->203.0.113.2|ChangedExpected 203.0.113.2->203.0.113.3|' +
        'Unconfirmed|Unconfirmed|Changed 203.0.113.3->203.0.113.5|last=203.0.113.5 JP'
$got = if (Test-Path -LiteralPath $watchOut) { ((Get-Content -LiteralPath $watchOut -Encoding UTF8) | Where-Object { $_ }) -join '|' } else { '(no output)' }
if ($got -eq $want) { Write-Host 'PASS exit-watch (record, confirm, revert, expected switch)' } else { Write-Host "FAIL exit-watch : $got"; $fail++ }

# Clash Verge's log after ClashGuard restarts it (format of 2.5.10): an old core that does not
# exit blocks the new one ("refusing a second core") until it is ended. The log names its pid.
$blocked = 'process verge-mihomo.exe (PID 19956) is still running; refusing a second core'
$logStart = '[2026-12-03 00:06:39.991] INFO [ClashVergeRev] Version: 2.5.10'
$logFail1 = '[2026-12-03 00:06:40.812] ERROR [Service] start core failed (code 1006): Failed to start owner core: ' + $blocked
$logTry1 = '[2026-12-03 00:06:40.813] WARN [Core] service start attempt 1/5 failed: failed to start Service core at D:\Clash Verge\verge-mihomo.exe (code 1006): Failed to start owner core: ' + $blocked
$logGone = '[2026-12-03 00:06:42.209] INFO [Service] Service is Unavailable("failed to start Service core (code 1006): ' + $blocked + '"), so no managed core can hold mixed proxy port 7897'
$logSetup = '[2026-12-03 00:06:42.210] ERROR [Setup] core manager initialization failed: failed to start Service core (code 1006): ' + $blocked
$logUp = '[2026-12-03 00:06:42.900] INFO [Core] Core running mode changed: NotRunning -> Service'
$coreLogCases = [ordered]@{
    'gave-up'   = @('2026-12-03 00:06:39', @($logStart, $logFail1, $logTry1, $logGone, $logSetup), 'state=3 pid=19956')
    'failing'   = @('2026-12-03 00:06:39', @($logStart, $logFail1, $logTry1), 'state=2 pid=19956')
    'started'   = @('2026-12-03 00:06:39', @($logStart, $logUp), 'state=1 pid=0')
    'recovered' = @('2026-12-03 00:06:39', @($logStart, $logFail1, $logTry1, $logUp), 'state=1 pid=0')
    'old-lines' = @('2026-12-03 00:07:00', @($logStart, $logFail1, $logTry1, $logGone, $logSetup), 'state=0 pid=0')
}
foreach ($k in $coreLogCases.Keys) {
    $c = $coreLogCases[$k]
    $logIn = Join-Path $work ('core-' + $k + '.log')
    $logOut = Join-Path $work ('core-' + $k + '.out.txt')
    Set-Content -LiteralPath $logIn -Encoding UTF8 -Value $c[1]
    $psi = New-Object System.Diagnostics.ProcessStartInfo($exe, ('--core-log "' + $logIn + '" "' + $c[0] + '" "' + $logOut + '"'))
    $psi.UseShellExecute = $false
    $p = [System.Diagnostics.Process]::Start($psi)
    if (-not $p.WaitForExit(30000)) { $p.Kill() }
    $got = if (Test-Path -LiteralPath $logOut) { (Get-Content -LiteralPath $logOut -Raw -Encoding UTF8).Trim() } else { '(no output)' }
    if ($got -eq $c[2]) { Write-Host "PASS core-log $k ($got)" } else { Write-Host "FAIL core-log $k : $got (want $($c[2]))"; $fail++ }
}

# STUN parsers (UDP / WebRTC checks), the tray's and scripts\stun.ps1's, against the
# sample responses of RFC 5769 (2.2 IPv4, 2.3 IPv6). No network.
$stunOut = Join-Path $work 'stun-selftest.txt'
$psi = New-Object System.Diagnostics.ProcessStartInfo($exe, ('--stun-selftest "' + $stunOut + '"'))
$psi.UseShellExecute = $false
$p = [System.Diagnostics.Process]::Start($psi)
if (-not $p.WaitForExit(30000)) { $p.Kill() }
$got = if (Test-Path -LiteralPath $stunOut) { (Get-Content -LiteralPath $stunOut -Raw -Encoding UTF8).Trim() } else { '(no output)' }
if ($p.ExitCode -eq 0 -and $got -like 'PASS *') { Write-Host "PASS stun-selftest ($got)" } else { Write-Host "FAIL stun-selftest : $got"; $fail++ }
. (Join-Path (Split-Path $app -Parent) 'scripts\stun.ps1')
function ConvertFrom-Hex([string]$s) {
    $b = New-Object byte[] ($s.Length / 2)
    for ($i = 0; $i -lt $b.Length; $i++) { $b[$i] = [Convert]::ToByte($s.Substring($i * 2, 2), 16) }
    return , $b
}
$txn = ConvertFrom-Hex 'b7e7a701bc34d686fa87dfae'
$head = '2112a442b7e7a701bc34d686fa87dfae' + '8022000b' + '7465737420766563746f7220'
$tail = '00080014' + ('0' * 40) + '80280004' + '00000000'
$v4 = Read-StunMapped (ConvertFrom-Hex ('0101003c' + $head + '00200008' + '0001a147e112a643' + $tail)) $txn
$v6 = Read-StunMapped (ConvertFrom-Hex ('01010048' + $head + '00200014' + '0002a1470113a9faa5d3f179bc25f4b5bed2b9d9' + $tail)) $txn
$other = Read-StunMapped (ConvertFrom-Hex ('0101003c' + $head + '00200008' + '0001a147e112a643' + $tail)) (ConvertFrom-Hex ('00' * 12))
$req = New-StunRequest $txn
if ($v4 -eq '192.0.2.1' -and $v6 -eq '2001:db8:1234:5678:11:2233:4455:6677' -and $other -eq '' -and $req.Length -eq 20 -and $req[1] -eq 1) {
    Write-Host "PASS stun.ps1 parser (v4=$v4 v6=$v6)"
} else { Write-Host "FAIL stun.ps1 parser : v4=$v4 v6=$v6 otherTxn=$other reqLen=$($req.Length)"; $fail++ }

# The kill switch (scripts\wfp.cs) as the scripts see it: Windows PowerShell 5.1 compiles it
# with Add-Type, whose compiler knows C# 5 only (the app builds the same file as C# 7.3, so a
# newer construct would pass the build and break every script). The keys are pinned: installed
# filters are found by them, so a changed key would strand them on an upgrade. Changes nothing.
$wfpCheck = Join-Path $work 'wfp-check.ps1'
Set-Content -LiteralPath $wfpCheck -Encoding ASCII -Value @'
param([string]$Src)
$ErrorActionPreference = 'Stop'
Add-Type -Path $Src
'sublayer=' + [ClashGuardWfp.Guard]::SubLayerKey
'block/out4=' + [ClashGuardWfp.Guard]::KeyOf('block/out4')
'block/in6#boot=' + [ClashGuardWfp.Guard]::KeyOf('block/in6#boot')
'slots=' + [ClashGuardWfp.Guard]::AllSlots.Length
'direct=' + [ClashGuardWfp.Guard]::DirectSlots.Length
'direct/out4=' + [ClashGuardWfp.Guard]::KeyOf('direct/out4')
# A plan without direct programs keeps the Id earlier versions stored (else every upgrade would
# reinstall the filters); a direct program changes it.
$p = New-Object ClashGuardWfp.Plan
$p.CorePaths.Add('C:\cg\verge-mihomo.exe')
'id=' + $p.Id
$p.DirectPaths.Add('D:\Steam\steam.exe')
'id+direct=' + $p.Id
'@
$ps51 = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
$got = (& $ps51 -NoProfile -ExecutionPolicy Bypass -File $wfpCheck -Src (Join-Path (Split-Path $app -Parent) 'scripts\wfp.cs') 2>&1 | Out-String).Trim() -replace '\s+', ' '
$want = 'sublayer=be495091-5a5e-3c7f-bb22-55f8a9bf1a1a block/out4=27e48b5b-c1df-3810-909f-d78073c43569 block/in6#boot=34f48f0d-109e-3839-b783-8885c2e7a540 slots=22' +
        ' direct=4 direct/out4=9b4c50b1-f48c-3742-9275-27f13ee42507 id=9eaea461112ec76f id+direct=add0e8d0950f61a2'
if ($got -eq $want) { Write-Host 'PASS wfp.cs compiles as C# 5, keys and plan Id unchanged' } else { Write-Host "FAIL wfp.cs : $got"; $fail++ }

# Firefox's WebRTC setting (scripts\browsers.ps1): profiles.ini with a relative, an absolute and a
# missing profile; user.js keeps the user's own lines, and a second run changes nothing.
$ffCheck = Join-Path $work 'ff-check.ps1'
Set-Content -LiteralPath $ffCheck -Encoding ASCII -Value @'
param([string]$Src, [string]$Dir)
$ErrorActionPreference = 'Stop'
. $Src
$appData = Join-Path $Dir 'AppData'
$ff = Join-Path $appData 'Mozilla\Firefox'
$rel = Join-Path $ff 'Profiles\abc.default-release'
$abs = Join-Path $Dir 'Elsewhere\xyz.work'
New-Item -ItemType Directory -Force -Path $rel, $abs | Out-Null
# UTF-8 without BOM, as Firefox writes it (the absolute path here has the repo's Chinese folder name)
[System.IO.File]::WriteAllLines((Join-Path $ff 'profiles.ini'), [string[]]@(
    '[Install308046B0AF4A39CB]', 'Default=Profiles/abc.default-release', '',
    '[Profile0]', 'Name=default-release', 'IsRelative=1', 'Path=Profiles/abc.default-release', 'Default=1', '',
    '[Profile1]', 'Name=work', 'IsRelative=0', ('Path=' + $abs), '',
    '[Profile2]', 'Name=gone', 'IsRelative=1', 'Path=Profiles/gone.default', '',
    '[General]', 'StartWithLastProfile=1', 'Version=2'), (New-Object System.Text.UTF8Encoding($false)))
Set-Content -LiteralPath (Join-Path $rel 'user.js') -Encoding ASCII -Value 'user_pref("browser.startup.page", 3);'
$profiles = @(Get-FirefoxProfiles $appData)
'profiles=' + $profiles.Count
'before=' + (Test-FirefoxRelayOnly $rel)
Set-FirefoxRelayOnly $rel
$once = [System.IO.File]::ReadAllText((Join-Path $rel 'user.js'))
Set-FirefoxRelayOnly $rel
Set-FirefoxRelayOnly $abs
$twice = [System.IO.File]::ReadAllText((Join-Path $rel 'user.js'))
'after=' + (Test-FirefoxRelayOnly $rel) + ',' + (Test-FirefoxRelayOnly $abs)
'same=' + ($once -eq $twice)
'kept=' + ([regex]::Matches($twice, 'browser\.startup\.page').Count)
'relay=' + ([regex]::Matches($twice, 'relay_only').Count)
'@
$ffDir = Join-Path $work 'ff'
if (Test-Path -LiteralPath $ffDir) { Remove-Item -LiteralPath $ffDir -Recurse -Force }
$got = (& $ps51 -NoProfile -ExecutionPolicy Bypass -File $ffCheck -Src (Join-Path (Split-Path $app -Parent) 'scripts\browsers.ps1') -Dir $ffDir 2>&1 | Out-String).Trim() -replace '\s+', ' '
$want = 'profiles=2 before=False after=True,True same=True kept=1 relay=1'
if ($got -eq $want) { Write-Host 'PASS browsers.ps1 Firefox user.js' } else { Write-Host "FAIL browsers.ps1 : $got"; $fail++ }

function Invoke-Exe([string]$arguments) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo($exe, $arguments)
    $psi.UseShellExecute = $false
    $p = [System.Diagnostics.Process]::Start($psi)
    if (-not $p.WaitForExit(60000)) { $p.Kill(); return -1 }
    return $p.ExitCode
}

# Release signatures: the app's own checks, then sign-release.ps1 (what the maintainer runs)
# against the app's check, with a throwaway key.
$signOut = Join-Path $work 'sign-selftest.txt'
$code = Invoke-Exe ('--sign-selftest "' + $signOut + '"')
$got = if (Test-Path -LiteralPath $signOut) { (Get-Content -LiteralPath $signOut -Raw -Encoding UTF8).Trim() } else { '(no output)' }
if ($code -eq 0 -and $got -like 'PASS *') { Write-Host "PASS sign-selftest ($got)" } else { Write-Host "FAIL sign-selftest : $got"; $fail++ }

$signDir = Join-Path $work 'sign'
New-Item -ItemType Directory -Force -Path $signDir | Out-Null
$key = Join-Path $signDir 'test-key.xml'
$zip = Join-Path $signDir 'ClashGuard-v1.2.3.zip'
[IO.File]::WriteAllBytes($zip, [byte[]](1..200))
$signer = Join-Path $app 'sign-release.ps1'
& $ps51 -NoProfile -ExecutionPolicy Bypass -File $signer -NewKey -KeyFile $key *> $null
& $ps51 -NoProfile -ExecutionPolicy Bypass -File $signer -Zip $zip -KeyFile $key -AnyKey *> $null
$signed = $LASTEXITCODE
$good = Invoke-Exe ('--verify-release "' + $zip + '" "' + $zip + '.sig" "' + $key + '"')
$builtIn = Invoke-Exe ('--verify-release "' + $zip + '" "' + $zip + '.sig"')
$renamed = Join-Path $signDir 'ClashGuard-v9.9.9.zip'
Copy-Item -LiteralPath $zip -Destination $renamed
$otherName = Invoke-Exe ('--verify-release "' + $renamed + '" "' + $zip + '.sig" "' + $key + '"')
[IO.File]::WriteAllBytes($zip, [byte[]](2..201))
$tampered = Invoke-Exe ('--verify-release "' + $zip + '" "' + $zip + '.sig" "' + $key + '"')
$got = "signed=$signed good=$good builtIn=$builtIn otherName=$otherName tampered=$tampered"
if ($got -eq 'signed=0 good=0 builtIn=1 otherName=1 tampered=1') { Write-Host 'PASS sign-release.ps1 signatures verify in the app' } else { Write-Host "FAIL sign-release.ps1 : $got"; $fail++ }

# Program folder permissions: a release-like folder that Authenticated Users may change. The app's
# check and harden_appdir.ps1 must agree; the fix runs without admin rights here (we own the folder).
$aclDir = Join-Path $work 'ClashGuard-acl'
New-Item -ItemType Directory -Force -Path (Join-Path $aclDir 'scripts'), (Join-Path $aclDir 'docs') | Out-Null
Set-Content -LiteralPath (Join-Path $aclDir 'ClashGuard.exe') -Value 'x'
Set-Content -LiteralPath (Join-Path $aclDir 'scripts\deploy.ps1') -Value 'x'
$me = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
& icacls.exe $aclDir /inheritance:r /grant:r "*${me}:(OI)(CI)F" '*S-1-5-11:(OI)(CI)M' /T /Q | Out-Null
$harden = Join-Path (Split-Path $app -Parent) 'scripts\harden_appdir.ps1'
$aclOut = Join-Path $work 'folder-acl.txt'
function Get-FolderAcl { $null = Invoke-Exe ('--folder-acl "' + $aclDir + '" "' + $aclOut + '"'); return ((Get-Content -LiteralPath $aclOut -Raw -Encoding UTF8) -replace '\s+', ' ').Trim() }
$appBefore = Get-FolderAcl
$checkOut = (& $ps51 -NoProfile -ExecutionPolicy Bypass -File $harden -Dir $aclDir -UserSid $me -CheckOnly 2>&1 | Out-String)
$checkCode = $LASTEXITCODE
New-Item -ItemType Directory -Force -Path (Join-Path $aclDir 'other') | Out-Null
$appRefuse = Get-FolderAcl
& $ps51 -NoProfile -ExecutionPolicy Bypass -File $harden -Dir $aclDir -UserSid $me *> $null
$refuseCode = $LASTEXITCODE
Remove-Item -LiteralPath (Join-Path $aclDir 'other') -Force
& $ps51 -NoProfile -ExecutionPolicy Bypass -File $harden -Dir $aclDir -UserSid $me *> $null
$fixCode = $LASTEXITCODE
$appAfter = Get-FolderAcl
& $ps51 -NoProfile -ExecutionPolicy Bypass -File $harden -Dir $aclDir -UserSid $me -CheckOnly *> $null
$recheckCode = $LASTEXITCODE
$inherited = @((Get-Acl -LiteralPath (Join-Path $aclDir 'scripts\deploy.ps1')).Access | Where-Object { -not $_.IsInherited }).Count
# (the app's reason is in Chinese; this file has no BOM, so only look for the folder's name in it)
$appRefuse = $appRefuse -replace 'refuse=.+other.*$', 'refuse=<names other>'
$got = "before=[$appBefore] check=$checkCode named=$($checkOut -match 'Authenticated Users') refuse=[$appRefuse] refused=$refuseCode fixed=$fixCode after=[$appAfter] recheck=$recheckCode explicit=$inherited"
$want = 'before=[writers=NT AUTHORITY\Authenticated Users refuse=] check=3 named=True refuse=[writers=NT AUTHORITY\Authenticated Users refuse=<names other>] refused=2 fixed=0 after=[writers= refuse=] recheck=0 explicit=0'
if ($got -eq $want) { Write-Host 'PASS harden_appdir.ps1 and the app agree on the program folder' } else { Write-Host "FAIL program folder : $got"; $fail++ }

# Pause: the watchdog's Stop-IfPaused, cut out of the script and run against a scratch guard dir.
# A pause still to come keeps the filters off (the run stops); one that is over, unreadable or more
# than a day ahead is removed and the run goes on to put the filters back.
$wd = [IO.File]::ReadAllText((Join-Path (Split-Path $app -Parent) 'scripts\killswitch_watchdog.ps1'), [Text.Encoding]::UTF8)
$fn = [regex]::Match($wd, '(?s)\$pauseFile = .*?\r?\n\}\r?\n').Value
$pauseDir = Join-Path $work 'pause'
New-Item -ItemType Directory -Force -Path $pauseDir | Out-Null
$pauseCases = [ordered]@{
    future = [datetime]::UtcNow.AddMinutes(10).ToString('o')
    past   = [datetime]::UtcNow.AddMinutes(-2).ToString('o')
    junk   = 'not a time'
    far    = [datetime]::UtcNow.AddDays(3).ToString('o')
    none   = $null
}
$pauseGot = @()
foreach ($k in $pauseCases.Keys) {
    $pf = Join-Path $pauseDir 'pause-until.txt'
    Remove-Item -LiteralPath $pf -Force -ErrorAction SilentlyContinue
    if ($pauseCases[$k]) { [IO.File]::WriteAllText($pf, $pauseCases[$k]) }
    $case = Join-Path $pauseDir "case-$k.ps1"
    $body = "`$guard = '" + $pauseDir + "'`nfunction Log(`$m) { Write-Host ('LOG ' + `$m) }`n" + $fn +
            "Stop-IfPaused`nWrite-Host ('GOON pauseOver=' + `$script:pauseOver + ' file=' + (Test-Path -LiteralPath `$pauseFile))`n"
    [IO.File]::WriteAllText($case, $body, (New-Object Text.UTF8Encoding($true))) # BOM: the path may hold non-ASCII
    $o = (& $ps51 -NoProfile -ExecutionPolicy Bypass -File $case 2>&1 | Out-String)
    $pauseGot += $k + ':' + $(if ($o -match 'GOON pauseOver=(\w+) file=(\w+)') { 'on/' + $Matches[1] + '/' + $Matches[2] } elseif ($o -match 'LOG paused until') { 'paused' } else { 'error' })
}
$got = $pauseGot -join ' '
$want = 'future:paused past:on/True/False junk:on/True/False far:on/True/False none:on/False/False'
if ($got -eq $want) { Write-Host 'PASS watchdog pause handling' } else { Write-Host "FAIL watchdog pause : $got"; $fail++ }

if ($fail -gt 0) { Write-Host "$fail failed"; exit 1 }
Write-Host 'all passed'
exit 0
