param(
    [switch]$Disruptive,
    # chain = residential SOCKS5 through a jump (dialer-proxy); direct = the
    # core dials the residential SOCKS5 itself; jump = 只用跳板, no residential yet
    # (the exit group holds only the jump group). auto accepts any and logs it.
    [ValidateSet('auto', 'chain', 'direct', 'jump')][string]$Mode = 'auto',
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
# -Retry is for checks that expect the site to answer: after a failed connection
# (curl exit not 0) wait 2 s and try once more. One dropped connection on the
# jump/residential line is not a leak and must not fail acceptance; a real block
# fails both times. Each retry is noted in $retried and shown by RetryNote.
# Tests 9-11 expect failures and call these without -Retry.
$retried = New-Object System.Collections.ArrayList
function Invoke-Curl([string[]]$curlArgs, [string]$url, [bool]$retry) {
    for ($try = 1; ; $try++) {
        $out = & "$env:SystemRoot\System32\curl.exe" @curlArgs $url 2>$null
        $exit = $LASTEXITCODE
        if ($exit -eq 0 -or -not $retry -or $try -ge 2) { break }
        [void]$retried.Add(([uri]$url).Host + ':' + $exit)
        Start-Sleep -Seconds 2
    }
    return [pscustomobject]@{ Out = $out; Exit = $exit }
}
function HttpGet($url, [switch]$Retry) {
    $r = Invoke-Curl @('--noproxy', '*', '-s', '-o', 'NUL', '-w', '%{http_code}', '--max-time', '25') $url $Retry.IsPresent
    return [pscustomobject]@{ Code = [string]$r.Out; Body = ''; Exit = $r.Exit }
}
function HttpBody($url, [switch]$Retry) {
    $r = Invoke-Curl @('--noproxy', '*', '-s', '--max-time', '25') $url $Retry.IsPresent
    return [pscustomobject]@{ Code = ''; Body = [string](@($r.Out) -join ' '); Exit = $r.Exit }
}
# The HTTP code, with curl's exit code when the request failed: "000/35".
function CodeText($r) { if ($r.Exit -ne 0) { return $r.Code + '/' + $r.Exit } return $r.Code }
# " retried=host:curlExit,..." for the retries since the last call; '' when none.
function RetryNote {
    if ($retried.Count -eq 0) { return '' }
    $note = ' retried=' + ($retried -join ',')
    $retried.Clear()
    return $note
}
function Get-ClashPipeName {
    try {
        $pipes = @([System.IO.Directory]::GetFiles('\\.\pipe\') | Where-Object { $_ -match 'verge-mihomo-' })
        if ($pipes.Count -gt 0) { return ($pipes[0] -replace '^\\\\\.\\pipe\\', '') }
    } catch { }
    return ''
}
function Start-ClashLogStream([string]$pipeName, [string]$secret) {
    $c = New-Object System.IO.Pipes.NamedPipeClientStream('.', $pipeName, [System.IO.Pipes.PipeDirection]::InOut)
    $c.Connect(3000)
    $req = "GET /logs?level=info HTTP/1.1`r`nHost: localhost`r`nAuthorization: Bearer $secret`r`nConnection: close`r`n`r`n"
    $b = [Text.Encoding]::ASCII.GetBytes($req)
    $c.Write($b, 0, $b.Length)
    $c.Flush()
    return $c
}
function Read-ClashLogStream($c, [int]$seconds) {
    $buf = New-Object byte[] 65536
    $sb = New-Object System.Text.StringBuilder
    $deadline = (Get-Date).AddSeconds($seconds)
    try { $pending = $c.BeginRead($buf, 0, $buf.Length, $null, $null) } catch { return '' }
    while ((Get-Date) -lt $deadline) {
        if ($pending.AsyncWaitHandle.WaitOne(300)) {
            try { $n = $c.EndRead($pending) } catch { break }
            if ($n -le 0) { break }
            [void]$sb.Append([Text.Encoding]::UTF8.GetString($buf, 0, $n))
            try { $pending = $c.BeginRead($buf, 0, $buf.Length, $null, $null) } catch { break }
        }
    }
    return $sb.ToString()
}
function Get-ConnEvidence([string]$text, [string]$hostPattern) {
    $out = @()
    foreach ($line in ($text -split "`n")) {
        if ($line -notmatch '"payload"') { continue }
        try { $o = $line | ConvertFrom-Json } catch { continue }
        $p = [string]$o.payload
        if ($p -notmatch [regex]::Escape($hostPattern)) { continue }
        $m = [regex]::Match($p, '-->\s*([^:\s]+):\d+\s+match\s+(.+?)\s+using\s+(.+)$')
        if ($m.Success) {
            $out += [pscustomobject]@{ Host = $m.Groups[1].Value; Rule = $m.Groups[2].Value; Chain = $m.Groups[3].Value }
        }
    }
    return $out
}
# The member a select group is using now ("now" of GET /proxies/<group>); '' when unknown.
function Get-ClashNow([string]$pipeName, [string]$secret, [string]$group) {
    try {
        $c = New-Object System.IO.Pipes.NamedPipeClientStream('.', $pipeName, [System.IO.Pipes.PipeDirection]::InOut)
        $c.Connect(3000)
        $req = "GET /proxies/" + [uri]::EscapeDataString($group) + " HTTP/1.1`r`nHost: localhost`r`nAuthorization: Bearer $secret`r`nConnection: close`r`n`r`n"
        $b = [Text.Encoding]::ASCII.GetBytes($req)
        $c.Write($b, 0, $b.Length)
        $c.Flush()
        $text = Read-ClashLogStream $c 3
        $c.Dispose()
        $m = [regex]::Match($text, '"now"\s*:\s*("(?:[^"\\]|\\.)*")')
        if ($m.Success) { return [string]($m.Groups[1].Value | ConvertFrom-Json) }
    } catch { }
    return ''
}

Log 'acceptance start'

# Test 1: rule mode, TUN on, auto-launch working, IPv6 off, strict-route, mixed, hijack.
$vy = Get-Content (Join-Path $verge 'verge.yaml') -Raw -Encoding UTF8
$cfg = Get-Content (Join-Path $verge 'clash-verge.yaml') -Raw -Encoding UTF8
$clashPipe = Get-ClashPipeName
$clashSecret = ''
if ($cfg) { $clashSecret = [regex]::Match($cfg, '(?m)^secret:\s*"?([^"\r\n]+)').Groups[1].Value.Trim() }
$runKey = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -ErrorAction SilentlyContinue
$autoRun = $false
$autoValue = if ($runKey) { $runKey.'Clash Verge' } else { $null }
if ($autoValue) {
    $exe = ($autoValue -replace '"', '').Trim()
    $autoRun = Test-Path -LiteralPath $exe
}
$autoTask = @(Get-ScheduledTask -ErrorAction SilentlyContinue | Where-Object { $_.TaskName -match 'Clash Verge' -and $_.State -eq 'Ready' }).Count -gt 0
$auto = $autoRun -or $autoTask
$ruleMode = $cfg -match '(?m)^mode:\s*rule\s*$'
$topIpv6 = $cfg -match '(?m)^ipv6:\s*false\s*$'
$dnsIpv6 = $cfg -match '(?ms)^dns:\s*$.*?^\s+ipv6:\s*false\s*$'
$tunEnable = $cfg -match '(?ms)^tun:\s*$.*?^\s+enable:\s*true\s*$'
$strict = $cfg -match 'strict-route:\s*true'
$stack = $cfg -match 'stack:\s*mixed'
$hijack = $cfg -match 'dns-mode:\s*hijack'
$t1 = ($vy -match 'enable_tun_mode:\s*true') -and ($vy -match 'enable_auto_launch:\s*true') -and $auto -and
      $ruleMode -and $topIpv6 -and $dnsIpv6 -and $tunEnable -and $strict -and $stack -and $hijack
Add-Result 1 $t1 ("mode=$ruleMode auto=$auto ipv6=$topIpv6 dnsIpv6=$dnsIpv6 tun=$tunEnable strict=$strict stack=$stack hijack=$hijack")

# Test 2: last rule is MATCH -> one group; that group holds one or more proxies
# and no DIRECT; each is a SOCKS5. Several residentials only in a select group
# (one in use, the IP never changes by itself), all taking the same way out.
# Chained mode: routed through a jump (dialer-proxy). Direct mode: no
# dialer-proxy. -Mode chain|direct makes the detected mode part of the check.
# The group the residentials dial through may also be a member: that is the
# node manager's 「只用跳板」 option (本机 → 跳板 → 网站), and a deploy without a
# residential has only that member (the jump group holding the Dead node of
# test 9). Using it passes with a note: sites then see the jump's IP.
# Group/proxy names are not hardcoded, so both the Chinese profile and the
# English config/guard*.example.yaml pass.
$prof = $cfg
$rulesBlock = ($prof -split '(?m)^rules:')[1]
$lastRule = (($rulesBlock -split "`n") | Where-Object { $_ -match '\S' } | Select-Object -Last 1).Trim()
$lastRule = ($lastRule -replace '^\s*-\s*', '').Trim()
$matchTarget = ''
if ($lastRule -match '^MATCH,\s*(.+)$') { $matchTarget = $Matches[1].Trim().Trim('"') }
$groupBlock = ($prof -split 'proxy-groups:')[1] -split 'rule-providers:' | Select-Object -First 1
# One "- name: X" item up to the next one; the exact name, so "Res" does not match "Res-2".
function Get-YamlEntry([string]$block, [string]$name) {
    return [regex]::Match($block, '(?m)name:\s*["'']?' + [regex]::Escape($name) + '["'']?[ \t]*\r?$[\s\S]*?(?=\n\s*- name:|\z)').Value
}
$ov = ''
$groupProxies = @()
if ($matchTarget) {
    $ov = Get-YamlEntry $groupBlock $matchTarget
    $proxiesBlock = [regex]::Match($ov, 'proxies:\s*([\s\S]*?)(?=\n\s*[a-z-]+:|\z)').Groups[1].Value
    $groupProxies = @($proxiesBlock -split "`n" | Where-Object { $_ -match '^\s*-\s*' } | ForEach-Object { ($_ -replace '^\s*-\s*', '').Trim().Trim('"') })
}
$allProxies = ($prof -split '(?m)^proxies:')[1] -split '(?m)^proxy-groups:' | Select-Object -First 1
# 「只用跳板」: a member that is the proxy group some residential member dials through.
$jumpGroup = ''
foreach ($m in $groupProxies) {
    $d = [regex]::Match((Get-YamlEntry $allProxies $m), '(?m)^\s*dialer-proxy:\s*["'']?([^"''\r\n]+?)["'']?\s*$').Groups[1].Value
    if ($d -and $d -ne 'DIRECT' -and $d -in $groupProxies -and (Get-YamlEntry $groupBlock $d)) { $jumpGroup = $d; break }
}
# No residential yet: the one member is a group (not a proxy) with the dead node 127.0.0.1:1 in it.
if (-not $jumpGroup -and $groupProxies.Count -eq 1 -and -not (Get-YamlEntry $allProxies $groupProxies[0])) {
    $jg = Get-YamlEntry $groupBlock $groupProxies[0]
    $jgBlock = [regex]::Match($jg, 'proxies:\s*([\s\S]*?)(?=\n\s*[a-z-]+:|\z)').Groups[1].Value
    foreach ($x in @($jgBlock -split "`n" | Where-Object { $_ -match '^\s*-\s*' } | ForEach-Object { ($_ -replace '^\s*-\s*', '').Trim().Trim('"') })) {
        $xe = Get-YamlEntry $allProxies $x
        if ($xe -match '(?m)^\s*server:\s*"?127\.0\.0\.1"?\s*$' -and $xe -match '(?m)^\s*port:\s*1\s*$') { $jumpGroup = $groupProxies[0]; break }
    }
}
$noResidential = $jumpGroup -and $groupProxies.Count -eq 1 -and $groupProxies[0] -eq $jumpGroup
$resOk = $noResidential -or @($groupProxies | Where-Object { $_ -ne $jumpGroup }).Count -ge 1
$resModes = @()
foreach ($resName in $groupProxies) {
    if ($resName -eq $jumpGroup) { continue }
    $resEntry = if ($resName -in 'DIRECT', 'REJECT', 'REJECT-DROP', 'PASS') { '' } else { Get-YamlEntry $allProxies $resName }
    $dialerDirect = $resEntry -match '(?m)^\s*dialer-proxy:\s*"?DIRECT"?\s*$'
    if (-not $resEntry -or $resEntry -notmatch 'type:\s*"?socks5' -or $dialerDirect) { $resOk = $false }
    $resModes += $(if ($resEntry -match '(?m)^\s*dialer-proxy:') { 'chain' } else { 'direct' })
}
$selectOk = ($groupProxies.Count -le 1) -or ($ov -match '(?m)^\s*type:\s*"?select')
$sameWay = @($resModes | Select-Object -Unique).Count -le 1
$exitMode = if ($noResidential) { 'jump' } elseif ($resModes.Count -gt 0) { $resModes[0] } else { 'direct' }
$modeOk = ($Mode -eq 'auto') -or ($Mode -eq $exitMode)
$inUse = if ($clashPipe -and $matchTarget -and $groupProxies.Count -gt 1) { Get-ClashNow $clashPipe $clashSecret $matchTarget } else { '' }
$jumpOnlyInUse = $jumpGroup -and (($inUse -eq $jumpGroup) -or $noResidential)
$t2 = ($matchTarget -ne '') -and $resOk -and $selectOk -and $sameWay -and $modeOk
Add-Result 2 $t2 ("lastRule=" + $lastRule + " proxies=" + ($groupProxies -join ',') + " mode=$exitMode expected=$Mode" +
    $(if ($groupProxies.Count -gt 1) { " select=$selectOk sameWay=$sameWay" } else { '' }) +
    $(if ($jumpGroup) { " jumpOnlyOption=$jumpGroup" } else { '' }) +
    $(if ($inUse) { " inUse=$inUse" } else { '' }) +
    $(if ($jumpOnlyInUse) { ' (直连, jump only: sites see the jump''s IP, not a residential; add or pick one under 管理节点 for 链式代理)' } else { '' }))

# Test 3: domestic direct, myip shows a China address; core log proves DIRECT.
$lc3 = if ($clashPipe) { Start-ClashLogStream $clashPipe $clashSecret } else { $null }
$myip = HttpBody 'https://myip.ipip.net' -Retry
$baidu = HttpGet 'https://www.baidu.com' -Retry
$bili = HttpGet 'https://www.bilibili.com' -Retry
$ev3 = if ($lc3) { $t = Read-ClashLogStream $lc3 5; $lc3.Dispose(); $t } else { '' }
$eBaidu = @(Get-ConnEvidence $ev3 'www.baidu.com')
$log3 = (-not $clashPipe) -or (($eBaidu.Count -gt 0) -and ($eBaidu[0].Chain -match 'DIRECT'))
$t3 = ($myip.Body -match '中国') -and ($baidu.Code -match '^(200|301|302)$') -and ($bili.Code -match '^(200|301|302)$') -and $log3
Add-Result 3 $t3 ("myip=" + ($myip.Body -replace '\s+', ' ').Trim() + " baidu=" + (CodeText $baidu) + " bili=" + (CodeText $bili) + " log=" + $(if ($eBaidu.Count) { $eBaidu[0].Rule + '->' + $eBaidu[0].Chain } else { 'n/a' }) + (RetryNote))

# Test 4: overseas endpoints all share one exit IP (residential, or the jump with 只用跳板), outside CN/HK/MO.
$lc4 = if ($clashPipe) { Start-ClashLogStream $clashPipe $clashSecret } else { $null }
$ipify = HttpBody 'https://api.ipify.org' -Retry
$ipinfoIp = HttpBody 'https://ipinfo.io/ip' -Retry
$ipinfoCountry = HttpBody 'https://ipinfo.io/country' -Retry
$httpbin = HttpBody 'https://httpbin.org/ip' -Retry
$claude = HttpGet 'https://claude.ai' -Retry
$statsig = HttpGet 'https://statsig.com' -Retry
$gtm = HttpGet 'https://www.googletagmanager.com' -Retry
$ev4 = if ($lc4) { $t = Read-ClashLogStream $lc4 5; $lc4.Dispose(); $t } else { '' }
$eClaude = @(Get-ConnEvidence $ev4 'claude.ai')
$eIpinfo = @(Get-ConnEvidence $ev4 'ipinfo.io')
$log4 = (-not $clashPipe) -or (($eClaude.Count -gt 0) -and ($eClaude[0].Chain -match [regex]::Escape($matchTarget)) -and ($eIpinfo.Count -gt 0) -and ($eIpinfo[0].Chain -match [regex]::Escape($matchTarget)))
$ips = @()
foreach ($x in @($ipify.Body, $ipinfoIp.Body, $httpbin.Body)) { if ($x -match '(\d+\.\d+\.\d+\.\d+)') { $ips += $Matches[1] } }
$same = ($ips.Count -eq 3) -and (($ips | Select-Object -Unique).Count -eq 1)
$country = ($ipinfoCountry.Body -replace '\s+', '').Trim()
$bad = ($country -eq '') -or ($country -in @('CN', 'HK', 'MO'))
$t4 = $same -and (-not $bad) -and ($claude.Code -match '^(200|301|302|403)$') -and ($statsig.Code -match '^(200|301|302|403)$') -and ($gtm.Code -match '^(200|301|302|400|403|404)$') -and $log4
Add-Result 4 $t4 ("ips=" + ($ips -join ',') + " country=$country claude=" + (CodeText $claude) + " statsig=" + (CodeText $statsig) + " gtm=" + (CodeText $gtm) + " log=" + $(if ($eClaude.Count) { $eClaude[0].Rule + '->' + $eClaude[0].Chain } else { 'n/a' }) + (RetryNote))

# Test 5: DNS is fake-ip, no AAAA, DoH via 海外出口, random name hits the core log.
Clear-DnsClientCache -ErrorAction SilentlyContinue
$rand = 't' + ([guid]::NewGuid().ToString('N').Substring(0, 8)) + '.example.com'
$dns = Resolve-DnsName $rand -Type A -ErrorAction SilentlyContinue
$aaaa = Resolve-DnsName $rand -Type AAAA -ErrorAction SilentlyContinue
$fake = @($dns | Where-Object { $_.IPAddress -like '198.18.*' }).Count -gt 0
$noAaaa = @($aaaa | Where-Object IPAddress).Count -eq 0
$doh = $cfg -match 'https://1\.1\.1\.1/dns-query#'
# Core log evidence for the DNS transport: the DoH query to 1.1.1.1 must go
# through the overseas group, not DIRECT. (This core does not log per-domain
# DNS queries even at debug level, so the DoH connection is the evidence.)
$lc5 = if ($clashPipe) { Start-ClashLogStream $clashPipe $clashSecret } else { $null }
$dohResp = & "$env:SystemRoot\System32\curl.exe" --noproxy '*' -s --max-time 20 -H 'accept: application/dns-json' ("https://1.1.1.1/dns-query?name=" + $rand + '&type=A')
$ev5 = if ($lc5) { $t = Read-ClashLogStream $lc5 5; $lc5.Dispose(); $t } else { '' }
$eDoh = @(Get-ConnEvidence $ev5 '1.1.1.1')
$dohOk = ((@($dohResp) -join ' ') -match '"Status"\s*:\s*[03]')
$log5 = (-not $clashPipe) -or (($eDoh.Count -gt 0) -and ($eDoh[0].Chain -notmatch 'DIRECT'))
$t5 = $fake -and $noAaaa -and $doh -and $dohOk -and $log5
Add-Result 5 $t5 ("rand=$rand A=" + (($dns | Where-Object IPAddress | Select-Object -ExpandProperty IPAddress) -join ',') + " fake=$fake noAaaa=$noAaaa doh=$doh dohStatus=$dohOk log=" + $(if ($eDoh.Count) { $eDoh[0].Rule + '->' + $eDoh[0].Chain } else { 'n/a' }))

# Test 6: raw IP through TUN, egress is the overseas exit IP (the residential, or the jump with 只用跳板), location not CN.
$lc6 = if ($clashPipe) { Start-ClashLogStream $clashPipe $clashSecret } else { $null }
$trace = HttpBody 'https://1.1.1.1/cdn-cgi/trace' -Retry
$ev6 = if ($lc6) { $t = Read-ClashLogStream $lc6 5; $lc6.Dispose(); $t } else { '' }
$eTrace = @(Get-ConnEvidence $ev6 '1.1.1.1')
$log6 = (-not $clashPipe) -or (($eTrace.Count -gt 0) -and ($eTrace[0].Chain -notmatch 'DIRECT'))
$traceIp = ''
$traceLoc = ''
if ($trace.Body -match 'ip=([0-9.]+)') { $traceIp = $Matches[1] }
if ($trace.Body -match 'loc=([A-Z]+)') { $traceLoc = $Matches[1] }
$t6 = ($trace.Exit -eq 0) -and ($traceIp -ne '') -and ($traceIp -eq $ipify.Body.Trim()) -and ($traceLoc -ne 'CN') -and $log6
Add-Result 6 $t6 ("traceIp=$traceIp loc=$traceLoc residential=" + $ipify.Body.Trim() + " log=" + $(if ($eTrace.Count) { $eTrace[0].Rule + '->' + $eTrace[0].Chain } else { 'n/a' }) + (RetryNote))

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

# Test 8: every WFP filter is in place (read without admin: each has a fixed key), a connection
# bound to the physical adapter (getting around the TUN) is refused by a filter, and both
# watchdog tasks are Ready. Leftover rules of the old Windows Firewall kill switch are listed.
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
$wfp = 'unknown'
$wfpOk = $false
$bypass = 'not run'
$bypassOk = $false
try {
    if (-not ('ClashGuardWfp.Guard' -as [type])) { Add-Type -Path (Join-Path $PSScriptRoot 'wfp.cs') }
    $ws = [ClashGuardWfp.Guard]::Read()
    $wfp = $ws.ToString()
    $wfpOk = $ws.On -and $ws.Filters -eq $ws.Slots -and $ws.BootFilters -eq $ws.Slots -and $ws.DirectFilters -eq $ws.DirectBootFilters
    $bypass = [ClashGuardWfp.Guard]::ProbeBypass(5000)
    $bypassOk = $bypass.StartsWith('blocked')
} catch { $wfp = 'error: ' + $_.Exception.Message }
$taskOk = ($task -and ($task.State -in @('Ready', 'Running')) -and (-not [bool]$task.Settings.DisallowStartIfOnBatteries) -and (-not [bool]$task.Settings.StopIfGoingOnBatteries)) -or $watchdogRecent
$repairOk = ($repair -and ($repair.State -in @('Ready', 'Running'))) -or $watchdogRecent
$oldRules = @(Get-NetFirewallRule -Group 'ClashGuard' -ErrorAction SilentlyContinue).Count
$t8 = $wfpOk -and $bypassOk -and $taskOk -and $repairOk
Add-Result 8 $t8 ("wfp=[" + $wfp + "] bypass=[" + $bypass + "] task=$taskOk repair=$repairOk oldFirewallRules=$oldRules")

# Test 12 (runs here, before the disruptive 9-11): UDP never leaves with the real IP.
# The residential SOCKS5 is TCP only. The core skips a rule whose proxy cannot carry UDP
# and, past the last rule, sends the packet DIRECT; the profile's UDP rules refuse
# overseas UDP instead. A STUN server reports the address it sees, which is what WebRTC
# hands a web page:
#   STUN in China (DIRECT by design) is the control: UDP works, and it shows the real IP.
#   Overseas STUN, by name (fake-ip) and by its real address, and with the socket pinned
#   to the physical adapter (a program getting around the TUN): no answer, or the
#   residential exit. Never the real IP or any other address.
#   IPv6 straight to an overseas STUN server (the TUN is IPv4 only): no answer at all.
#   The browsers' WebRTC settings (set by deploy.ps1) are in place: the Chrome and Edge
#   policies, and relay_only in every Firefox profile of this user.
$stunLib = Join-Path $PSScriptRoot 'stun.ps1'
if (-not (Test-Path -LiteralPath $stunLib)) {
    Add-Result 12 $false 'scripts\stun.ps1 missing' $true
} else {
    . $stunLib
    $browserLib = Join-Path $PSScriptRoot 'browsers.ps1'
    if (Test-Path -LiteralPath $browserLib) { . $browserLib } else {
        function Get-FirefoxProfiles([string]$AppData) { return @() }
        function Test-FirefoxRelayOnly([string]$ProfileDir) { return $false }
    }
    # Real addresses come from DoH through the overseas exit: the system resolver gives fake-ips.
    function Resolve-Doh([string]$name, [string]$type) {
        $j = & "$env:SystemRoot\System32\curl.exe" --noproxy '*' -s --max-time 15 -H 'accept: application/dns-json' ("https://1.1.1.1/dns-query?name=$name&type=$type") 2>$null
        $want = if ($type -eq 'AAAA') { 28 } else { 1 }
        try { return @(((@($j) -join '') | ConvertFrom-Json).Answer | Where-Object { $_.type -eq $want } | ForEach-Object { [string]$_.data })[0] } catch { return $null }
    }
    $real12 = @()
    if ($myip.Body -match '(\d+\.\d+\.\d+\.\d+)') { $real12 += $Matches[1] }
    $dom12 = @('stun.miwifi.com:3478', 'stun.qq.com:3478', 'stun.chat.bilibili.com:3478' | ForEach-Object { Invoke-StunQuery -Server $_ })
    $real12 += @($dom12 | Where-Object { $_.Mapped } | ForEach-Object { $_.Mapped })
    $res12 = if ($ipify.Body.Trim() -match '^\d+\.\d+\.\d+\.\d+$') { $ipify.Body.Trim() } else { '' }
    $probes12 = @()
    foreach ($srv in 'stun.l.google.com:19302', 'stun.cloudflare.com:3478') {
        $probes12 += (Invoke-StunQuery -Server $srv | Add-Member -NotePropertyName Via -NotePropertyValue 'tun' -PassThru)
    }
    $cfA = Resolve-Doh 'stun.cloudflare.com' 'A'
    $bypass12 = 'n/a'
    if ($cfA) {
        $cfIp = [System.Net.IPAddress]::Parse($cfA)
        $probes12 += (Invoke-StunQuery -Address $cfIp -Port 3478 | Add-Member -NotePropertyName Via -NotePropertyValue 'tun-ip' -PassThru)
        # The physical adapter: up, an IPv4 default gateway, not the TUN.
        $nic = $null
        foreach ($n in [System.Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces()) {
            if ([string]$n.OperationalStatus -ne 'Up' -or $n.Name -eq 'Meta' -or [string]$n.NetworkInterfaceType -in 'Loopback', 'Tunnel') { continue }
            $ipp = $n.GetIPProperties()
            $gw = @($ipp.GatewayAddresses | Where-Object { $_.Address.AddressFamily -eq 'InterNetwork' -and $_.Address.ToString() -ne '0.0.0.0' })
            $a4 = @($ipp.UnicastAddresses | Where-Object { $_.Address.AddressFamily -eq 'InterNetwork' })
            if ($gw.Count -gt 0 -and $a4.Count -gt 0) { $nic = [pscustomobject]@{ Ip = $a4[0].Address; Index = $ipp.GetIPv4Properties().Index }; break }
        }
        if ($nic) {
            $probes12 += (Invoke-StunQuery -Address $cfIp -Port 3478 -Bind $nic.Ip -IfIndex $nic.Index | Add-Member -NotePropertyName Via -NotePropertyValue 'bypass' -PassThru)
        } else { $bypass12 = 'no-adapter' }
    }
    # IPv6: only when an adapter has a global address (2000::/3).
    $v6 = 'no-ipv6'
    foreach ($n in [System.Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces()) {
        if ([string]$n.OperationalStatus -ne 'Up' -or $n.Name -eq 'Meta' -or [string]$n.NetworkInterfaceType -in 'Loopback', 'Tunnel') { continue }
        foreach ($u in $n.GetIPProperties().UnicastAddresses) {
            if ($u.Address.AddressFamily -eq 'InterNetworkV6' -and (($u.Address.GetAddressBytes()[0] -band 0xE0) -eq 0x20)) { $v6 = 'has-ipv6' }
        }
    }
    if ($v6 -eq 'has-ipv6') {
        $gA6 = Resolve-Doh 'stun.l.google.com' 'AAAA'
        if ($gA6) {
            $q6 = Invoke-StunQuery -Address ([System.Net.IPAddress]::Parse($gA6)) -Port 19302
            $v6 = if ($q6.Mapped) { 'ANSWERED:' + $q6.Mapped } else { $q6.Error }
        } else { $v6 = 'no-aaaa' }
    }
    $chrome = (Get-ItemProperty 'HKLM:\SOFTWARE\Policies\Google\Chrome' -Name WebRtcIPHandling -ErrorAction SilentlyContinue).WebRtcIPHandling
    $edge = (Get-ItemProperty 'HKLM:\SOFTWARE\Policies\Microsoft\Edge' -Name WebRtcLocalhostIpHandling -ErrorAction SilentlyContinue).WebRtcLocalhostIpHandling
    $ffProfiles = @(Get-FirefoxProfiles $env:APPDATA)
    $ffSet = @($ffProfiles | Where-Object { Test-FirefoxRelayOnly $_ }).Count
    $policyOk = $chrome -eq 'disable_non_proxied_udp' -and $edge -eq 'disable_non_proxied_udp' -and $ffSet -eq $ffProfiles.Count
    $leaks12 = @($probes12 | Where-Object { $_.Mapped -and (($_.Mapped -in $real12) -or ($res12 -and $_.Mapped -ne $res12)) })
    $control12 = @($dom12 | Where-Object { $_.Mapped }).Count
    $answered12 = @($probes12 | Where-Object { $_.Mapped }).Count
    $seen = @($probes12 | ForEach-Object {
        $_.Via + '=' + $(if (-not $_.Mapped) { $_.Error } elseif ($_.Mapped -in $real12) { $_.Mapped + '(REAL-IP)' } elseif ($_.Mapped -eq $res12) { 'residential' } else { $_.Mapped + '(not-residential)' })
    })
    if ($bypass12 -ne 'n/a') { $seen += "bypass=$bypass12" }
    $detail12 = "domestic=$control12/" + $dom12.Count + ' ' + ($seen -join ' ') + " ipv6=$v6 chromePolicy=" + $(if ($chrome) { $chrome } else { 'none' }) + " edgePolicy=" + $(if ($edge) { $edge } else { 'none' }) + " firefoxRelayOnly=$ffSet/" + $ffProfiles.Count
    if ($leaks12.Count -gt 0) { $detail12 += ' (overseas UDP left DIRECT: profile lacks the UDP rules? open 管理节点, 保存并生效)' }
    if ($leaks12.Count -gt 0 -or $v6 -like 'ANSWERED*' -or -not $policyOk) {
        Add-Result 12 $false $detail12
    } elseif ($control12 -eq 0 -and $answered12 -eq 0) {
        Add-Result 12 $false ($detail12 + ' (no STUN server answered at all, not even in China: cannot tell)') $true
    } else {
        Add-Result 12 $true $detail12
    }
}

# Test 9 (disruptive): dead node must not fall back to DIRECT or a CN IP.
if (-not $Disruptive) {
    Add-Result 9 $false 'not run' $true
} elseif ($exitMode -eq 'direct') {
    # Direct mode has no jump group to switch to a dead node; disruptive.ps1
    # simulates the dead residential with a temporary firewall Block instead.
    Add-Result 9 $false 'direct mode: run scripts\disruptive.ps1 -Only 9 as admin' $true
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
