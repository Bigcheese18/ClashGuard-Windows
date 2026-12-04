# 断网急救

适用于 ClashGuard 0.5 及以后的版本（WFP 断网保护）。建议部署完成后把这一页拍照存在手机上。

## 先判断原因

断网保护的作用就是：代理不通时，整台电脑断网，任何程序都不能绕过代理、用真实 IP 上网。所以「开着 ClashGuard 上不了网」，多数情况是代理本身出了问题（Clash Verge、跳板节点或住宅代理），保护在正常工作。

请按下面的顺序处理，前一步能解决就不必做后一步。重启电脑**不会**解除断网保护：过滤规则在开机时就生效，这是有意的设计。

## 1. 打开 Clash Verge，等 1 分钟

Clash Verge 的内核和虚拟网卡（TUN）恢复后，网络会自动恢复。也可以在 ClashGuard 的「管理节点」里测速并换一个跳板或住宅出口。

## 2. 在 ClashGuard 里关闭断网保护

主界面「概览」里关掉「断网保护」开关，或左栏「遇到问题」→「关闭断网保护…」，在管理员确认（UAC）中点「是」。

关闭后，代理断开时程序会直接用真实 IP 上网。问题解决后重新打开开关即可恢复保护。

只想临时上网一会儿时，可以改用「概览」里的「暂停…」：到时间后保护会自动恢复。

## 3. ClashGuard 打不开时：桌面快捷方式

双击桌面上的「ClashGuard 恢复网络」，在 UAC 中点「是」。它以管理员身份运行 `C:\Program Files\ClashGuard\off.ps1`，不依赖托盘程序。

快捷方式不在时，以管理员身份打开「终端」或「Windows PowerShell」，运行同一个脚本：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File "C:\Program Files\ClashGuard\off.ps1"
```

## 4. 脚本无法运行时：程序自带的紧急开关

如果 PowerShell 被安全软件拦截，或 `off.ps1` 报错，运行 ClashGuard 程序文件夹里的（会自己请求管理员权限）：

```
D:\ClashGuard\ClashGuard.exe --wfp-remove
```

把 `D:\ClashGuard` 换成你存放 ClashGuard 的文件夹。它会让自愈任务停止工作、删除自愈任务，然后删除全部过滤规则。

## 5. 程序文件也找不到时：手动删除

以管理员身份打开「Windows PowerShell」，逐行运行：

```powershell
# 让自愈任务停手，再结束并删除它们
New-Item -ItemType File -Path 'C:\Program Files\ClashGuard\off.flag' -Force | Out-Null
schtasks /end /tn ClashGuard; schtasks /delete /tn ClashGuard /f
schtasks /end /tn ClashGuardRepair; schtasks /delete /tn ClashGuardRepair /f

# 用安装时留下的 wfp.cs 删除过滤规则（返回删除的条数）
Add-Type -Path 'C:\Program Files\ClashGuard\wfp.cs'
[ClashGuardWfp.Guard]::Remove()
```

## 6. 彻底回到部署前

主界面「设置」→「恢复到部署前…」，或在管理员 PowerShell 中运行：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File "C:\Program Files\ClashGuard\restore.ps1"
```

它会删除过滤规则和自愈任务，把 Clash Verge 的配置换回部署前的备份（原来用 v2rayN 的会切回 v2rayN）。默认使用 `C:\Program Files\ClashGuard\backup-path.txt` 记录的首次部署备份；如果提示找不到备份，指定备份目录：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File "C:\Program Files\ClashGuard\restore.ps1" -BackupRoot "$env:USERPROFILE\clash-guard-backup\deploy-<时间>"
```

## 7. 仍然无法上网

- 用手机热点查找资料。
- 网络恢复后，在 ClashGuard「遇到问题」里导出诊断包，附在 [GitHub Issues](https://github.com/liuyun-c/ClashGuard-Windows/issues) 中。诊断包不含节点配置，密码、节点地址和用户名已替换，公网 IP 只保留前两段。

## 附：从 0.4 及更早版本升级的电脑

0.4 及更早的版本用 Windows 防火墙实现断网保护（三个配置文件出站默认阻断，加规则组 `ClashGuard`）。第 2、3、6 步会一并恢复这些设置。如果只剩防火墙还在阻断，在管理员 PowerShell 中**按顺序**运行（先放行再删规则，顺序反过来会彻底断网）：

```powershell
Set-NetFirewallProfile -Profile Domain,Private,Public -DefaultOutboundAction Allow
Remove-NetFirewallRule -Group ClashGuard -ErrorAction SilentlyContinue
```
