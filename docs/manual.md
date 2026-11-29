# 手动操作版

按顺序，别跳步（防火墙顺序错会断网）。

## 0. 备份

```powershell
$b = '<BACKUP_DIR>'
New-Item -ItemType Directory -Path $b -Force | Out-Null
Copy-Item '<V2RAYN_DIR>\guiConfigs' "$b\v2rayN-guiConfigs" -Recurse -Force
Copy-Item '<V2RAYN_DIR>\binConfigs' "$b\v2rayN-binConfigs" -Recurse -Force
Copy-Item "$env:APPDATA\io.github.clash-verge-rev.clash-verge-rev" "$b\clash-verge" -Recurse -Force
Get-NetFirewallProfile | Select Name,Enabled,DefaultInboundAction,DefaultOutboundAction | Export-Csv "$b\firewall-profiles.csv" -NoTypeInformation
Get-NetFirewallRule -Direction Outbound -Action Allow -Enabled True -PolicyStore ActiveStore | Select Name,DisplayName,Enabled,Action | Export-Csv "$b\outbound-allow.csv" -NoTypeInformation
Get-Service SharedAccess,SSDPSRV,upnphost,fdPHost | Select Name,Status,StartType | Export-Csv "$b\services.csv" -NoTypeInformation
```

## 1. 修 WebRTC

```powershell
New-Item 'HKLM:\SOFTWARE\Policies\Google\Chrome' -Force | Out-Null
Set-ItemProperty 'HKLM:\SOFTWARE\Policies\Google\Chrome' -Name WebRtcIPHandling -Value disable_non_proxied_udp
```

重启 Chrome，开 browserleaks 看 WebRTC 的 Public IP 不再是真实 IP。

## 2. Clash Verge + 服务模式 + TUN

- 装 Clash Verge Rev。
- Settings → 虚拟网卡模式（齿轮/警告三角），装服务。

![TUN 模式需要系统服务：点“安装服务”](images/clash-verge-install-service.png)

- 打开 TUN。

![设置 → 虚拟网卡模式（已开启）](images/clash-verge-tun-switch.png)

- 确认 `Get-NetAdapter -Name Meta` 是 Up，`Get-NetTCPConnection -LocalPort 7897 -State Listen` 有监听。
- **注意**：Clash Verge 的 `%APPDATA%\io.github.clash-verge-rev.clash-verge-rev\config.yaml` 和 `dns_config.yaml` 会覆盖 profile。要确认里面有 `ipv6: false`、`tun.strict-route: true`、`tun.stack: mixed`、`tun.dns-mode: hijack`、`dns.ipv6: false`；`deploy.ps1` 会自动改，手动做就自己改。

## 3. 放 profile

用 `config/guard.example.yaml`，替换所有 `<...>`：

- `proxies`：跳板节点、住宅 SOCKS5（`udp: false`、`dialer-proxy: Jump`）。
- 如果本机有程序（AdsPower 等指纹浏览器）直接连住宅 SOCKS5，规则里要给住宅服务器地址加一条 `IP-CIDR,<住宅IP>/32,跳板,no-resolve`（域名则用 `DOMAIN-SUFFIX`），否则这条连接会被 `MATCH` 送回住宅自己，握手失败。
- `proxy-groups`：`Jump`（select）、`Overseas`（select，**只放住宅**）。
- `rules`：Claude 域名 → Overseas；私有/局域网 → DIRECT；`GEOSITE,geolocation-!cn` → Overseas；`GEOSITE,cn`/`GEOIP,CN` → DIRECT；最后 `MATCH,Overseas`。**不要有 DIRECT 回退**。
- `dns`：fake-ip；`nameserver` 用 `https://1.1.1.1/dns-query#Overseas`；`proxy-server-nameserver` 用国内 DNS；`fake-ip-filter` 加 `geosite:cn`/`geosite:private`。
- `tun`：`stack: mixed`、`strict-route: true`、`dns-mode: hijack`；`ipv6: false`。

## 4. 切 v2rayN → Clash

```powershell
Get-Process v2rayN -ErrorAction SilentlyContinue | Stop-Process -Force
$is = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings'
Set-ItemProperty $is -Name ProxyEnable -Value 0
Set-ItemProperty $is -Name ProxyServer -Value ''
Set-ItemProperty $is -Name AutoConfigURL -Value ''
netsh winhttp reset proxy
```

在 Clash Verge 里打开 TUN，等 `Meta` Up，然后：

```powershell
curl.exe --noproxy '*' -s -o NUL -w "%{http_code}\n" https://www.google.com/generate_204
```

## 5. 杀开关（重点，顺序别错）

### 5.1 先加 allow 规则（还没封，安全）

```powershell
$core = 'C:\ProgramData\clash-verge-service\cores\verge-mihomo.exe'
New-NetFirewallRule -DisplayName 'ClashGuard TUN Meta' -Group 'ClashGuard' -Direction Outbound -Action Allow -InterfaceAlias 'Meta' -Profile Any
New-NetFirewallRule -DisplayName 'ClashGuard Core' -Group 'ClashGuard' -Direction Outbound -Action Allow -Program $core -Profile Any
New-NetFirewallRule -DisplayName 'ClashGuard Loopback' -Group 'ClashGuard' -Direction Outbound -Action Allow -RemoteAddress '127.0.0.0/8' -Profile Any
New-NetFirewallRule -DisplayName 'ClashGuard LAN' -Group 'ClashGuard' -Direction Outbound -Action Allow -RemoteAddress '10.0.0.0/8','172.16.0.0/12','192.168.0.0/16','169.254.0.0/16','100.64.0.0/10' -Profile Any
New-NetFirewallRule -DisplayName 'ClashGuard DHCP' -Group 'ClashGuard' -Direction Outbound -Action Allow -Program "$env:SystemRoot\System32\svchost.exe" -Protocol UDP -LocalPort 68 -RemotePort 67 -Profile Any
```

### 5.2 记录并禁用已有的出站 Allow

```powershell
$names = Get-NetFirewallRule -Direction Outbound -Action Allow -Enabled True -PolicyStore ActiveStore |
  Where-Object { $_.Group -notin @('ClashGuard','ClashGuardRepair') } |
  Select-Object -ExpandProperty Name
$names | Set-Content '<BACKUP_DIR>\outbound-allow-names.txt'
$names | ForEach-Object {
  Set-NetFirewallRule -Name $_ -Enabled False
  Set-NetFirewallRule -Name $_ -Enabled False -PolicyStore ActiveStore
}
```

### 5.3 停掉动态规则的服务

```powershell
Get-Service SharedAccess,SSDPSRV,upnphost,fdPHost -ErrorAction SilentlyContinue |
  Where-Object Status -eq 'Running' | Stop-Service -Force
```

### 5.4 默认 Block

```powershell
Set-NetFirewallProfile -Profile Domain,Private,Public -Enabled True -DefaultOutboundAction Block -DefaultInboundAction Block
```

### 5.5 验证

```powershell
curl.exe --noproxy '*' -s -o NUL -w "%{http_code}\n" https://www.google.com/generate_204
curl.exe -x http://127.0.0.1:7897 -s -o NUL -w "%{http_code}\n" https://www.google.com/generate_204
```

两个都应该是 204。

### 5.6 关闭杀开关（顺序：先恢复 profile，再验网，最后删规则）

```powershell
# 1) 先写 off.flag 并停 watchdog（如果有）
New-Item -ItemType File -Path 'C:\Program Files\ClashGuard\off.flag' -Force | Out-Null
Get-ScheduledTask | Where-Object TaskName -match '^ClashGuard' | ForEach-Object {
  Stop-ScheduledTask -TaskName $_.TaskName -ErrorAction SilentlyContinue
  Unregister-ScheduledTask -TaskName $_.TaskName -Confirm:$false -ErrorAction SilentlyContinue
}

# 2) 恢复 profile；NotConfigured(0) 只适用于 GPO，本地 profile 要跳过这个字段
$orig = Import-Csv '<BACKUP_DIR>\firewall-profiles.csv'
foreach ($p in $orig) {
  if ([int]$p.DefaultInboundAction -eq 0) {
    Set-NetFirewallProfile -Profile $p.Name -Enabled $p.Enabled -DefaultOutboundAction $p.DefaultOutboundAction
  } else {
    Set-NetFirewallProfile -Profile $p.Name -Enabled $p.Enabled -DefaultOutboundAction $p.DefaultOutboundAction -DefaultInboundAction $p.DefaultInboundAction
  }
}

# 3) 恢复已有 Allow，并确认能上网
Get-Content '<BACKUP_DIR>\outbound-allow-names.txt' | ForEach-Object {
  Set-NetFirewallRule -Name $_ -Enabled True
  Set-NetFirewallRule -Name $_ -Enabled True -PolicyStore ActiveStore
}
curl.exe --noproxy '*' -s -o NUL -w "%{http_code}`n" https://www.google.com/generate_204

# 4) 只有上一步是 204，才删 ClashGuard 规则
Get-NetFirewallRule -Group 'ClashGuard' -ErrorAction SilentlyContinue | Remove-NetFirewallRule
```

### 5.7 watchdog（两个任务，SYSTEM）

```powershell
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -ExecutionTimeLimit (New-TimeSpan -Minutes 5) -MultipleInstances IgnoreNew
$action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument '-NoProfile -ExecutionPolicy Bypass -File "C:\Program Files\ClashGuard\watchdog.ps1"'
$principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
$t1 = @((New-ScheduledTaskTrigger -AtStartup), (New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(1) -RepetitionInterval (New-TimeSpan -Minutes 1)))
$t2 = @((New-ScheduledTaskTrigger -AtStartup), (New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(5) -RepetitionInterval (New-TimeSpan -Minutes 5)))
Register-ScheduledTask -TaskName 'ClashGuard' -Action $action -Trigger $t1 -Principal $principal -Settings $settings -Force
Register-ScheduledTask -TaskName 'ClashGuardRepair' -Action $action -Trigger $t2 -Principal $principal -Settings $settings -Force
```

关闭时两个任务都要停/删（`-match '^ClashGuard'`）；只删 `ClashGuard` 会留下 `ClashGuardRepair` 继续每分钟把防火墙封回去。

## 6. 验收

跑 `scripts/acceptance.ps1`；9-11 加 `-Disruptive`。

## 7. 三个最容易踩的坑

1. `Set-NetFirewallProfile -Enabled` 在 PowerShell 5.1 里必须写裸 `True`/`False`；传 `[bool]$x` 会抛 GpoBoolean 转换错误，而且是在删完规则之后抛——直接断网。
2. 关闭时一定**先恢复 profile，再删规则**；反过来会在“默认 Block + 零放行规则”的状态下断网。
3. `DefaultInboundAction=NotConfigured(0)` 只适用于 GPO；本地 profile 要跳过这个字段，否则整条 `Set-NetFirewallProfile` 可能失败，防火墙仍停在 Block。
