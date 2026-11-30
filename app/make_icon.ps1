# Regenerates app\ClashGuard.ico from the same drawing code the tray uses.
# Only needed after changing Icons.cs; the .ico is committed.
#   powershell -NoProfile -ExecutionPolicy Bypass -File app\make_icon.ps1
$ErrorActionPreference = 'Stop'
Add-Type -Path (Join-Path $PSScriptRoot 'Icons.cs') -ReferencedAssemblies System.Drawing
$out = Join-Path $PSScriptRoot 'ClashGuard.ico'
[ClashGuard.Icons]::WriteIco($out)
Write-Host ('wrote ' + $out + ' (' + (Get-Item $out).Length + ' bytes)')
