#Requires -RunAsAdministrator
$ErrorActionPreference = 'Stop'
$guard = 'C:\Program Files\ClashGuard'
$log = Join-Path $guard 'killswitch-off.log'
function Log($m) {
    $ts = Get-Date -Format 'yyyy-MM-dd HH:mm:ss'
    "$ts $m" | Out-File $log -Append -Encoding utf8
    Write-Host $m
}
function Fail($m) {
    Log "FAIL: $m"
    exit 1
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

# 3. Restore profiles FIRST. Pass raw JSON values: [bool] cannot bind to GpoBoolean.
try {
    if ($orig) {
        foreach ($p in $orig) {
            # NotConfigured (0) is GPO-only; omit it on local profiles.
            if ([int]$p.DefaultInboundAction -eq 0) {
                Set-NetFirewallProfile -Profile $p.Name -Enabled $p.Enabled -DefaultOutboundAction $p.DefaultOutboundAction -ErrorAction Stop
            } else {
                Set-NetFirewallProfile -Profile $p.Name -Enabled $p.Enabled -DefaultOutboundAction $p.DefaultOutboundAction -DefaultInboundAction $p.DefaultInboundAction -ErrorAction Stop
            }
        }
    } else {
        Set-NetFirewallProfile -Profile Domain, Private, Public -Enabled False `
            -DefaultOutboundAction Allow -ErrorAction Stop
    }
    foreach ($p in Get-NetFirewallProfile) {
        if ($orig) {
            $want = $orig | Where-Object { $_.Name -eq $p.Name }
            if ($want) {
                if ([int]$p.Enabled -ne [int]$want.Enabled -or
                    [int]$p.DefaultOutboundAction -ne [int]$want.DefaultOutboundAction -or
                    [int]$p.DefaultInboundAction -ne [int]$want.DefaultInboundAction) {
                    Fail ("profile " + $p.Name + " did not restore: " + $p.Enabled + "/" + $p.DefaultOutboundAction + "/" + $p.DefaultInboundAction)
                }
            }
        } elseif ([string]$p.Enabled -ne 'False' -or [string]$p.DefaultOutboundAction -ne 'Allow') {
            Fail ("profile " + $p.Name + " baseline not applied: " + $p.Enabled + "/" + $p.DefaultOutboundAction)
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
        $svcs = @(Get-Content -LiteralPath $svcFile -Raw -Encoding UTF8 | ConvertFrom-Json)
        foreach ($s in $svcs) {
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
