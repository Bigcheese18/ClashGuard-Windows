# Only defines functions. deploy.ps1 dot-sources it to set the browsers' WebRTC settings,
# acceptance.ps1 (test 12) to check them.
#
# Chrome and Edge take a machine policy: WebRTC sends no UDP outside a proxy
# (disable_non_proxied_udp), so a web page never learns an address a STUN server saw.
# Firefox has no enterprise policy for WebRTC, so each Firefox profile of the user gets a
# line in user.js, which Firefox reads at every start: WebRTC uses relay (TURN) servers
# only, and a page again sees no address a STUN server reported.

$script:FirefoxBegin = '// ClashGuard begin: WebRTC through relay servers only, so a page cannot learn the real IP'
$script:FirefoxPref = 'user_pref("media.peerconnection.ice.relay_only", true);'
$script:FirefoxEnd = '// ClashGuard end'

# The folders of every Firefox profile listed in profiles.ini (Path= is relative to the
# Firefox folder when IsRelative=1). Only folders that exist.
function Get-FirefoxProfiles([string]$AppData) {
    if (-not $AppData) { return @() }
    $base = Join-Path $AppData 'Mozilla\Firefox'
    $ini = Join-Path $base 'profiles.ini'
    if (-not (Test-Path -LiteralPath $ini)) { return @() }
    $found = New-Object System.Collections.Generic.List[string]
    $path = $null
    $relative = $true
    # Firefox writes profiles.ini in UTF-8; Windows PowerShell would read it as the ANSI code page.
    $lines = @(Get-Content -LiteralPath $ini -Encoding UTF8 -ErrorAction SilentlyContinue) + '['
    foreach ($line in $lines) {
        if ($line -match '^\s*\[') {
            if ($path) {
                $dir = if ($relative) { Join-Path $base ($path -replace '/', '\') } else { $path -replace '/', '\' }
                if ((Test-Path -LiteralPath $dir -PathType Container) -and -not $found.Contains($dir)) { $found.Add($dir) }
            }
            $path = $null
            $relative = $true
        } elseif ($line -match '^\s*Path\s*=\s*(.+?)\s*$') {
            $path = $Matches[1]
        } elseif ($line -match '^\s*IsRelative\s*=\s*0') {
            $relative = $false
        }
    }
    return @($found)
}

function Test-FirefoxRelayOnly([string]$ProfileDir) {
    $userJs = Join-Path $ProfileDir 'user.js'
    if (-not (Test-Path -LiteralPath $userJs)) { return $false }
    $text = [System.IO.File]::ReadAllText($userJs)
    return $text -match 'user_pref\(\s*"media\.peerconnection\.ice\.relay_only"\s*,\s*true\s*\)'
}

# Puts ClashGuard's block at the end of the profile's user.js (replacing an older one), and
# keeps whatever else is in the file.
function Set-FirefoxRelayOnly([string]$ProfileDir) {
    $userJs = Join-Path $ProfileDir 'user.js'
    $old = if (Test-Path -LiteralPath $userJs) { [System.IO.File]::ReadAllText($userJs) } else { '' }
    $kept = New-Object System.Collections.Generic.List[string]
    $inside = $false
    foreach ($line in ($old -split "`r?`n")) {
        if ($line.StartsWith('// ClashGuard begin')) { $inside = $true; continue }
        if ($inside) { if ($line.StartsWith($script:FirefoxEnd)) { $inside = $false }; continue }
        $kept.Add($line)
    }
    while ($kept.Count -gt 0 -and $kept[$kept.Count - 1].Trim() -eq '') { $kept.RemoveAt($kept.Count - 1) }
    if ($kept.Count -gt 0) { $kept.Add('') }
    $kept.Add($script:FirefoxBegin)
    $kept.Add($script:FirefoxPref)
    $kept.Add($script:FirefoxEnd)
    [System.IO.File]::WriteAllText($userJs, (($kept -join "`r`n") + "`r`n"), (New-Object System.Text.UTF8Encoding($false)))
}

# Sets all three; returns one line per browser for the log. Chrome and Edge need admin.
function Set-BrowserWebRtc([string]$AppData) {
    $out = @()
    foreach ($p in @(
            @{ Key = 'HKLM:\SOFTWARE\Policies\Google\Chrome'; Name = 'WebRtcIPHandling'; Browser = 'Chrome' },
            @{ Key = 'HKLM:\SOFTWARE\Policies\Microsoft\Edge'; Name = 'WebRtcLocalhostIpHandling'; Browser = 'Edge' })) {
        New-Item -Path $p.Key -Force | Out-Null
        Set-ItemProperty -Path $p.Key -Name $p.Name -Value 'disable_non_proxied_udp' -Type String
        $out += ($p.Browser + ' policy ' + $p.Name + '=disable_non_proxied_udp (restart ' + $p.Browser + ' to apply)')
    }
    $profiles = @(Get-FirefoxProfiles $AppData)
    if ($profiles.Count -eq 0) {
        $out += 'Firefox: no profile found (not installed, or not used by this user)'
    }
    foreach ($dir in $profiles) {
        try {
            Set-FirefoxRelayOnly $dir
            $out += ('Firefox profile ' + (Split-Path -Leaf $dir) + ': user.js relay_only=true (restart Firefox to apply)')
        } catch {
            $out += ('WARN: Firefox profile ' + (Split-Path -Leaf $dir) + ': ' + $_.Exception.Message)
        }
    }
    return $out
}
