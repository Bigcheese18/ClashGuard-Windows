# Builds the WFP prototype and packs dist\ClashGuard-wfp-proto.zip (the exe and the test notes).
# Usage: powershell -NoProfile -ExecutionPolicy Bypass -File proto\wfp\build.ps1
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$root = Split-Path -Parent (Split-Path -Parent $here)

dotnet build (Join-Path $here 'WfpProto.csproj') -c Release -nologo | Out-Host
if ($LASTEXITCODE -ne 0) { throw 'dotnet build failed' }

$out = Join-Path $root 'dist\wfp-proto'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory -Force $out | Out-Null
Copy-Item (Join-Path $here 'bin\Release\net48\wfp-proto.exe') $out
# The notes and the quick re-test launcher have Chinese names; pick them up by extension so this script stays ASCII.
Get-ChildItem $here -Filter '*.txt' | Copy-Item -Destination $out
Get-ChildItem $here -Filter '*.cmd' | Copy-Item -Destination $out

$zip = Join-Path $root 'dist\ClashGuard-wfp-proto.zip'
if (Test-Path $zip) { Remove-Item $zip -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($out, $zip, [IO.Compression.CompressionLevel]::Optimal, $false, [Text.Encoding]::UTF8)
Write-Host "Packed $zip"
