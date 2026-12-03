# Builds ClashGuard.exe and assembles the release folder + zip.
#   powershell -NoProfile -ExecutionPolicy Bypass -File app\build.ps1
#   powershell -NoProfile -ExecutionPolicy Bypass -File app\build.ps1 -OutDir D:\out
# Output: <OutDir>\ClashGuard\ (run ClashGuard.exe from here) and <OutDir>\ClashGuard-v<version>.zip
param(
    [string]$OutDir = (Join-Path (Split-Path $PSScriptRoot -Parent) 'dist'),
    [switch]$NoZip
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$proj = Join-Path $PSScriptRoot 'ClashGuard.csproj'

# --disable-build-servers: a lingering compiler server keeps the console pipe open.
& dotnet build $proj -c Release -nologo -v q --disable-build-servers -p:UseSharedCompilation=false
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)" }
$bin = Join-Path $PSScriptRoot 'bin\Release\net48'
$exe = Join-Path $bin 'ClashGuard.exe'
$version = (Get-Item $exe).VersionInfo.ProductVersion -replace '\+.*$', ''

$stage = Join-Path $OutDir 'ClashGuard'
if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
New-Item -ItemType Directory -Force -Path $stage | Out-Null

Copy-Item -LiteralPath $exe -Destination $stage
$cfg = Join-Path $bin 'ClashGuard.exe.config'
if (Test-Path -LiteralPath $cfg) { Copy-Item -LiteralPath $cfg -Destination $stage }

# WebView2 shows the IPSuper / IPPure / ip.net.coffee pages in the main window: the two
# managed wrappers next to the exe, and the native loader for each CPU where they look for it.
foreach ($dll in 'Microsoft.Web.WebView2.Core.dll', 'Microsoft.Web.WebView2.WinForms.dll') {
    Copy-Item -LiteralPath (Join-Path $bin $dll) -Destination $stage
}
foreach ($arch in 'win-x64', 'win-x86', 'win-arm64') {
    $loader = Join-Path $bin "runtimes\$arch\native\WebView2Loader.dll"
    if (-not (Test-Path -LiteralPath $loader)) { throw "missing $loader" }
    $dst = Join-Path $stage "runtimes\$arch\native"
    New-Item -ItemType Directory -Force -Path $dst | Out-Null
    Copy-Item -LiteralPath $loader -Destination $dst
}

# The tray runs these scripts; keep the repo layout so paths in the docs still match.
New-Item -ItemType Directory -Force -Path (Join-Path $stage 'scripts'), (Join-Path $stage 'config') | Out-Null
# wfp.cs is the kill switch itself: the scripts compile it with Add-Type.
Get-ChildItem (Join-Path $repo 'scripts') -File | Where-Object { $_.Extension -eq '.ps1' -or $_.Name -eq 'wfp.cs' } |
    Copy-Item -Destination (Join-Path $stage 'scripts')
Get-ChildItem (Join-Path $repo 'config') -File -Filter '*.example.yaml' | Copy-Item -Destination (Join-Path $stage 'config')
Copy-Item -LiteralPath (Join-Path $repo 'docs') -Destination $stage -Recurse
foreach ($f in 'README.md', 'README.en.md', 'LICENSE') {
    Copy-Item -LiteralPath (Join-Path $repo $f) -Destination $stage
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README-first.txt') -Destination (Join-Path $stage '先看这里.txt')

if (-not $NoZip) {
    $zip = Join-Path $OutDir ('ClashGuard-v' + $version + '.zip')
    if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
    Compress-Archive -Path $stage -DestinationPath $zip
    Write-Host ('zip:   ' + $zip)
}
Write-Host ('folder: ' + $stage)
Write-Host ('version: ' + $version)
