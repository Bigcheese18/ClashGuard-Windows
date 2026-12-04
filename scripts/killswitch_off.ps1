#Requires -RunAsAdministrator
<#
  Turns the ClashGuard kill switch off: stops the watchdog, removes the WFP filters (wfp.cs,
  compiled here, so this needs nothing else), and undoes the old Windows Firewall kill
  switch of ClashGuard 0.4 and earlier if this machine still has it.
#>
param(
    # Used by the installer on an upgrade: only put back the Windows Firewall settings the old
    # kill switch changed. The WFP filters, the watchdog and off.flag are left alone.
    [switch]$LegacyFirewallOnly
)
$ErrorActionPreference = 'Stop'
$guard = 'C:\Program Files\ClashGuard'
$log = Join-Path $guard 'killswitch-off.log'
New-Item -ItemType Directory -Path $guard -Force | Out-Null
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
function Stop-Watchdog {
    New-Item -ItemType File -Path (Join-Path $guard 'off.flag') -Force | Out-Null
    # Off for good: a pause that was running has nothing left to end.
    Remove-Item -LiteralPath (Join-Path $guard 'pause-until.txt') -Force -ErrorAction SilentlyContinue
    Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" -ErrorAction SilentlyContinue |
        Where-Object { $_.CommandLine -match 'ClashGuard\\watchdog\.ps1' } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    Get-ScheduledTask -ErrorAction SilentlyContinue | Where-Object { $_.TaskName -match '^ClashGuard' } | ForEach-Object {
        Stop-ScheduledTask -TaskName $_.TaskName -ErrorAction SilentlyContinue
        Unregister-ScheduledTask -TaskName $_.TaskName -Confirm:$false -ErrorAction SilentlyContinue
    }
}

Log ('killswitch off start' + $(if ($LegacyFirewallOnly) { ' (old Windows Firewall settings only)' } else { '' }))
$failed = $false

if (-not $LegacyFirewallOnly) {
    # 1. Stand down the watchdog first, or it would put the filters straight back.
    Stop-Watchdog
    Log 'watchdog stopped'

    # 2. Remove the WFP filters.
    $src = @((Join-Path $PSScriptRoot 'wfp.cs'), (Join-Path $guard 'wfp.cs')) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (-not $src) {
        Log 'WARN: wfp.cs not found; no WFP filters can be removed (an install from before ClashGuard 0.5 has none)'
    } else {
        try {
            if (-not ('ClashGuardWfp.Guard' -as [type])) { Add-Type -Path $src }
            $n = [ClashGuardWfp.Guard]::Remove()
            $s = [ClashGuardWfp.Guard]::Read()
            Log ('WFP filters removed: ' + $n + '; now ' + $s)
            if (-not $s.Known -or $s.SubLayer -or $s.Filters -gt 0 -or $s.BootFilters -gt 0) { throw ('still there: ' + $s) }
        } catch {
            Log ('FAIL: WFP filters: ' + $_)
            $failed = $true
        }
    }
}

# 3. The old Windows Firewall kill switch (default outbound Block, the ClashGuard rule group,
#    pre-existing Allow rules turned off, services stopped), if this machine still has it.
$origFile = Join-Path $guard 'firewall-original.json'
$allowFile = Join-Path $guard 'firewall-allow-original.json'
$svcFile = Join-Path $guard 'firewall-services-original.json'
$legacyRules = @(Get-NetFirewallRule -Group 'ClashGuard' -ErrorAction SilentlyContinue)
if ((Test-Path -LiteralPath $origFile) -or (Test-Path -LiteralPath $allowFile) -or $legacyRules.Count -gt 0) {
    $orig = $null
    if (Test-Path -LiteralPath $origFile) {
        try { $orig = Get-Content -LiteralPath $origFile -Raw -Encoding UTF8 | ConvertFrom-Json } catch { $orig = $null }
    }
    if (-not $orig) { Log 'WARN: firewall-original.json missing/corrupt; using baseline enabled/Allow' }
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

    # Profiles first. Pass ints: [bool] cannot bind to GpoBoolean.
    $profilesOk = $true
    try {
        if ($orig) {
            $want = @($orig | ForEach-Object { Resolve-FwProfile $_ })
        } else {
            # No record of the original: what Windows ships with (on, inbound Block, outbound Allow).
            $want = @('Domain', 'Private', 'Public' | ForEach-Object { [pscustomobject]@{ Name = $_; Enabled = 1; In = 4; Out = 2 } })
        }
        foreach ($w in $want) {
            Set-NetFirewallProfile -Profile $w.Name -Enabled $w.Enabled -DefaultOutboundAction $w.Out -DefaultInboundAction $w.In -ErrorAction Stop
        }
        foreach ($p in Get-NetFirewallProfile) {
            $w = $want | Where-Object { $_.Name -eq $p.Name }
            if ($w) {
                $a = Resolve-FwProfile $p
                if ($a.Enabled -ne $w.Enabled -or $a.Out -ne $w.Out -or $a.In -ne $w.In) {
                    throw ("profile " + $p.Name + " did not restore: is " + (Format-FwProfile $a) + ", want " + (Format-FwProfile $w) + " (Enabled/Outbound/Inbound)")
                }
            }
        }
        Log 'Windows Firewall profiles restored'
    } catch {
        Log ("FAIL: profile restore: " + $_)
        $profilesOk = $false
        $failed = $true
        if (-not $LegacyFirewallOnly) {
            # Turning the kill switch off must give the network back: open outbound.
            Set-NetFirewallProfile -Profile Domain, Private, Public -DefaultOutboundAction Allow -ErrorAction SilentlyContinue
            Log 'outbound opened in all profiles'
        }
    }

    if ($profilesOk) {
        foreach ($n in $allowNames) {
            if ($n) {
                Set-NetFirewallRule -Name $n -Enabled True -ErrorAction SilentlyContinue
                Set-NetFirewallRule -Name $n -Enabled True -PolicyStore ActiveStore -ErrorAction SilentlyContinue
            }
        }
        Log ('pre-existing outbound Allow rules re-enabled: ' + $allowNames.Count)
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
                Log 'services the old kill switch stopped are running again'
            } catch { Log 'WARN: could not restart the services the old kill switch stopped' }
        }
        # The guard rules are Allow rules: harmless once the profiles are back, removed last.
        Get-NetFirewallRule -Group 'ClashGuard' -ErrorAction SilentlyContinue | Remove-NetFirewallRule -ErrorAction SilentlyContinue
        Get-NetFirewallRule -Group 'ClashGuardRepair' -ErrorAction SilentlyContinue | Remove-NetFirewallRule -ErrorAction SilentlyContinue
        # Keep the snapshots out of the way, so a later run does not restore them again.
        $keep = Join-Path $guard 'old-firewall-kill-switch'
        New-Item -ItemType Directory -Path $keep -Force | Out-Null
        foreach ($f in $origFile, $allowFile, $svcFile) {
            if (Test-Path -LiteralPath $f) { Move-Item -LiteralPath $f -Destination (Join-Path $keep (Split-Path $f -Leaf)) -Force }
        }
        Log 'old Windows Firewall kill switch removed'
    }
}

if (-not $LegacyFirewallOnly) {
    # A task registered while this ran (by the installer, say) must not outlive the off switch.
    Stop-Watchdog
    $code = & "$env:SystemRoot\System32\curl.exe" --noproxy '*' -s -o NUL -w '%{http_code}' --max-time 15 https://www.baidu.com
    Log "domestic egress check: http=$code"
}
if ($failed) {
    Log 'killswitch off FAIL'
    exit 1
}
Log 'killswitch off OK'
exit 0
