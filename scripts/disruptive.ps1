param(
    [ValidateSet('all', '9', '10', '11')][string]$Only = 'all',
    [string]$JumpGroup = '跳板',
    [string]$DeadNode = '死节点',
    [string]$ClashVergeDir = 'C:\Program Files\Clash Verge',
    [string]$LogPath = (Join-Path $PSScriptRoot 'disruptive.log')
)
$ErrorActionPreference = 'Continue'
function Find-ExeDir([string]$exe, [string[]]$candidates) {
    $n = [IO.Path]::GetFileNameWithoutExtension($exe)
    $p = Get-Process -Name $n -ErrorAction SilentlyContinue | Where-Object { $_.Path } | Select-Object -First 1
    if ($p) { return (Split-Path -Parent $p.Path) }
    foreach ($c in $candidates) { if (Test-Path -LiteralPath (Join-Path $c $exe)) { return $c } }
    return ''
}
if (-not (Test-Path -LiteralPath (Join-Path $ClashVergeDir 'clash-verge.exe'))) {
    $d = Find-ExeDir 'clash-verge.exe' @(
        (Join-Path $env:ProgramFiles 'Clash Verge'),
        (Join-Path $env:LOCALAPPDATA 'Programs\Clash Verge'),
        'D:\Clash Verge'
    )
    if ($d) { $ClashVergeDir = $d }
}
function Log($m) {
    $line = (Get-Date -Format 'HH:mm:ss') + ' ' + $m
    $line | Out-File $LogPath -Append -Encoding utf8
    Write-Host $line
}
function Test-Admin {
    return ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}
function Get-PipeInfo {
    $dir = Join-Path $env:APPDATA 'io.github.clash-verge-rev.clash-verge-rev'
    $cfg = Get-Content (Join-Path $dir 'clash-verge.yaml') -Raw -Encoding UTF8
    $script:secret = [regex]::Match($cfg, '(?m)^secret:\s*"?([^"\r\n]+)').Groups[1].Value.Trim()
    $pipes = @([System.IO.Directory]::GetFiles('\\.\pipe\') | Where-Object { $_ -match 'verge-mihomo-' })
    if ($pipes.Count -gt 0) { $script:pipeName = $pipes[0] -replace '^\\\\\.\\pipe\\', '' }
}
function Invoke-Pipe([string]$path, [string]$method = 'GET', [string]$body = '') {
    if (-not $script:pipeName) { return [pscustomobject]@{ Status = ''; Body = '' } }
    $c = New-Object System.IO.Pipes.NamedPipeClientStream('.', $script:pipeName, [System.IO.Pipes.PipeDirection]::InOut)
    $c.Connect(5000)
    $bodyBytes = [Text.Encoding]::UTF8.GetBytes($body)
    $head = "$method $path HTTP/1.1`r`nHost: localhost`r`nAuthorization: Bearer $($script:secret)`r`nConnection: close`r`n"
    if ($bodyBytes.Length -gt 0) { $head += "Content-Type: application/json`r`nContent-Length: $($bodyBytes.Length)`r`n" }
    $head += "`r`n"
    $reqBytes = [Text.Encoding]::UTF8.GetBytes($head)
    $c.Write($reqBytes, 0, $reqBytes.Length)
    if ($bodyBytes.Length -gt 0) { $c.Write($bodyBytes, 0, $bodyBytes.Length) }
    $c.Flush()
    $ms = New-Object System.IO.MemoryStream
    $buf = New-Object byte[] 65536
    while (($n = $c.Read($buf, 0, $buf.Length)) -gt 0) { $ms.Write($buf, 0, $n) }
    $c.Dispose()
    $bytes = $ms.ToArray()
    $headerEnd = -1
    for ($i = 0; $i -le $bytes.Length - 4; $i++) {
        if ($bytes[$i] -eq 13 -and $bytes[$i + 1] -eq 10 -and $bytes[$i + 2] -eq 13 -and $bytes[$i + 3] -eq 10) { $headerEnd = $i; break }
    }
    if ($headerEnd -lt 0) { return [pscustomobject]@{ Status = ''; Body = '' } }
    $header = [Text.Encoding]::ASCII.GetString($bytes, 0, $headerEnd)
    $pos = $headerEnd + 4
    if ($header -notmatch 'Transfer-Encoding:\s*chunked') {
        return [pscustomobject]@{ Status = (($header -split "`r`n")[0]); Body = [Text.Encoding]::UTF8.GetString($bytes, $pos, $bytes.Length - $pos) }
    }
    $out = New-Object System.IO.MemoryStream
    while ($pos -lt $bytes.Length) {
        $lineEnd = -1
        for ($i = $pos; $i -le $bytes.Length - 2; $i++) {
            if ($bytes[$i] -eq 13 -and $bytes[$i + 1] -eq 10) { $lineEnd = $i; break }
        }
        if ($lineEnd -lt 0) { break }
        $lenHex = [Text.Encoding]::ASCII.GetString($bytes, $pos, $lineEnd - $pos).Trim()
        if (-not $lenHex) { break }
        $len = [Convert]::ToInt32($lenHex, 16)
        if ($len -eq 0) { break }
        $start = $lineEnd + 2
        if ($start + $len -gt $bytes.Length) { break }
        $out.Write($bytes, $start, $len)
        $pos = $start + $len + 2
    }
    return [pscustomobject]@{ Status = (($header -split "`r`n")[0]); Body = [Text.Encoding]::UTF8.GetString($out.ToArray()) }
}
function Get-Curl([string]$url) {
    $code = & "$env:SystemRoot\System32\curl.exe" --noproxy '*' -s -o NUL -w '%{http_code}' --max-time 20 $url 2>$null
    return [pscustomobject]@{ Code = [string]$code; Exit = $LASTEXITCODE }
}
function Wait-Egress([string]$url, [int]$seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        $r = Get-Curl $url
        if ($r.Code -match '^(204|200)$') { return $true }
        Start-Sleep -Seconds 2
    }
    return $false
}

function Test-11 {
    Log 'TEST11 start'
    $gui = Get-Process clash-verge -ErrorAction SilentlyContinue
    if ($gui) { $gui | Stop-Process -Force -ErrorAction SilentlyContinue }
    Start-Sleep -Seconds 3
    $core = Get-Process verge-mihomo -ErrorAction SilentlyContinue
    $meta = Get-NetAdapter -Name 'Meta' -ErrorAction SilentlyContinue
    $metaUp = [bool]($meta -and $meta.Status -eq 'Up')
    $e = Get-Curl 'https://www.google.com/generate_204'
    $pass = (([bool]$core) -or $metaUp) -and ($e.Code -match '^(204|200)$')
    Log ('TEST11 ' + $(if ($pass) { 'PASS' } else { 'FAIL' }) + ' core=' + [bool]$core + ' metaUp=' + $metaUp + ' code=' + $e.Code + ' exit=' + $e.Exit)
    Start-Process explorer.exe -ArgumentList (Join-Path $ClashVergeDir 'clash-verge.exe')
    $ok = Wait-Egress 'https://www.google.com/generate_204' 60
    Log ('TEST11 restored=' + $ok)
    return $pass
}

function Test-9 {
    Log 'TEST9 start'
    if (-not $script:pipeName) { Log 'TEST9 SKIP no pipe'; return $false }
    # Accept both the Chinese (跳板/死节点) and the English example profile
    # (Jump/Dead) names, so a fresh machine needs no extra parameters.
    $r = $null
    $gpath = ''
    foreach ($g in @($JumpGroup, '跳板', 'Jump') | Select-Object -Unique) {
        $try = Invoke-Pipe ('/proxies/' + $g)
        if ($try.Status -match '200') { $r = $try; $gpath = '/proxies/' + $g; break }
    }
    if (-not $r) { Log ('TEST9 SKIP jump group not found (tried ' + $JumpGroup + '/跳板/Jump)'); return $false }
    $j = $r.Body | ConvertFrom-Json
    $dead = ''
    foreach ($d in @($DeadNode, '死节点', 'Dead') | Select-Object -Unique) {
        if (@($j.all) -contains $d) { $dead = $d; break }
    }
    if (-not $dead) { Log 'TEST9 SKIP no dead node in the jump group; add a socks5 127.0.0.1:1 node named Dead (see config/guard.example.yaml)'; return $false }
    $now = [string]$j.now
    $restore = $now
    if ($now -eq $dead) {
        $alts = @($j.all | Where-Object { $_ -ne $dead })
        if ($alts.Count -gt 0) { $restore = [string]$alts[0] }
    }
    Log ('TEST9 now_len=' + $now.Length + ' restore_len=' + $restore.Length)
    $pass = $false
    try {
        $put = Invoke-Pipe $gpath 'PUT' ('{"name":"' + $dead + '"}')
        Log ('TEST9 switch status=' + $put.Status)
        Start-Sleep -Seconds 2
        $c = Get-Curl 'https://claude.ai'
        $i = Get-Curl 'https://api.ipify.org'
        $b = Get-Curl 'https://www.baidu.com'
        $pass = ($c.Code -notmatch '^(200|301|302|403)$') -and ($i.Code -notmatch '^(200|301|302)$') -and ($b.Code -match '^(200|301|302)$')
        Log ('TEST9 ' + $(if ($pass) { 'PASS' } else { 'FAIL' }) + ' claude=' + $c.Code + ' ipify=' + $i.Code + ' baidu=' + $b.Code)
    } finally {
        if ($restore) {
            $put2 = Invoke-Pipe $gpath 'PUT' ('{"name":"' + $restore + '"}')
            Log ('TEST9 restore status=' + $put2.Status)
        }
        $ok = Wait-Egress 'https://www.google.com/generate_204' 90
        Log ('TEST9 restored=' + $ok)
    }
    return $pass
}

function Test-10 {
    Log 'TEST10 start'
    if (-not (Test-Admin)) { Log 'TEST10 SKIP not admin'; return $false }
    $svc = Get-Service clash_verge_service -ErrorAction SilentlyContinue
    if (-not $svc) { Log 'TEST10 SKIP no service'; return $false }
    Stop-Service -Name $svc.Name -Force -ErrorAction SilentlyContinue
    $down = $false
    for ($i = 0; $i -lt 30; $i++) {
        Start-Sleep -Seconds 1
        $m = Get-NetAdapter -Name 'Meta' -ErrorAction SilentlyContinue
        if (-not $m -or $m.Status -ne 'Up') { $down = $true; break }
    }
    $e = Get-Curl 'https://www.google.com/generate_204'
    $pass = $down -and ($e.Exit -in 7, 28) -and ($e.Code -notmatch '^(204|200)$')
    Log ('TEST10 ' + $(if ($pass) { 'PASS' } else { 'FAIL' }) + ' metaDown=' + $down + ' code=' + $e.Code + ' exit=' + $e.Exit)
    $started = $false
    for ($a = 1; $a -le 3; $a++) {
        Start-Service -Name $svc.Name -ErrorAction SilentlyContinue
        if (Wait-Egress 'https://www.google.com/generate_204' 90) { $started = $true; break }
        Log ('TEST10 start attempt ' + $a + ' failed')
    }
    Log ('TEST10 restored=' + $started)
    return $pass
}

Log 'disruptive start'
$script:pipeName = ''
$script:secret = ''
Get-PipeInfo
$results = @()
if ($Only -eq 'all' -or $Only -eq '11') { $results += [pscustomobject]@{ Name = '11'; Pass = (Test-11) } }
if ($Only -eq 'all' -or $Only -eq '9') { $results += [pscustomobject]@{ Name = '9'; Pass = (Test-9) } }
if ($Only -eq 'all' -or $Only -eq '10') { $results += [pscustomobject]@{ Name = '10'; Pass = (Test-10) } }
foreach ($r in $results) { Log ('RESULT ' + $r.Name + ' ' + $(if ($r.Pass) { 'PASS' } else { 'FAIL' })) }
if (@($results | Where-Object { -not $_.Pass }).Count -gt 0) { exit 1 }
exit 0
