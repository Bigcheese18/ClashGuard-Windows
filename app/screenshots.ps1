# Renders the README screenshots into docs\images\ui-*.png from sample data:
#   powershell -NoProfile -ExecutionPolicy Bypass -File app\screenshots.ps1
# It builds a release folder under %TEMP% first (antivirus may box in programs run from the
# Desktop), then runs ClashGuard.exe --preview-* there. The previews use example nodes and
# documentation IP ranges; nothing talks to Clash, the kill switch or the network.
param([string]$OutDir = (Join-Path (Split-Path $PSScriptRoot -Parent) 'docs\images'))
$ErrorActionPreference = 'Stop'

$work = Join-Path $env:TEMP 'clashguard-shots'
if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
& (Join-Path $PSScriptRoot 'build.ps1') -OutDir $work -NoZip | Out-Null
$exe = Join-Path $work 'ClashGuard\ClashGuard.exe'

function Q([string]$s) { '"' + $s + '"' }

function Invoke-Preview([string[]]$a) {
    $p = Start-Process -FilePath $exe -ArgumentList $a -PassThru
    if (-not $p.WaitForExit(60000)) { $p.Kill(); throw "timeout: $a" }
    if ($p.ExitCode -ne 0) { throw "exit $($p.ExitCode): $a" }
}

$sampleIn = Join-Path $work 'sample.txt'
Set-Content -LiteralPath $sampleIn -Encoding UTF8 -Value @(
    'mode=chain',
    'jump=hysteria2://example-password@hy.example.com:443/?sni=hy.example.com#HY2-Tokyo',
    'jump=trojan://example@203.0.113.10:443?sni=t.example.com#Trojan-HK',
    'residential=192.0.2.5:1080:user1:example'
)
$sampleYaml = Join-Path $work 'sample.yaml'
Invoke-Preview @('--make-profile', (Q $sampleIn), (Q $sampleYaml))

# The node manager: route in use, a jump picked for after the save, and 测速 results.
$ops = Join-Path $work 'ops.txt'
Set-Content -LiteralPath $ops -Encoding UTF8 -Value @(
    'add-exit=198.51.100.77:1080:user2:example',
    'now=ResidentialSOCKS5',
    'jump-now=HY2-Tokyo',
    'use-jump=Trojan-HK',
    'delay=HY2-Tokyo:182',
    'delay=Trojan-HK:236',
    'delay=ResidentialSOCKS5:412'
)

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
Invoke-Preview @('--preview-status', (Q (Join-Path $OutDir 'ui-main.png')), 'good', '1140x1130')
Invoke-Preview @('--preview-nodes', (Q $sampleYaml), (Q (Join-Path $OutDir 'ui-nodes.png')), (Q $ops))
Invoke-Preview @('--preview-wizard', '2', (Q (Join-Path $OutDir 'ui-wizard.png')))
Invoke-Preview @('--preview-status', (Q (Join-Path $OutDir 'ui-accept.png')), 'good', '1140x760', 'accept')
Remove-Item -LiteralPath $work -Recurse -Force
Get-ChildItem -LiteralPath $OutDir -Filter 'ui-*.png' | ForEach-Object { Write-Host ($_.Name + '  ' + $_.Length) }
