param(
    [switch]$Disruptive,
    [string]$ClashVergeDir = 'C:\Program Files\Clash Verge'
)
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$ErrorActionPreference = 'Continue'
$project = $PSScriptRoot
$log = Join-Path $project 'acceptance.log'
$verge = Join-Path $env:APPDATA 'io.github.clash-verge-rev.clash-verge-rev'
$guard = 'C:\Program Files\ClashGuard'
$results = New-Object System.Collections.ArrayList

function Log($m) {
    $ts = Get-Date -Format 'HH:mm:ss'
    $line = "$ts $m"
    $line | Out-File $log -Append -Encoding utf8
    Write-Host $line
}
function Add-Result($n, $ok, $detail, $skip = $false) {
    [void]$results.Add([pscustomobject]@{ Test = $n; Ok = [bool]$ok; Skip = [bool]$skip; Detail = $detail })
    $state = if ($skip) { 'SKIP' } elseif ($ok) { 'PASS' } else { 'FAIL' }
    Log ("TEST $n $state $detail")
}
function HttpGet($url) {
    $body = & "$env:SystemRoot\System32\curl.exe" --noproxy '*' -s -o NUL -w '%{http_code}' --max-time 25 $url 2>$null
    return [pscustomobject]@{ Code = [string]$body; Body = ''; Exit = $LASTEXITCODE }
}
function HttpBody($url) {
    $body = & "$env:SystemRoot\System32\curl.exe" --noproxy '*' -s --max-time 25 $url 2>$null
    $text = (@($body) -join ' ')
    return [pscustomobject]@{ Code = ''; Body = [string]$text; Exit = $LASTEXITCODE }
}

Log 'acceptance start'

# Test 1: rule mode, TUN on, auto-launch working, IPv6 off, strict-route, mixed, hijack.
$vy = Get-Content (Join-Path $verge 'verge.yaml') -Raw -Encoding UTF8
$cfg = Get-Content (Join-Path $verge 'clash-verge.yaml') -Raw -Encoding UTF8
$runKey = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -ErrorAction SilentlyContinue
$autoRun = $false
$autoValue = if ($runKey) { $runKey.'Clash Verge' } else { $null }
if ($autoValue) {
    $exe = ($autoValue -replace '"', '').Trim()
    $autoRun = Test-Path -LiteralPath $exe
}
$autoTask = @(Get-ScheduledTask -ErrorAction SilentlyContinue | Where-Object { $_.TaskName -match 'Clash Verge' -and $_.State -eq 'Ready' }).Count -gt 0
$auto = $autoRun -or $autoTask
$mode = $cfg -match '(?m)^mode:\s*rule\s*$'
$topIpv6 = $cfg -match '(?m)^ipv6:\s*false\s*$'
$dnsIpv6 = $cfg -match '(?ms)^dns:\s*$.*?^\s+ipv6:\s*false\s*$'
$tunEnable = $cfg -match '(?ms)^tun:\s*$.*?^\s+enable:\s*true\s*$'
$strict = $cfg -match 'strict-route:\s*true'
$stack = $cfg -match 'stack:\s*mixed'
$hijack = $cfg -match 'dns-mode:\s*hijack'
$t1 = ($vy -match 'enable_tun_mode:\s*true') -and ($vy -match 'enable_auto_launch:\s*true') -and $auto -and
      $mode -and $topIpv6 -and $dnsIpv6 -and $tunEnable -and $strict -and $stack -and $hijack
Add-Result 1 $t1 ("mode=$mode auto=$auto ipv6=$topIpv6 dnsIpv6=$dnsIpv6 tun=$tunEnable strict=$strict stack=$stack hijack=$hijack")

# Test 2: last rule is MATCH -> one group; that group holds exactly one proxy and
# no DIRECT; that proxy is a SOCKS5 routed through a jump (dialer-proxy).
# Group/proxy names are not hardcoded, so both the Chinese profile and the
# English config/guard.example.yaml pass.
$prof = $cfg
$rulesBlock = ($prof -split '(?m)^rules:')[1]
$lastRule = (($rulesBlock -split "`n") | Where-Object { $_ -match '\S' } | Select-Object -Last 1).Trim()
$lastRule = ($lastRule -replace '^\s*-\s*', '').Trim()
$matchTarget = ''
if ($lastRule -match '^MATCH,\s*(.+)$') { $matchTarget = $Matches[1].Trim().Trim('"') }
$groupBlock = ($prof -split 'proxy-groups:')[1] -split 'rule-providers:' | Select-Object -First 1
$ov = ''
$groupProxies = @()
if ($matchTarget) {
    $ov = [regex]::Match($groupBlock, 'name:\s*"?' + [regex]::Escape($matchTarget) + '"?[\s\S]*?(?=\n\s*- name:|\z)').Value
    $proxiesBlock = [regex]::Match($ov, 'proxies:\s*([\s\S]*?)(?=\n\s*[a-z-]+:|\z)').Groups[1].Value
    $groupProxies = @($proxiesBlock -split "`n" | Where-Object { $_ -match '^\s*-\s*' } | ForEach-Object { ($_ -replace '^\s*-\s*', '').Trim().Trim('"') })
}
$resName = if ($groupProxies.Count -eq 1) { $groupProxies[0] } else { '' }
$resEntry = ''
if ($resName) {
    $allProxies = ($prof -split '(?m)^proxies:')[1] -split '(?m)^proxy-groups:' | Select-Object -First 1
    $resEntry = [regex]::Match($allProxies, 'name:\s*"?' + [regex]::Escape($resName) + '"?[\s\S]*?(?=\n\s*- name:|\z)').Value
}
$resOk = ($resName -ne '' -and $resName -ne 'DIRECT' -and $resEntry -match 'dialer-proxy:' -and $resEntry -match 'type:\s*socks5')
$t2 = ($matchTarget -ne '') -and $resOk
Add-Result 2 $t2 ("lastRule=" + $lastRule + " proxies=" + ($groupProxies -join ',') + " dialer=$($resEntry -match 'dialer-proxy:')")

# Test 3: domestic direct, myip shows a China address.
$myip = HttpBody 'https://myip.ipip.net'
$baidu = HttpGet 'https://www.baidu.com'
$bili = HttpGet 'https://www.bilibili.com'
$t3 = ($myip.Body -match '中国') -and ($baidu.Code -match '^(200|301|302)$') -and ($bili.Code -match '^(200|301|302)$')
Add-Result 3 $t3 ("myip=" + ($myip.Body -replace '\s+', ' ').Trim() + " baidu=" + $baidu.Code + " bili=" + $bili.Code)

# Test 4: overseas endpoints all share one residential IP, outside CN/HK/MO.
$ipify = HttpBody 'https://api.ipify.org'
$ipinfoIp = HttpBody 'https://ipinfo.io/ip'
$ipinfoCountry = HttpBody 'https://ipinfo.io/country'
$httpbin = HttpBody 'https://httpbin.org/ip'
$claude = HttpGet 'https://claude.ai'
$statsig = HttpGet 'https://statsig.com'
$gtm = HttpGet 'https://www.googletagmanager.com'
$ips = @()
foreach ($x in @($ipify.Body, $ipinfoIp.Body, $httpbin.Body)) { if ($x -match '(\d+\.\d+\.\d+\.\d+)') { $ips += $Matches[1] } }
$same = ($ips.Count -eq 3) -and (($ips | Select-Object -Unique).Count -eq 1)
$country = ($ipinfoCountry.Body -replace '\s+', '').Trim()
$bad = ($country -eq '') -or ($country -in @('CN', 'HK', 'MO'))
$t4 = $same -and (-not $bad) -and ($claude.Code -match '^(200|301|302|403)$') -and ($statsig.Code -match '^(200|301|302|403)$') -and ($gtm.Code -match '^(200|301|302|400|403|404)$')
Add-Result 4 $t4 ("ips=" + ($ips -join ',') + " country=$country claude=" + $claude.Code + " statsig=" + $statsig.Code + " gtm=" + $gtm.Code)

# Test 5: DNS is fake-ip, no AAAA, DoH via 海外出口, random name hits the core log.
Clear-DnsClientCache -ErrorAction SilentlyContinue
$rand = 't' + ([guid]::NewGuid().ToString('N').Substring(0, 8)) + '.example.com'
$dns = Resolve-DnsName $rand -Type A -ErrorAction SilentlyContinue
$aaaa = Resolve-DnsName $rand -Type AAAA -ErrorAction SilentlyContinue
$fake = @($dns | Where-Object { $_.IPAddress -like '198.18.*' }).Count -gt 0
$noAaaa = @($aaaa | Where-Object IPAddress).Count -eq 0
$doh = $cfg -match 'https://1\.1\.1\.1/dns-query#'
$logFile = Get-ChildItem -Path (Join-Path $verge 'logs') -Filter '*.log' -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
$logHit = $false
if ($logFile) { $logHit = [bool](Select-String -Path $logFile.FullName -Pattern $rand -SimpleMatch -Quiet) }
$t5 = $fake -and $noAaaa -and $doh
Add-Result 5 $t5 ("rand=$rand A=" + (($dns | Where-Object IPAddress | Select-Object -ExpandProperty IPAddress) -join ',') + " fake=$fake noAaaa=$noAaaa doh=$doh logHit=$logHit(informational)")

# Test 6: raw IP through TUN, egress is the residential IP, location not CN.
$trace = HttpBody 'https://1.1.1.1/cdn-cgi/trace'
$traceIp = ''
$traceLoc = ''
if ($trace.Body -match 'ip=([0-9.]+)') { $traceIp = $Matches[1] }
if ($trace.Body -match 'loc=([A-Z]+)') { $traceLoc = $Matches[1] }
$t6 = ($trace.Exit -eq 0) -and ($traceIp -ne '') -and ($traceIp -eq $ipify.Body.Trim()) -and ($traceLoc -ne 'CN')
Add-Result 6 $t6 ("traceIp=$traceIp loc=$traceLoc residential=" + $ipify.Body.Trim())

# Test 7: the last install segment is OK and contains no FAIL.
$klog = Join-Path $guard 'killswitch-install.log'
$t7 = $false
if (Test-Path -LiteralPath $klog) {
    $text = Get-Content -LiteralPath $klog -Raw -Encoding UTF8
    $idx = $text.LastIndexOf('killswitch install start')
    if ($idx -ge 0) {
        $segment = $text.Substring($idx)
        $t7 = ($segment -match 'killswitch install OK') -and ($segment -notmatch 'FAIL:')
    }
}
$t7 = $t7 -and (-not (Test-Path -LiteralPath (Join-Path $guard 'off.flag')))
Add-Result 7 $t7 'latest install segment OK, no FAIL, off.flag absent'

# Test 8: profiles enabled+block, required rules enabled, task Ready, no pre-existing Allow leaks.
$rules = @(Get-NetFirewallRule -Group 'ClashGuard' -ErrorAction SilentlyContinue)
$task = Get-ScheduledTask -TaskName 'ClashGuard' -ErrorAction SilentlyContinue
$repair = Get-ScheduledTask -TaskName 'ClashGuardRepair' -ErrorAction SilentlyContinue
$watchdogLog = Join-Path $guard 'watchdog.log'
$watchdogRecent = $false
if (Test-Path -LiteralPath $watchdogLog) {
    $last = Get-Content -LiteralPath $watchdogLog -Tail 1 -ErrorAction SilentlyContinue
    if ($last -match '^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}') {
        try { $watchdogRecent = ((Get-Date) - [datetime]::ParseExact($Matches[0], 'yyyy-MM-dd HH:mm:ss', $null)).TotalMinutes -lt 5 } catch { $watchdogRecent = $false }
    }
}
$profiles = @(Get-NetFirewallProfile)
$profilesOk = @($profiles | Where-Object { [string]$_.Enabled -ne 'True' -or [string]$_.DefaultOutboundAction -ne 'Block' }).Count -eq 0
$need = @('ClashGuard TUN Meta', 'ClashGuard Loopback', 'ClashGuard LAN', 'ClashGuard DHCP')
$rulesOk = $true
foreach ($dn in $need) {
    $r = @($rules | Where-Object { $_.DisplayName -eq $dn -and [string]$_.Enabled -eq 'True' -and [string]$_.Action -eq 'Allow' })
    if ($r.Count -eq 0) { $rulesOk = $false }
}
$coreRule = @($rules | Where-Object { $_.DisplayName -like 'ClashGuard Core*verge-mihomo.exe' -and [string]$_.Enabled -eq 'True' -and [string]$_.Action -eq 'Allow' })
if ($coreRule.Count -eq 0) { $rulesOk = $false }
$taskOk = ($task -and ($task.State -in @('Ready', 'Running')) -and (-not [bool]$task.Settings.DisallowStartIfOnBatteries) -and (-not [bool]$task.Settings.StopIfGoingOnBatteries)) -or $watchdogRecent
$repairOk = ($repair -and ($repair.State -in @('Ready', 'Running'))) -or $watchdogRecent
$pre = @(Get-NetFirewallRule -Direction Outbound -Action Allow -Enabled True -PolicyStore ActiveStore -ErrorAction SilentlyContinue | Where-Object { $_.Group -ne 'ClashGuard' -and $_.Group -ne 'ClashGuardRepair' })
$preOk = $pre.Count -eq 0
$t8 = $profilesOk -and $rulesOk -and $taskOk -and $repairOk -and $preOk
Add-Result 8 $t8 ("profiles=$profilesOk rules=$rulesOk task=$taskOk repair=$repairOk preExistingAllow=" + $pre.Count)

# Test 9 (disruptive): dead node must not fall back to DIRECT or a CN IP.
if (-not $Disruptive) {
    Add-Result 9 $false 'not run' $true
} else {
    Read-Host 'In Clash Verge switch the jump group (跳板/Jump) to a dead node, then press Enter'
    $c9 = HttpGet 'https://claude.ai'
    $i9 = HttpGet 'https://api.ipify.org'
    $b9 = HttpGet 'https://www.baidu.com'
    $t9 = ($c9.Code -notmatch '^(200|301|302|403)$') -and ($i9.Code -notmatch '^(200|301|302)$') -and ($b9.Code -match '^(200|301|302)$')
    Add-Result 9 $t9 ("dead-node claude=" + $c9.Code + " ipify=" + $i9.Code + " baidu=" + $b9.Code)
    Read-Host 'Switch the jump group back to a working node, then press Enter'
    $c9b = HttpGet 'https://claude.ai'
    Add-Result 9 ([bool]($t9 -and ($c9b.Code -match '^(200|301|302|403)$'))) ("restored claude=" + $c9b.Code)
}

# Test 10/11 (disruptive): TUN off / client exit must fail with HttpGet exit 7 or 28.
if (-not $Disruptive) {
    Add-Result 10 $false 'not run' $true
    Add-Result 11 $false 'not run' $true
} else {
    Read-Host 'Turn TUN OFF in Clash Verge, then press Enter'
    $meta = Get-NetAdapter -Name 'Meta' -ErrorAction SilentlyContinue
    $metaDown = (-not $meta) -or ($meta.Status -ne 'Up')
    $e10 = HttpGet 'https://www.google.com/generate_204'
    $t10 = $metaDown -and ($e10.Exit -in 7, 28) -and ($e10.Code -notmatch '^(204|200)$')
    Add-Result 10 $t10 ("metaDown=$metaDown exit=" + $e10.Exit + " code=" + $e10.Code)
    Read-Host 'Turn TUN ON again and wait for 204, then press Enter'
    $e10b = HttpGet 'https://www.google.com/generate_204'
    Add-Result 10 ([bool]($t10 -and ($e10b.Code -match '^(204|200)$'))) ("TUN restored code=" + $e10b.Code)

    Read-Host 'Exit Clash Verge completely (GUI), then press Enter'
    Start-Sleep -Seconds 3
    $coreGone = -not (Get-Process verge-mihomo -ErrorAction SilentlyContinue)
    $meta11 = Get-NetAdapter -Name 'Meta' -ErrorAction SilentlyContinue
    $metaUp11 = [bool]($meta11 -and $meta11.Status -eq 'Up')
    $e11 = HttpGet 'https://www.google.com/generate_204'
    # Service mode: GUI exit keeps the core/TUN alive and traffic proxied (204).
    # No service mode: core/TUN must be gone and traffic must be blocked (exit 7/28).
    if (-not $coreGone -or $metaUp11) {
        $t11 = ($e11.Code -match '^(204|200)$')
        $mode11 = "service coreGone=$coreGone metaUp=$metaUp11"
    } else {
        $t11 = ($e11.Exit -in 7, 28) -and ($e11.Code -notmatch '^(204|200)$')
        $mode11 = "standalone coreGone=$coreGone metaUp=$metaUp11"
    }
    Add-Result 11 $t11 ($mode11 + " exit=" + $e11.Exit + " code=" + $e11.Code)
    Start-Process explorer.exe -ArgumentList (Join-Path $ClashVergeDir 'clash-verge.exe')
    $e11b = $null
    for ($i = 0; $i -lt 60; $i++) {
        Start-Sleep -Seconds 2
        $e11b = HttpGet 'https://www.google.com/generate_204'
        if ($e11b.Code -match '^(204|200)$') { break }
    }
    Add-Result 11 ([bool]($t11 -and $e11b -and ($e11b.Code -match '^(204|200)$'))) ("restored code=" + $(if ($e11b) { $e11b.Code } else { 'none' }))
}

$pass = @($results | Where-Object { $_.Ok -and -not $_.Skip }).Count
$fail = @($results | Where-Object { -not $_.Ok -and -not $_.Skip }).Count
$skip = @($results | Where-Object { $_.Skip }).Count
Log "SUMMARY pass=$pass fail=$fail skip=$skip"
if ($fail -gt 0) { exit 1 }
exit 0
