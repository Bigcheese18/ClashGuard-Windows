# Network emergency guide

For ClashGuard 0.5 and later (the WFP kill switch). Take a photo of this page with your phone after setting up.

## First, why is the network down?

The kill switch exists so that when the proxy fails, the whole PC goes offline and no program can get around the proxy with your real IP. So "no network with ClashGuard on" usually means the proxy itself has a problem (Clash Verge, the jump node or the residential proxy), and protection is doing its job.

Work through the steps below in order; stop as soon as one fixes it. Restarting the PC does **not** lift the kill switch: the filters are in effect from boot, on purpose.

## 1. Open Clash Verge and wait a minute

Once Clash Verge's core and virtual adapter (TUN) are back, so is the network. You can also test speed in ClashGuard's Nodes window and switch to another jump or residential exit.

## 2. Turn protection off in ClashGuard

Switch Protection off on the Overview page, or use Help → Turn protection off… in the sidebar, and choose Yes when Windows asks for administrator approval (UAC).

While it is off, programs use your real IP whenever the proxy drops. Switch it back on once the problem is solved.

To get online for a short while only, use Pause… on the Overview page instead: protection comes back by itself when the time is up.

## 3. ClashGuard will not open: the Desktop shortcut

Double-click "ClashGuard 恢复网络" on the Desktop and choose Yes in UAC. It runs `C:\Program Files\ClashGuard\off.ps1` as administrator and does not need the tray program.

If the shortcut is gone, open Terminal or Windows PowerShell as administrator and run the same script:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File "C:\Program Files\ClashGuard\off.ps1"
```

## 4. The script will not run: the program's own emergency switch

If security software blocks PowerShell, or `off.ps1` fails, run this from ClashGuard's program folder (it asks for administrator rights itself):

```
D:\ClashGuard\ClashGuard.exe --wfp-remove
```

Replace `D:\ClashGuard` with the folder you keep ClashGuard in. It stops and deletes the watchdog tasks, then removes all the filters.

## 5. The program files are gone too: remove it by hand

Open Windows PowerShell as administrator and run these lines one at a time:

```powershell
# Make the watchdog tasks stand down, then end and delete them
New-Item -ItemType File -Path 'C:\Program Files\ClashGuard\off.flag' -Force | Out-Null
schtasks /end /tn ClashGuard; schtasks /delete /tn ClashGuard /f
schtasks /end /tn ClashGuardRepair; schtasks /delete /tn ClashGuardRepair /f

# Remove the filters with the wfp.cs left at install time (prints how many were removed)
Add-Type -Path 'C:\Program Files\ClashGuard\wfp.cs'
[ClashGuardWfp.Guard]::Remove()
```

## 6. Go all the way back to before the install

Settings → Restore… in the main window, or in an administrator PowerShell:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File "C:\Program Files\ClashGuard\restore.ps1"
```

It removes the filters and watchdog tasks and puts back the Clash Verge profile from the backup made before the install (switching back to v2rayN if that was in use). By default it uses the first install's backup recorded in `C:\Program Files\ClashGuard\backup-path.txt`; if it cannot find a backup, name the backup folder:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File "C:\Program Files\ClashGuard\restore.ps1" -BackupRoot "$env:USERPROFILE\clash-guard-backup\deploy-<time>"
```

## 7. Still no network

- Use a phone hotspot to look things up.
- Once you are back online, export diagnostics from ClashGuard's Help page and attach them to a [GitHub issue](https://github.com/liuyun-c/ClashGuard-Windows/issues). Diagnostics hold no node settings: passwords, node addresses and usernames are replaced, and public IPs keep only their first two parts.

## Appendix: PCs upgraded from 0.4 or earlier

Version 0.4 and earlier built the kill switch from the Windows firewall (outbound blocked by default in all three profiles, plus the rule group `ClashGuard`). Steps 2, 3 and 6 undo those settings too. If only the firewall is still blocking, run these in an administrator PowerShell **in this order** (allow first, then delete the rules; the other way round cuts the network completely):

```powershell
Set-NetFirewallProfile -Profile Domain,Private,Public -DefaultOutboundAction Allow
Remove-NetFirewallRule -Group ClashGuard -ErrorAction SilentlyContinue
```
