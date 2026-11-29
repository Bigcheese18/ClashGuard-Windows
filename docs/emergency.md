ClashGuard 断网急救（Windows 11 / 2026-11-29 修订版）

备份目录：
<BACKUP_DIR>

还原脚本（优先用 admin-only 副本）：
C:\Program Files\ClashGuard\restore.ps1

备份副本（如果上面的文件不存在，用这个）：
<BACKUP_DIR>\restore.ps1

`restore.ps1` 默认使用 `C:\Program Files\ClashGuard\backup-path.txt` 里记录的首次部署备份；如果仍提示找不到备份文件，给它加上实际备份目录（`%USERPROFILE%\clash-guard-backup\deploy-<时间>`）：

powershell -NoProfile -ExecutionPolicy Bypass -File "C:\Program Files\ClashGuard\restore.ps1" -BackupRoot "<BACKUP_DIR>"

Clash Verge：
<CLASH_VERGE_DIR>\clash-verge.exe

原客户端 v2rayN：
<V2RAYN_DIR>\v2rayN.exe

断网开关：
C:\Program Files\ClashGuard\off.ps1

计划任务：ClashGuard / ClashGuardRepair
防火墙规则组：ClashGuard

────────────────────────────────
1) 先打开 Clash Verge，等 1 分钟。

2) 还不通：右键“终端(管理员)”或“PowerShell(管理员)”，依次运行：

powershell -NoProfile -ExecutionPolicy Bypass -File "C:\Program Files\ClashGuard\off.ps1"

powershell -NoProfile -ExecutionPolicy Bypass -File "C:\Program Files\ClashGuard\restore.ps1"

如果提示找不到文件，改跑备份副本：

powershell -NoProfile -ExecutionPolicy Bypass -File "<BACKUP_DIR>\restore.ps1"

如果 restore.ps1 成功，就停在这里，不要再手动关系统代理；它会自己恢复 127.0.0.1:10808。

3) 如果 restore.ps1 不存在或失败，才做兜底（管理员）：

# 3.1 先停 watchdog 并写 off.flag，再删任务/规则
powershell -NoProfile -Command "New-Item -ItemType File -Path 'C:\Program Files\ClashGuard\off.flag' -Force | Out-Null; Get-CimInstance Win32_Process -Filter \"Name='powershell.exe'\" -ErrorAction SilentlyContinue | Where-Object { $_.CommandLine -match 'ClashGuard\\watchdog\.ps1' } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }"

schtasks /end /tn ClashGuard 2>nul

schtasks /delete /tn ClashGuard /f 2>nul

schtasks /end /tn ClashGuardRepair 2>nul

schtasks /delete /tn ClashGuardRepair /f 2>nul

# 3.2 先把出站恢复成 Allow（不要带 DefaultInboundAction=NotConfigured，它只适用于 GPO）
powershell -NoProfile -Command "Set-NetFirewallProfile -Profile Domain,Private,Public -Enabled False -DefaultOutboundAction Allow"

# 3.3 确认能上网后，再删规则
powershell -NoProfile -Command "Remove-NetFirewallRule -Group ClashGuard -ErrorAction SilentlyContinue; Remove-NetFirewallRule -Group ClashGuardRepair -ErrorAction SilentlyContinue"

# 如果上面 Set-NetFirewallProfile 仍失败，直接关防火墙（应急，之后记得开回来）
netsh advfirewall set allprofiles state off

powershell -NoProfile -Command "Get-Process clash-verge,verge-mihomo -ErrorAction SilentlyContinue | Stop-Process -Force; Get-Service clash_verge_service -ErrorAction SilentlyContinue | Stop-Service -Force; Get-NetAdapter | Where-Object { $_.Name -match 'Mihomo|Meta|singbox_tun' -or $_.InterfaceDescription -match 'wintun|sing-tun' } | Disable-NetAdapter -Confirm:$false"

# 3.4 关掉 Clash Verge 的 TUN 自启，避免重启复现
powershell -NoProfile -Command "$vp = Join-Path $env:APPDATA 'io.github.clash-verge-rev.clash-verge-rev\verge.yaml'; if (Test-Path $vp) { $t = [IO.File]::ReadAllText($vp); $t = $t -replace 'enable_tun_mode:\s*true', 'enable_tun_mode: false'; [IO.File]::WriteAllText($vp, $t, (New-Object Text.UTF8Encoding($false))) }"

ipconfig /flushdns

powershell -NoProfile -Command "Set-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings' -Name ProxyEnable -Value 0; Set-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings' -Name ProxyServer -Value ''; Set-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings' -Name AutoConfigURL -Value ''"

netsh winhttp reset proxy

# 3.3 先把 v2rayN 监听改回 127.0.0.1，再启动
powershell -NoProfile -Command "$g = '<V2RAYN_DIR>\guiConfigs\guiNConfig.json'; if (Test-Path $g) { $j = Get-Content $g -Raw | ConvertFrom-Json; if ($j.Inbound -and $j.Inbound.Count -gt 0) { $j.Inbound[0].AllowLANConn = $false; [IO.File]::WriteAllText($g, ($j | ConvertTo-Json -Depth 100), (New-Object Text.UTF8Encoding($false))) } }; $b = '<V2RAYN_DIR>\binConfigs\config.json'; if (Test-Path $b) { $k = Get-Content $b -Raw | ConvertFrom-Json; foreach ($i in @($k.inbounds)) { if ($null -ne $i.listen) { $i.listen = '127.0.0.1' } }; [IO.File]::WriteAllText($b, ($k | ConvertTo-Json -Depth 100), (New-Object Text.UTF8Encoding($false))) }"

powershell -NoProfile -Command "Start-Process '<V2RAYN_DIR>\v2rayN.exe'"

等 30–60 秒，先检查 10808 是否只在 127.0.0.1：

powershell -NoProfile -Command "Get-NetTCPConnection -LocalPort 10808 -State Listen -ErrorAction SilentlyContinue | Select-Object LocalAddress,LocalPort"

只有 127.0.0.1 才设置系统代理；如果出现 0.0.0.0 或 ::，先停 v2rayN 并保持 ProxyEnable=0：

powershell -NoProfile -Command "Get-Process v2rayN,sing-box -ErrorAction SilentlyContinue | Stop-Process -Force; Set-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings' -Name ProxyEnable -Value 0"

powershell -NoProfile -Command "Set-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings' -Name ProxyEnable -Value 1; Set-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings' -Name ProxyServer -Value '127.0.0.1:10808'"

curl.exe -x http://127.0.0.1:10808 -s -o NUL -w "%{http_code}\n" --max-time 25 https://www.google.com/generate_204

4) 如果还不行：保持系统代理关闭，用手机热点/手机查；回到对话说：“网断过，先查现状再继续”，不要新开对话。
