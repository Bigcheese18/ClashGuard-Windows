#Requires -RunAsAdministrator
$ErrorActionPreference = 'Stop'
$guard = 'C:\Program Files\ClashGuard'
$log = Join-Path $guard 'killswitch-off.log'
function Log($m) {
    $ts = Get-Date -Format 'yyyy-MM-dd HH:mm:ss'
    "$ts $m" | Out-File $log -Append -Encoding utf8
    Write-Host $m
}
# A value never set locally reads back as NotConfigured (Enabled=2, action=0), and
# Set-NetFirewallProfile rejects NotConfigured outside a GPO. Use what Windows
# enforces for it (firewall on, inbound Block, outbound Allow), both when setting
# and when comparing; otherwise a correct restore reads back as a mismatch.
function Resolve-FwProfile($p) {
    $en = [int]$p.Enabled; if ($en -eq 2) { $en = 1 }
    $in = [int]$p.DefaultInboundAction; if ($in -eq 0) { $in = 4 }
    $out = [int]$p.DefaultOutboundAction; if ($out -eq 0) { $out = 2 }
    [pscustomobject]@{ Name = [string]$p.Name; Enabled = $en; In = $in; Out = $out }
}
function Format-FwProfile($r) {
    $act = @{ 2 = 'Allow'; 4 = 'Block' }
    '' + [bool]$r.Enabled + '/' + $act[$r.Out] + '/' + $act[$r.In]
}

Log 'killswitch off start'

# 1. Stand down the watchdog before touching the firewall.
New-Item -ItemType File -Path (Join-Path $guard 'off.flag') -Force | Out-Null
Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" -ErrorAction SilentlyContinue |
    Where-Object { $_.CommandLine -match 'ClashGuard\\watchdog\.ps1' } |
    ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
Get-ScheduledTask -ErrorAction SilentlyContinue | Where-Object { $_.TaskName -match '^ClashGuard' } | ForEach-Object {
    Stop-ScheduledTask -TaskName $_.TaskName -ErrorAction SilentlyContinue
    Unregister-ScheduledTask -TaskName $_.TaskName -Confirm:$false -ErrorAction SilentlyContinue
}
Log 'watchdog stopped'

# 2. Load and validate snapshots before any destructive change.
$origFile = Join-Path $guard 'firewall-original.json'
$allowFile = Join-Path $guard 'firewall-allow-original.json'
$orig = $null
if (Test-Path -LiteralPath $origFile) {
    try { $orig = Get-Content -LiteralPath $origFile -Raw -Encoding UTF8 | ConvertFrom-Json } catch { $orig = $null }
}
if (-not $orig) { Log 'WARN: firewall-original.json missing/corrupt; using baseline disabled/Allow' }
$allowNames = @()
if (Test-Path -LiteralPath $allowFile) {
    try {
        $raw = Get-Content -LiteralPath $allowFile -Raw -Encoding UTF8 | ConvertFrom-Json
        foreach ($item in @($raw)) {
            if ($item -is [string]) { $allowNames += $item }
            elseif ($item.value) { $allowNames += @($item.value | Where-Object { $_ -is [string] }) }
        }
        $allowNames = @($allowNames | Select-Object -Unique)
    } catch { $allowNames = @() }
}

# 3. Restore profiles FIRST. Pass ints: [bool] cannot bind to GpoBoolean.
#    A mismatch throws so the catch below still opens outbound.
try {
    if ($orig) {
        $want = @($orig | ForEach-Object { Resolve-FwProfile $_ })
        foreach ($w in $want) {
            Set-NetFirewallProfile -Profile $w.Name -Enabled $w.Enabled -DefaultOutboundAction $w.Out -DefaultInboundAction $w.In -ErrorAction Stop
        }
    } else {
        Set-NetFirewallProfile -Profile Domain, Private, Public -Enabled False `
            -DefaultOutboundAction Allow -ErrorAction Stop
    }
    foreach ($p in Get-NetFirewallProfile) {
        if ($orig) {
            $w = $want | Where-Object { $_.Name -eq $p.Name }
            if ($w) {
                $a = Resolve-FwProfile $p
                if ($a.Enabled -ne $w.Enabled -or $a.Out -ne $w.Out -or $a.In -ne $w.In) {
                    throw ("profile " + $p.Name + " did not restore: is " + (Format-FwProfile $a) + ", want " + (Format-FwProfile $w) + " (Enabled/Outbound/Inbound)")
                }
            }
        } elseif ([string]$p.Enabled -ne 'False' -or [string]$p.DefaultOutboundAction -ne 'Allow') {
            throw ("profile " + $p.Name + " baseline not applied: " + $p.Enabled + "/" + $p.DefaultOutboundAction)
        }
    }
    Log 'profiles restored'
} catch {
    Log ("FAIL: profile restore: " + $_)
    # Fail-safe: open outbound and keep the ClashGuard rules in place.
    Set-NetFirewallProfile -Profile Domain, Private, Public -Enabled False `
        -DefaultOutboundAction Allow -ErrorAction SilentlyContinue
    exit 1
}

# 4. Re-enable the pre-existing outbound allow rules saved by the installer.
foreach ($n in $allowNames) {
    if ($n) {
        Set-NetFirewallRule -Name $n -Enabled True -ErrorAction SilentlyContinue
        Set-NetFirewallRule -Name $n -Enabled True -PolicyStore ActiveStore -ErrorAction SilentlyContinue
    }
}
Log ('pre-existing rules re-enabled: ' + $allowNames.Count)
$svcFile = Join-Path $guard 'firewall-services-original.json'
if (Test-Path -LiteralPath $svcFile) {
    try {
        # Assign first: in PS 5.1, @(... | ConvertFrom-Json) wraps the whole array as ONE item.
        $svcs = Get-Content -LiteralPath $svcFile -Raw -Encoding UTF8 | ConvertFrom-Json
        foreach ($s in @($svcs)) {
            # Status serializes as an int (Running=4) in JSON; accept both forms.
            if (([int]$s.Status -eq 4 -or [string]$s.Status -eq 'Running') -and (Get-Service -Name $s.Name -ErrorAction SilentlyContinue)) {
                Start-Service -Name $s.Name -ErrorAction SilentlyContinue
            }
        }
        Log 'dynamic-allow services restored'
    } catch { Log 'WARN: could not restore dynamic-allow services' }
}

# 5. Verify egress while the guard rules are still present (they are inert once Allow).
$code = & "$env:SystemRoot\System32\curl.exe" --noproxy '*' -s -o NUL -w '%{http_code}' --max-time 25 https://www.google.com/generate_204
Log "noproxy_http=$code"
if ($code -notmatch '^(204|200)$') {
    Log 'FAIL: egress test failed; opening baseline and keeping guard rules'
    Set-NetFirewallProfile -Profile Domain, Private, Public -Enabled False -DefaultOutboundAction Allow -ErrorAction SilentlyContinue
    exit 1
}

# 6. Remove the ClashGuard allow rules and guard tasks only after egress works.
Get-NetFirewallRule -Group 'ClashGuard' -ErrorAction SilentlyContinue | Remove-NetFirewallRule -ErrorAction SilentlyContinue
Get-ScheduledTask -ErrorAction SilentlyContinue | Where-Object { $_.TaskName -match '^ClashGuard' } | ForEach-Object {
    Stop-ScheduledTask -TaskName $_.TaskName -ErrorAction SilentlyContinue
    Unregister-ScheduledTask -TaskName $_.TaskName -Confirm:$false -ErrorAction SilentlyContinue
}
Log 'guard rules/tasks removed'
Log 'killswitch off OK'
exit 0
