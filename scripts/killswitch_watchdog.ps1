param(
    [string]$ClashVergeDir = 'C:\Program Files\Clash Verge'
)
$ErrorActionPreference = 'Stop'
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
$guard = 'C:\Program Files\ClashGuard'
$flag = Join-Path $guard 'off.flag'
$log = Join-Path $guard 'watchdog.log'
function Log($m) {
    $ts = Get-Date -Format 'yyyy-MM-dd HH:mm:ss'
    $line = "$ts $m"
    # Two tasks can overlap; serialize appends with a named mutex.
    $mtx = $null
    try {
        $mtx = New-Object System.Threading.Mutex($false, 'ClashGuardLogMutex')
        if ($mtx.WaitOne(10000)) {
            [System.IO.File]::AppendAllText($log, $line + [Environment]::NewLine, (New-Object System.Text.UTF8Encoding($false)))
        }
    } catch { } finally {
        if ($mtx) {
            try { $mtx.ReleaseMutex() } catch { }
            $mtx.Dispose()
        }
    }
}
function Stop-IfOff {
    if (Test-Path -LiteralPath $flag) { Log 'off.flag present; exit'; exit 0 }
}

try {
    Stop-IfOff
    $core = 'C:\ProgramData\clash-verge-service\cores\verge-mihomo.exe'

    # 1) Re-add/re-enable every allow rule BEFORE touching the profile default.
    $paths = @(
        $core,
        'C:\ProgramData\clash-verge-service\cores\verge-mihomo-alpha.exe',
        'C:\ProgramData\clash-verge-service\bin\clash-verge-service.exe',
        (Join-Path $ClashVergeDir 'verge-mihomo.exe'),
        (Join-Path $ClashVergeDir 'verge-mihomo-alpha.exe'),
        (Join-Path $ClashVergeDir 'resources\clash-verge-service.exe'),
        (Join-Path $ClashVergeDir 'clash-verge.exe')
    )
    foreach ($p in $paths) {
        Stop-IfOff
        if (Test-Path -LiteralPath $p) {
            try {
                $dn = 'ClashGuard Core ' + (Split-Path (Split-Path $p -Parent) -Leaf) + ' ' + (Split-Path $p -Leaf)
                $r = Get-NetFirewallRule -DisplayName $dn -ErrorAction SilentlyContinue
                if (-not $r) {
                    New-NetFirewallRule -DisplayName $dn -Group 'ClashGuard' -Direction Outbound -Action Allow -Program $p -Profile Any | Out-Null
                } elseif ([string]$r.Enabled -ne 'True' -or [string]$r.Action -ne 'Allow') {
                    Set-NetFirewallRule -DisplayName $dn -Enabled True -Action Allow | Out-Null
                }
            } catch { Log ("WARN: core rule " + $p + ": " + $_) }
        }
    }
    $fixed = @(
        @{ Name = 'ClashGuard TUN Meta'; Args = @{ Direction = 'Outbound'; Action = 'Allow'; InterfaceAlias = 'Meta' } },
        @{ Name = 'ClashGuard Loopback'; Args = @{ Direction = 'Outbound'; Action = 'Allow'; RemoteAddress = @('127.0.0.0/8') } },
        @{ Name = 'ClashGuard LAN'; Args = @{ Direction = 'Outbound'; Action = 'Allow'; RemoteAddress = @('10.0.0.0/8', '172.16.0.0/12', '192.168.0.0/16', '169.254.0.0/16', '100.64.0.0/10') } },
        @{ Name = 'ClashGuard DHCP'; Args = @{ Direction = 'Outbound'; Action = 'Allow'; Program = "$env:SystemRoot\System32\svchost.exe"; Protocol = 'UDP'; LocalPort = 68; RemotePort = 67 } }
    )
    foreach ($f in $fixed) {
        Stop-IfOff
        try {
            if ($f.Name -eq 'ClashGuard TUN Meta' -and -not (Get-NetAdapter -Name 'Meta' -ErrorAction SilentlyContinue)) {
                Log 'WARN: Meta TUN absent; TUN allow rule deferred'
                continue
            }
            $r = Get-NetFirewallRule -DisplayName $f.Name -ErrorAction SilentlyContinue
            if (-not $r) {
                $a = $f.Args
                New-NetFirewallRule -DisplayName $f.Name -Group 'ClashGuard' -Profile Any @a | Out-Null
            } elseif ([string]$r.Enabled -ne 'True' -or [string]$r.Action -ne 'Allow') {
                Set-NetFirewallRule -DisplayName $f.Name -Enabled True -Action Allow | Out-Null
            }
        } catch { Log ("WARN: rule " + $f.Name + ": " + $_) }
    }
    Log 'allow rules verified'
    Stop-IfOff

    # 2) Keep the pre-existing outbound Allow rules disabled (explicit Allow beats Block).
    #    A missing/empty snapshot is a FAIL: without it we cannot prove leak-free state.
    $allowFile = Join-Path $guard 'firewall-allow-original.json'
    if (-not (Test-Path -LiteralPath $allowFile)) { throw 'firewall-allow-original.json missing; cannot verify leak-free state' }
    $names = @()
    try {
        $raw = Get-Content -LiteralPath $allowFile -Raw -Encoding UTF8 | ConvertFrom-Json
        foreach ($item in @($raw)) {
            if ($item -is [string]) { $names += $item }
            elseif ($item.value) { $names += @($item.value | Where-Object { $_ -is [string] }) }
        }
        $names = @($names | Select-Object -Unique)
    } catch { throw ('cannot parse firewall-allow-original.json: ' + $_) }
    if ($names.Count -eq 0) { throw 'firewall-allow-original.json is empty; cannot verify leak-free state' }
    # Only touch rules that are actually enabled now; blindly writing all saved
    # names takes minutes and makes concurrent runs fight each other.
    $enabledNow = @(Get-NetFirewallRule -Direction Outbound -Action Allow -Enabled True -PolicyStore ActiveStore -ErrorAction SilentlyContinue |
        Where-Object { $_.Group -ne 'ClashGuard' -and $_.Group -ne 'ClashGuardRepair' } |
        Select-Object -ExpandProperty Name)
    foreach ($n in $enabledNow) {
        Stop-IfOff
        if ($n) {
            Set-NetFirewallRule -Name $n -Enabled False -ErrorAction SilentlyContinue
            Set-NetFirewallRule -Name $n -Enabled False -PolicyStore ActiveStore -ErrorAction SilentlyContinue
        }
    }
    # New rules created after install are disabled too; record them so off/restore
    # can re-enable the machine's original set plus these.
    if ($enabledNow.Count -gt 0) {
        $merged = @(@($names) + @($enabledNow) | Where-Object { $_ } | Select-Object -Unique)
        $merged | ConvertTo-Json | Set-Content -LiteralPath $allowFile -Encoding utf8
    }
    # Services that own dynamic ActiveStore allow rules must stay stopped; a running
    # service re-registers its rule and would leak regardless of the saved list.
    foreach ($s in Get-Service SharedAccess, SSDPSRV, upnphost, fdPHost -ErrorAction SilentlyContinue) {
        if ($s.Status -eq 'Running') {
            Stop-Service -Name $s.Name -Force -ErrorAction SilentlyContinue
            Log ('service stopped: ' + $s.Name)
        }
    }
    $leaks = @(Get-NetFirewallRule -Direction Outbound -Action Allow -Enabled True -PolicyStore ActiveStore -ErrorAction SilentlyContinue |
        Where-Object { $_.Group -ne 'ClashGuard' -and $_.Group -ne 'ClashGuardRepair' })
    if ($leaks.Count -gt 0) {
        throw ("pre-existing outbound allow rules still enabled: " + (($leaks | Select-Object -ExpandProperty DisplayName) -join '; '))
    }
    Log 'pre-existing rules disabled'
    Stop-IfOff

    # 3) Fail closed.
    foreach ($p in Get-NetFirewallProfile) {
        if ([string]$p.Enabled -ne 'True' -or [string]$p.DefaultOutboundAction -ne 'Block' -or [string]$p.DefaultInboundAction -ne 'Block') {
            Set-NetFirewallProfile -Profile $p.Name -Enabled True -DefaultOutboundAction Block -DefaultInboundAction Block
        }
    }
    Log 'profiles enforced'
    Stop-IfOff

    # 4) Self-heal both watchdog tasks.
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -ExecutionTimeLimit (New-TimeSpan -Minutes 5) -MultipleInstances IgnoreNew
    $action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument '-NoProfile -ExecutionPolicy Bypass -File "C:\Program Files\ClashGuard\watchdog.ps1"'
    $principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
    $tasks = @(
        @{ Name = 'ClashGuard'; Triggers = @((New-ScheduledTaskTrigger -AtStartup), (New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(1) -RepetitionInterval (New-TimeSpan -Minutes 1))) },
        @{ Name = 'ClashGuardRepair'; Triggers = @((New-ScheduledTaskTrigger -AtStartup), (New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(5) -RepetitionInterval (New-TimeSpan -Minutes 5))) }
    )
    foreach ($t in $tasks) {
        Stop-IfOff
        $task = Get-ScheduledTask -TaskName $t.Name -ErrorAction SilentlyContinue
        $needRegister = (-not $task) -or ($task.State -eq 'Disabled') -or
            ([bool]$task.Settings.DisallowStartIfOnBatteries) -or ([bool]$task.Settings.StopIfGoingOnBatteries) -or
            ([string]$task.Principal.UserId -ne 'SYSTEM') -or ([string]$task.Principal.RunLevel -ne 'Highest')
        if ($needRegister) {
            Register-ScheduledTask -TaskName $t.Name -Action $action -Trigger $t.Triggers -Principal $principal -Settings $settings -Description 'ClashGuard watchdog' -Force | Out-Null
            Log ('task registered/repaired: ' + $t.Name)
        }
    }
    Log 'watchdog OK'
} catch {
    Log ("FAIL: " + $_)
    exit 1
}
