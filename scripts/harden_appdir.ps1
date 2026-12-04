<#
  Lets only administrators, SYSTEM and the user who runs ClashGuard change the ClashGuard program
  folder. The tray app runs the scripts in it with admin rights, and turning protection on copies
  the kill switch's scripts from it into C:\Program Files\ClashGuard, where SYSTEM runs them every
  minute: another account that can write here could get those rights. A folder made on a second
  drive usually inherits "Authenticated Users: Modify" from the drive's root.

  Run elevated by deploy.ps1 (turning protection on) and by the tray (settings, folder permissions):
    harden_appdir.ps1 -Dir D:\ClashGuard -UserSid S-1-5-21-...
  -CheckOnly reports and changes nothing (no admin rights needed).

  Nothing is changed unless the folder is a ClashGuard release folder: ClashGuard.exe and
  scripts\deploy.ps1 in it, a name that starts with ClashGuard, not a drive root, not inside the
  Windows folder, and no folders besides the release's own (config, docs, runtimes, scripts, data).
  The result: Administrators and SYSTEM full control, the user modify, Users read and run; nothing
  inherited from the parent, and every file and folder inside inherits that.
  app\FolderAcl.cs applies the same rules for the tray's warning; keep the two in step.

  Exit codes: 0 fine or fixed, 1 failed, 2 refused (not a release folder), 3 (-CheckOnly) others can write.
#>
param(
    [Parameter(Mandatory = $true)][string]$Dir,
    [string]$UserSid = '',
    [string]$LogFile = '',
    [switch]$CheckOnly
)
$ErrorActionPreference = 'Stop'

function Log([string]$m) {
    Write-Host $m
    if ($LogFile) {
        try { ('[' + (Get-Date -Format 'HH:mm:ss') + '] folder: ' + $m) | Out-File -LiteralPath $LogFile -Append -Encoding utf8 } catch { }
    }
}

if (-not $UserSid) { $UserSid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value }
try { $null = New-Object Security.Principal.SecurityIdentifier($UserSid) } catch { Log ('FAIL: not a SID: ' + $UserSid); exit 1 }

# SYSTEM, Administrators, TrustedInstaller, CREATOR OWNER, and the user
$trusted = @('S-1-5-18', 'S-1-5-32-544', 'S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464', 'S-1-3-0', $UserSid)
$writeMask = [int]([Security.AccessControl.FileSystemRights]'WriteData, AppendData, Delete, DeleteSubdirectoriesAndFiles, ChangePermissions, TakeOwnership') -bor 0x10000000 -bor 0x40000000
$releaseDirs = @('config', 'docs', 'runtimes', 'scripts', 'data')

function Get-Writers([string]$path) {
    $acl = Get-Acl -LiteralPath $path
    $out = @()
    foreach ($r in $acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])) {
        if ($r.AccessControlType -ne 'Allow') { continue }
        if ((([int]$r.FileSystemRights) -band $writeMask) -eq 0) { continue }
        if ($trusted -notcontains $r.IdentityReference.Value) { $out += $r.IdentityReference.Value }
    }
    # The owner can always change the permissions.
    $owner = $acl.GetOwner([Security.Principal.SecurityIdentifier]).Value
    if ($trusted -notcontains $owner) { $out += ('owner ' + $owner) }
    return $out
}

# Every other account that can change something in the folder, with one place it can.
function Get-AllWriters {
    $found = @{}
    $items = @(Get-Item -LiteralPath $Dir -Force) + @(Get-ChildItem -LiteralPath $Dir -Recurse -Force -ErrorAction SilentlyContinue)
    foreach ($i in $items) {
        foreach ($w in (Get-Writers $i.FullName)) {
            if (-not $found.ContainsKey($w)) { $found[$w] = $i.FullName }
        }
    }
    return $found
}

function Get-Name([string]$who) {
    $prefix = ''
    if ($who -like 'owner *') { $prefix = 'owner '; $who = $who.Substring(6) }
    try { return $prefix + (New-Object Security.Principal.SecurityIdentifier($who)).Translate([Security.Principal.NTAccount]).Value }
    catch { return $prefix + $who }
}

function Get-Refusal([string]$full) {
    if (-not (Test-Path -LiteralPath $full -PathType Container)) { return 'no such folder' }
    if ([IO.Path]::GetPathRoot($full).TrimEnd('\') -eq $full) { return 'a drive root' }
    if (-not ([IO.Path]::GetFileName($full)).StartsWith('ClashGuard', [StringComparison]::OrdinalIgnoreCase)) { return 'the folder name does not start with ClashGuard' }
    if (-not (Test-Path -LiteralPath (Join-Path $full 'ClashGuard.exe')) -or -not (Test-Path -LiteralPath (Join-Path $full 'scripts\deploy.ps1'))) {
        return 'no ClashGuard.exe and scripts\deploy.ps1 in it'
    }
    $win = $env:SystemRoot.TrimEnd('\') + '\'
    if (($full + '\').StartsWith($win, [StringComparison]::OrdinalIgnoreCase)) { return 'inside the Windows folder' }
    $other = @(Get-ChildItem -LiteralPath $full -Directory -Force | Where-Object { $releaseDirs -notcontains $_.Name } | ForEach-Object { $_.Name })
    if ($other.Count -gt 0) { return ('folders of other programs in it: ' + ($other -join ', ')) }
    return $null
}

try {
    $Dir = [IO.Path]::GetFullPath($Dir).TrimEnd('\')
    Log ('program folder: ' + $Dir)
    $before = Get-AllWriters
    if ($before.Count -eq 0) {
        Log 'OK: only administrators, SYSTEM and the user can change it'
        exit 0
    }
    foreach ($k in $before.Keys) { Log ('writable by ' + (Get-Name $k) + ' (' + $before[$k] + ')') }
    $why = Get-Refusal $Dir
    if ($CheckOnly) {
        if ($why) { Log ('would not change it: ' + $why) }
        exit 3
    }
    if ($why) {
        Log ('REFUSED: left as it is: ' + $why + '. Move ClashGuard into a folder of its own, such as D:\ClashGuard.')
        exit 2
    }

    # The folder itself: a fresh list, nothing inherited from the parent.
    $acl = New-Object Security.AccessControl.DirectorySecurity
    $acl.SetAccessRuleProtection($true, $false)
    $inherit = [Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit'
    foreach ($pair in @(@('S-1-5-32-544', 'FullControl'), @('S-1-5-18', 'FullControl'), @($UserSid, 'Modify'), @('S-1-5-32-545', 'ReadAndExecute'))) {
        $sid = New-Object Security.Principal.SecurityIdentifier($pair[0])
        $acl.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule($sid, [Security.AccessControl.FileSystemRights]$pair[1], $inherit, 'None', 'Allow')))
    }
    (Get-Item -LiteralPath $Dir -Force).SetAccessControl($acl)

    # Everything inside: no entries of its own, only what it inherits from the folder.
    foreach ($c in @(Get-ChildItem -LiteralPath $Dir -Force)) {
        & icacls.exe $c.FullName /reset /T /C /Q | Out-Null
        if ($LASTEXITCODE -ne 0) { throw ('icacls /reset failed on ' + $c.FullName + ' (exit ' + $LASTEXITCODE + ')') }
    }
    if (@($before.Keys | Where-Object { $_ -like 'owner *' }).Count -gt 0) {
        & icacls.exe $Dir /setowner '*S-1-5-32-544' /T /C /Q | Out-Null
        if ($LASTEXITCODE -ne 0) { throw ('icacls /setowner failed (exit ' + $LASTEXITCODE + ')') }
    }

    $after = Get-AllWriters
    if ($after.Count -gt 0) {
        foreach ($k in $after.Keys) { Log ('FAIL: still writable by ' + (Get-Name $k) + ' (' + $after[$k] + ')') }
        exit 1
    }
    Log ('fixed: Administrators and SYSTEM full control, ' + (Get-Name $UserSid) + ' modify, Users read and run')
    exit 0
} catch {
    Log ('FAIL: ' + $_)
    exit 1
}
